using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // Every Migrate run without an EditMode test of its own: its dry run plans and writes nothing, -apply does the
    // change, read back from what Unity loads. MoveAsset and UndoRun have theirs in the journal tests.
    public sealed class MigrateRunTests : RunFixture
    {
        const string Assembly = "Packages/com.alexmah.dotasset.tests/Runtime/DotAsset.Tests.Runtime.asmdef";
        const string GhostGuid = "d07a55e7d07a55e7d07a55e7d07a55e7";

        static Material NewMaterial(string path)
        {
            AssetDatabase.CreateAsset(new Material(Shader.Find("Unlit/Color")), path);
            return AssetDatabase.LoadAssetAtPath<Material>(path);
        }

        static string Prefab<T>(string name, System.Action<T> set) where T : Component
        {
            string path = Folder + "/" + name + ".prefab";
            var go = new GameObject(name);
            go.AddComponent<BoxCollider>();
            set(go.AddComponent<T>());
            PrefabUtility.SaveAsPrefabAsset(go, path);
            Object.DestroyImmediate(go);
            return path;
        }

        [Test]
        public void DeleteAssetDeletesWhatNothingUsesAndRefusesTheRest()
        {
            string unused = Folder + "/Unused.mat";
            NewMaterial(unused);
            string args = "-scandir=" + Folder + " -permanent";
            RunResult dry = Ok("DeleteAsset", args, unused);
            Assert.IsTrue(Planned(dry, "Path", unused), "the dry run did not plan the delete");
            Assert.IsTrue(File.Exists(DotAssetPaths.Absolute(unused)), "the dry run deleted");
            Ok("DeleteAsset", args + " -apply", unused);
            Assert.IsFalse(File.Exists(DotAssetPaths.Absolute(unused)));

            RunResult used = Run("DeleteAsset", args + " -apply", Red);
            Assert.AreEqual(1, used.ExitCode, "Crate uses Red.mat\n" + string.Join("\n", used.Lines.ToArray()));
            Assert.IsTrue(File.Exists(DotAssetPaths.Absolute(Red)), "the refused delete deleted Red.mat");
        }

        // safe-1: a root is the whole project or a whole package, one wrong path away from losing it. Dry runs only:
        // never give a root -apply in a test.
        [TestCase("Assets", "the whole project")]
        [TestCase("Packages", "the whole project")]
        [TestCase("Packages/com.alexmah.dotasset.tests", "a whole package")]
        public void DeleteAssetRefusesARoot(string root, string what)
        {
            RunResult r = Run("DeleteAsset", "-force -scandir=" + Folder, root);
            string lines = string.Join("\n", r.Lines.ToArray());
            Assert.AreEqual(1, r.ExitCode, lines);
            StringAssert.Contains(root + " is " + what + ", delete the folders inside it", lines);
            Assert.AreEqual(0, r.Plan.Count, "a refused root is still planned\n" + lines);
        }

        [Test]
        public void DeleteAssetOfAFolderInsideAssetsUndoes()
        {
            string sub = Folder + "/Sub";
            AssetDatabase.CreateFolder(Folder, "Sub");
            NewMaterial(sub + "/Held.mat");
            RunResult delete = Ok("DeleteAsset", "-scandir=" + Folder + " -permanent -apply", sub);
            Assert.IsFalse(AssetDatabase.IsValidFolder(sub));
            string journal = delete.Outputs.Select(o => o.Replace('\\', '/')).First(o => o.EndsWith("/journal.json"));
            Ok("UndoRun", "-run=" + Path.GetFileName(Path.GetDirectoryName(journal)) + " -apply");
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<Material>(sub + "/Held.mat"));
        }

        // R5-9: with no -scandir, a material in an embedded package that uses the texture counts as a user, so the
        // delete is refused and names it. Embedded and local packages are project files a delete can break.
        [Test]
        public void DeleteAssetSeesAUserInAnEmbeddedPackage()
        {
            string png = Folder + "/Held.png";
            WritePng(png);
            const string holder = "Packages/com.alexmah.dotasset.tests/DotAssetHolder.mat";
            var mat = new Material(Shader.Find("Unlit/Texture"));
            mat.mainTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(png);
            AssetDatabase.CreateAsset(mat, holder);
            try
            {
                RunResult r = Run("DeleteAsset", "-permanent -apply", png);
                string lines = string.Join("\n", r.Lines.ToArray());
                Assert.AreEqual(1, r.ExitCode, lines);
                StringAssert.Contains(holder, lines);
                Assert.IsTrue(File.Exists(DotAssetPaths.Absolute(png)), "the texture was deleted");
            }
            finally
            {
                AssetDatabase.DeleteAsset(holder);
            }
        }

        // slice-trial 22. Dry runs only, the tests' own assemblies must stay. DotAsset.Tests names DotAsset.Tests.Runtime.
        [TestCase(Assembly)]
        [TestCase("Packages/com.alexmah.dotasset.tests/Runtime")]
        public void DeleteAssetSeesAnAssemblyThatNamesTheTarget(string target)
        {
            RunResult r = Run("DeleteAsset", string.Empty, target);
            Assert.AreEqual(1, r.ExitCode, string.Join("\n", r.Lines.ToArray()));
            StringAssert.Contains(Assembly + " is referenced by Packages/com.alexmah.dotasset.tests/DotAsset.Tests.asmdef", string.Join("\n", r.Lines.ToArray()));
            Assert.AreEqual(0, r.Plan.Count);
        }

        [Test]
        public void AnAssemblyIsNamedByGuidOrByAReferenceFileToo()
        {
            var index = new Dictionary<string, List<string>>();
            AssetUsers.AddAssemblies(index, new Dictionary<string, string>
            {
                { "Assets/Guid.asmdef", "{\"name\": \"Guid\", \"references\": [\"GUID:" + AssetDatabase.AssetPathToGUID(Assembly) + "\"]}" },
                { "Assets/Ref.asmref", "{\"reference\": \"DotAsset.Tests.Runtime\"}" },
                { "Assets/Other.asmdef", "{\"name\": \"Other\", \"references\": [\"DotAsset.Tests\", \"Gone\"]}" },
                { "Assets/Broken.asmdef", "{" },
            }, new Dictionary<string, string> { { Assembly, "{\"name\": \"DotAsset.Tests.Runtime\"}" } });
            CollectionAssert.AreEquivalent(new[] { "Assets/Guid.asmdef", "Assets/Ref.asmref" }, index[Assembly]);
            Assert.AreEqual(1, index.Count);
        }

        // R5-5: a misspelt key is refused like in every other spec run, not read as "nothing to delete"
        [Test]
        public void DeleteAssetRefusesAMisspeltSpecKey()
        {
            string unused = Folder + "/Unused.mat";
            NewMaterial(unused);
            RunResult r = Run("DeleteAsset", "-scandir=" + Folder + " -permanent -apply " + Spec(@"{'Assets': [], 'Asets': ['" + unused + @"']}"));
            Assert.AreEqual(2, r.ExitCode, string.Join("\n", r.Lines.ToArray()));
            StringAssert.Contains("Asets", string.Join("\n", r.Lines.ToArray()));
            Assert.IsTrue(File.Exists(DotAssetPaths.Absolute(unused)));
        }

        // Smoke.unity open beside the active scene, with Green.mat on its crate's renderer and not saved: the only use of
        // Green.mat, and one the files on disk do not show.
        void WithGreenInAnUnsavedScene(string green, System.Action check)
        {
            Material material = NewMaterial(green);
            var open = UnityEditor.SceneManagement.EditorSceneManager.OpenScene(Scene, UnityEditor.SceneManagement.OpenSceneMode.Additive);
            try
            {
                open.GetRootGameObjects().Select(g => g.GetComponentInChildren<MeshRenderer>()).First(m => m != null).sharedMaterial = material;
                UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(open);
                check();
            }
            finally
            {
                UnityEditor.SceneManagement.EditorSceneManager.CloseScene(open, true);
            }
        }

        // R5-1: an asset that unsaved work open in the editor uses is kept, -force or not, and the run names the scene
        [Test]
        public void DeleteAssetKeepsWhatAnUnsavedOpenSceneUses()
        {
            string green = Folder + "/Green.mat";
            WithGreenInAnUnsavedScene(green, () =>
            {
                foreach (string force in new[] { "", " -force" })
                {
                    RunResult r = Run("DeleteAsset", "-scandir=" + Folder + " -permanent -apply" + force, green);
                    string lines = string.Join("\n", r.Lines.ToArray());
                    Assert.AreEqual(1, r.ExitCode, "DeleteAsset" + force + "\n" + lines);
                    StringAssert.Contains(Scene, lines);
                    Assert.IsTrue(File.Exists(DotAssetPaths.Absolute(green)), "deleted by DeleteAsset" + force);
                }
            });
        }

        // R5-1: AuditUnusedAsset counts that use too, so its fix spec does not list the asset
        [Test]
        public void AuditUnusedAssetCountsAnUnsavedOpenScene()
        {
            string green = Folder + "/Green.mat";
            WithGreenInAnUnsavedScene(green, () =>
            {
                JObject report = Report("AuditUnusedAsset", AnyIssues, "-scandir=" + Folder);
                Assert.IsFalse(HasIssue(report, "U1", green), report.ToString());
            });
        }

        [Test]
        public void DuplicateAssetCopiesWithANewGuid()
        {
            AssetDatabase.LoadAssetAtPath<Material>(Red).renderQueue = 2460;
            AssetDatabase.SaveAssetIfDirty(AssetDatabase.LoadAssetAtPath<Material>(Red));
            string blue = Folder + "/Blue.mat";
            Ok("DuplicateAsset", "-from=" + Red + " -to=" + blue);
            Assert.IsFalse(File.Exists(DotAssetPaths.Absolute(blue)), "the dry run copied");
            Ok("DuplicateAsset", "-from=" + Red + " -to=" + blue + " -apply");
            Assert.AreEqual(2460, AssetDatabase.LoadAssetAtPath<Material>(blue).renderQueue);
            Assert.AreNotEqual(AssetDatabase.AssetPathToGUID(Red), AssetDatabase.AssetPathToGUID(blue));
        }

        [Test]
        public void RemapReferencePointsUsersAtTheNewAsset()
        {
            string blue = Folder + "/Blue.mat";
            NewMaterial(blue);
            string args = "-from=" + Red + " -to=" + blue + " -scandir=" + Folder;
            Ok("RemapReference", args);
            Assert.AreEqual(Red, MaterialOf(Crate), "the dry run remapped");
            Ok("RemapReference", args + " -apply");
            Assert.AreEqual(blue, MaterialOf(Crate));
        }

        // uasset-workbench 2.7.15 fixed a crash when one batch moved assets that reference each other. Here a
        // variant, its base and their material move in one spec, and every reference still resolves.
        [Test]
        public void MoveAssetMovesAVariantItsBaseAndTheirMaterialInOneSpec()
        {
            string heavy = Folder + "/Moved/HeavyCrate2.prefab";
            string crate = Folder + "/Moved/Crate2.prefab";
            string red = Folder + "/Moved/Red2.mat";
            Ok("MoveAsset", Spec(@"{'Moves': [{'From': '" + Heavy + @"', 'To': '" + heavy + @"'},
                {'From': '" + Crate + @"', 'To': '" + crate + @"'}, {'From': '" + Red + @"', 'To': '" + red + @"'}]}") + " -apply");
            var moved = AssetDatabase.LoadAssetAtPath<GameObject>(heavy);
            Assert.IsNotNull(moved, "the variant is not at its new path");
            Assert.AreEqual(crate, AssetDatabase.GetAssetPath(PrefabUtility.GetCorrespondingObjectFromSource(moved)));
            Assert.AreEqual(50f, moved.GetComponent<Rigidbody>().mass, "the variant lost its override");
            Assert.AreEqual(red, AssetDatabase.GetAssetPath(moved.GetComponentInChildren<MeshRenderer>().sharedMaterial));
            Assert.AreEqual(crate, (string)Node(Export("SceneExport", Scene), "Crate")["PrefabInstance"]["Source"]);
        }

        static string Curve(string path)
        {
            string keys = "";
            for (int t = 0; t < 2; t++)
            {
                keys += "      - serializedVersion: 3\n        time: " + t + "\n        value: " + t + "\n        inSlope: 0\n"
                    + "        outSlope: 0\n        tangentMode: 0\n        weightedMode: 0\n        inWeight: 0.33333334\n"
                    + "        outWeight: 0.33333334\n";
            }
            return "  - curve:\n      serializedVersion: 2\n      m_Curve:\n" + keys + "      m_PreInfinity: 2\n      m_PostInfinity: 2\n"
                + "      m_RotationOrder: 4\n    attribute: m_IsActive\n    path: " + path + "\n    classID: 1\n    script: {fileID: 0}\n";
        }

        static string[] Animated(string clip)
        {
            return AnimationUtility.GetCurveBindings(AssetDatabase.LoadAssetAtPath<AnimationClip>(clip)).Select(b => b.path).OrderBy(p => p).ToArray();
        }

        [Test]
        public void RebindAnimationRenamesThePathAndItsChildren()
        {
            string clip = Folder + "/Wave.anim";
            string curves = Curve("Body/Arm") + Curve("Body/Arm/Hand") + Curve("Body/Leg");
            File.WriteAllText(DotAssetPaths.Absolute(clip), "%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n--- !u!74 &7400000\nAnimationClip:\n"
                + "  m_ObjectHideFlags: 0\n  m_Name: Wave\n  serializedVersion: 7\n  m_Legacy: 0\n  m_FloatCurves:\n" + curves
                + "  m_PPtrCurves: []\n  m_SampleRate: 60\n  m_EditorCurves:\n" + curves + "  m_Events: []\n");
            AssetDatabase.ImportAsset(clip);
            string args = "-from=Body/Arm -to=Body/ArmL -scandir=" + Folder;
            RunResult dry = Ok("RebindAnimation", args);
            Assert.IsTrue(dry.Plan.Any(p => (string)p["Target"] == clip && (string)p["Before"] == "Body/Arm"), "the dry run did not plan Wave.anim");
            Assert.AreEqual(new[] { "Body/Arm", "Body/Arm/Hand", "Body/Leg" }, Animated(clip), "the dry run rebound");
            Ok("RebindAnimation", args + " -apply");
            Assert.AreEqual(new[] { "Body/ArmL", "Body/ArmL/Hand", "Body/Leg" }, Animated(clip));
        }

        static AnimationClip ClipWith(string name, params EditorCurveBinding[] bindings)
        {
            var clip = new AnimationClip { name = name };
            foreach (EditorCurveBinding b in bindings)
            {
                AnimationUtility.SetEditorCurve(clip, b, AnimationCurve.Linear(0, 0, 1, 1));
            }
            return clip;
        }

        static string[] Bindings(AnimationClip clip)
        {
            return AnimationUtility.GetCurveBindings(clip).Select(b => b.path + " " + b.type.Name + "." + b.propertyName)
                .OrderBy(s => s, System.StringComparer.Ordinal).ToArray();
        }

        [Test]
        public void RebindAnimationRenamesAPropertyOfOneType()
        {
            string glow = Folder + "/Glow.anim";
            AssetDatabase.CreateAsset(ClipWith("Glow",
                EditorCurveBinding.FloatCurve("Body", typeof(Light), "m_Color.r"),
                EditorCurveBinding.FloatCurve("Body", typeof(Light), "m_ColorTemperature"),
                EditorCurveBinding.FloatCurve("Body", typeof(SpriteRenderer), "m_Color.r")), glow);
            string[] before = Bindings(AssetDatabase.LoadAssetAtPath<AnimationClip>(glow));
            string args = "-property=m_Color -toproperty=m_Tint -type=Light -scandir=" + Folder;
            RunResult dry = Ok("RebindAnimation", args);
            Assert.IsTrue(dry.Plan.Any(p => (string)p["Target"] == glow && (string)p["Before"] == "m_Color" && (string)p["After"] == "m_Tint"),
                "the dry run did not plan Glow.anim: " + new JArray(dry.Plan));
            Assert.AreEqual(before, Bindings(AssetDatabase.LoadAssetAtPath<AnimationClip>(glow)), "the dry run renamed");
            Ok("RebindAnimation", args + " -apply");
            Assert.AreEqual(new[] { "Body Light.m_ColorTemperature", "Body Light.m_Tint.r", "Body SpriteRenderer.m_Color.r" },
                Bindings(AssetDatabase.LoadAssetAtPath<AnimationClip>(glow)));
            StringAssert.Contains("attribute: m_Tint.r", Text(glow), "Glow.anim was not saved");
        }

        // Only the run's general "no clip animates" was printed, or nothing when another type of the list matched.
        [TestCase("Ligth", false)]
        [TestCase("Light,SkinedMeshRenderer", true)]
        public void RebindAnimationNamesATypeThatDoesNotExist(string types, bool changes)
        {
            string glow = Folder + "/Glow.anim";
            AssetDatabase.CreateAsset(ClipWith("Glow", EditorCurveBinding.FloatCurve("Body", typeof(Light), "m_Color.r")), glow);
            string args = "-property=m_Color -toproperty=m_Tint -scandir=" + Folder + " -type=";
            RunResult r = Ok("RebindAnimation", args + types);
            string lines = string.Join("\n", r.Lines.ToArray());
            StringAssert.Contains("-type: no type is named '" + types.Split(',').Last() + "'", lines);
            StringAssert.DoesNotContain("named 'Light'", lines);
            Assert.AreEqual(changes, Planned(r, "Target", glow), lines);
            foreach (string known in new[] { "Light", "UnityEngine.Light", "RunTestBehaviour", "UnityEngine.GameObject" })
            {
                StringAssert.DoesNotContain("no type is named", string.Join("\n", Ok("RebindAnimation", args + known).Lines.ToArray()));
            }
        }

        [Test]
        public void RebindAnimationReachesClipsInsideControllersAndTimelines()
        {
            string cut = Folder + "/Cut.playable";
            AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<RunTestTimeline>(), cut);
            foreach (string file in new[] { Door, cut })
            {
                AssetDatabase.AddObjectToAsset(ClipWith("Inner", EditorCurveBinding.FloatCurve("Body/Arm", typeof(Transform), "m_LocalPosition.x")), file);
                AssetDatabase.SaveAssetIfDirty(AssetDatabase.LoadMainAssetAtPath(file));
            }
            string args = "-from=Body/Arm -to=Body/ArmL -scandir=" + Folder;
            RunResult dry = Ok("RebindAnimation", args);
            foreach (string file in new[] { Door, cut })
            {
                Assert.IsTrue(Planned(dry, "Target", file), "the dry run did not plan " + file + ": " + new JArray(dry.Plan));
                StringAssert.DoesNotContain("Body/ArmL", Text(file), "the dry run wrote " + file);
            }
            Ok("RebindAnimation", args + " -apply");
            foreach (string file in new[] { Door, cut })
            {
                AnimationClip inner = AssetDatabase.LoadAllAssetsAtPath(file).OfType<AnimationClip>().Single();
                Assert.AreEqual(new[] { "Body/ArmL Transform.m_LocalPosition.x" }, Bindings(inner), file);
                StringAssert.Contains("path: Body/ArmL", Text(file), file + " was not saved");
            }
        }

        static JToken Stale(string material)
        {
            return Export("MaterialExport", material)["StaleProperties"] ?? new JArray();
        }

        [Test]
        public void RenameShaderPropertyRenamesAndRenamesBack()
        {
            // Unlit/Color, because URP Lit overwrites its hidden _Color with _BaseColor whenever Unity validates the material.
            string tint = Folder + "/Tint.mat";
            Ok("CreateAsset", Spec(@"{'Assets': [{'Kind': 'Material', 'Path': '" + tint + @"', 'Shader': 'Unlit/Color', 'Properties': {'_Color': [0.25, 0.5, 0.75, 1]}}]}"));
            RunResult dry = Ok("RenameShaderProperty", "-from=_Color -to=_DotAssetTint", tint);
            Assert.IsTrue(Planned(dry, "Target", tint), "the dry run did not plan Tint.mat");
            Assert.IsFalse(Stale(tint).Any(p => (string)p == "_DotAssetTint"), "the dry run renamed");
            Ok("RenameShaderProperty", "-from=_Color -to=_DotAssetTint -apply", tint);
            Assert.IsTrue(Stale(tint).Any(p => (string)p == "_DotAssetTint"), "Tint.mat does not save _DotAssetTint");
            Ok("RenameShaderProperty", "-from=_DotAssetTint -to=_Color -apply", tint);
            Color color = AssetDatabase.LoadAssetAtPath<Material>(tint).GetColor("_Color");
            Assert.AreEqual(0.5f, color.g, 0.001f, "the color did not survive the rename and back: " + color);
        }

        [Test]
        public void ResaveAssetKeepsWhatTheAssetsHold()
        {
            string before = Text(Crate);
            JToken hierarchy = Export("PrefabExport", Crate)["Hierarchy"];
            RunResult dry = Ok("ResaveAsset", "", Folder);
            Assert.IsTrue(dry.Plan.Any(p => (string)p["Action"] == "resave" && (string)p["Path"] == Crate), "the dry run did not plan Crate");
            Assert.AreEqual(before, Text(Crate), "the dry run wrote");
            Ok("ResaveAsset", "-apply", Folder);
            Assert.IsTrue(JToken.DeepEquals(hierarchy, Export("PrefabExport", Crate)["Hierarchy"]), "the resave changed Crate");
        }

        // A resave writes only the .meta of an imported file, and of every file with -metaonly. The journal copies no more
        // than that, and the whole file of the rest.
        [Test]
        public void ResaveAssetJournalsWhatItCanWrite()
        {
            string png = Folder + "/Rock.png";
            WritePng(png);
            byte[] source = File.ReadAllBytes(Absolute(png));
            RunResult full = Ok("ResaveAsset", "-apply", png, Red, Crate, Scene);
            AssertJournaled(full, png, false);
            foreach (string native in new[] { Red, Crate, Scene })
            {
                AssertJournaled(full, native, true);
            }
            CollectionAssert.AreEqual(source, File.ReadAllBytes(Absolute(png)), "the resave changed the texture itself");

            string red = Text(Red);
            AssertJournaled(Ok("ResaveAsset", "-metaonly -apply", Red), Red, false);
            Assert.AreEqual(red, Text(Red), "-metaonly changed the material itself");
        }

        static void AssertJournaled(RunResult r, string path, bool whole)
        {
            string dir;
            RunJournal.Entry entry = JournalEntry(r, path, out dir);
            Assert.AreEqual(!whole, entry.MetaOnly, path + " MetaOnly");
            Assert.AreEqual(whole, File.Exists(Path.Combine(dir, entry.Backup)), path + " itself in the journal");
            Assert.IsTrue(File.Exists(Path.Combine(dir, entry.Backup + ".meta")), path + ".meta in the journal");
        }

        // voc-2: Unity 6.7 leaves a file alone when nothing would change, the run counted it as resaved all the same.
        [Test]
        public void ResaveAssetSaysWhichFilesItDidNotChange()
        {
            Ok("ResaveAsset", "-apply", Red);
            string before = Text(Red);
            RunResult r = Ok("ResaveAsset", "-apply", Red);
            Assert.AreEqual(before, Text(Red), "a second resave changed the file");
            Says(r, null, "resaved 0 asset(s), 1 unchanged");
        }

        [Test]
        public void RemoveMissingScriptsTakesOnlyTheMissingOne()
        {
            string ghost = Prefab<RunTestOld>("Ghost", c => { });
            Rewrite(ghost, AssetDatabase.AssetPathToGUID(ScriptPath<RunTestOld>()), GhostGuid);
            JObject report = Report("AuditMissingReference", 3, "", Folder);
            Assert.IsTrue(HasIssue(report, "R2", ghost), report.ToString());
            Assert.AreEqual("RemoveMissingScripts", (string)report["FixRun"]);
            Ok("RemoveMissingScripts", "", ghost);
            StringAssert.Contains(GhostGuid, Text(ghost), "the dry run removed it");
            Ok("RemoveMissingScripts", "-apply", ghost);
            StringAssert.DoesNotContain(GhostGuid, Text(ghost));
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<GameObject>(ghost).GetComponent<BoxCollider>(), "the BoxCollider went along");
            Report("AuditMissingReference", 0, "", Folder);
        }

        // The run reports each file and the total in these words, the plan entry carries the detail.
        static void Says(RunResult r, string planned, params string[] lines)
        {
            string all = string.Join("\n", r.Lines.ToArray());
            foreach (string line in lines)
            {
                CollectionAssert.Contains(r.Lines, "I " + line, all);
            }
            if (planned != null)
            {
                Assert.IsTrue(r.Plan.Any(p => (string)p["Detail"] == planned), "no plan entry with Detail " + planned);
            }
        }

        [Test]
        public void RemapScriptMovesTheComponentAndKeepsItsValues()
        {
            string unit = Prefab<RunTestOld>("Unit", c => c.hp = 7);
            string to = ScriptPath<RunTestNew>();
            string args = "-from=" + ScriptPath<RunTestOld>() + " -to=" + to + " -scandir=" + Folder;
            RunResult dry = Ok("RemapScript", args);
            Assert.IsTrue(dry.Plan.Any(p => (string)p["Action"] == "rewrite" && (string)p["Path"] == unit), "the dry run did not plan Unit");
            Says(dry, "1 script reference(s) to " + to, "would repoint 1 script reference(s) in " + unit, "would change 1 reference(s) in 1 file(s) to " + to);
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<GameObject>(unit).GetComponent<RunTestOld>(), "the dry run remapped");
            Says(Ok("RemapScript", args + " -apply"), null, "repointed 1 script reference(s) in " + unit, "changed 1 reference(s) in 1 file(s) to " + to);
            var root = AssetDatabase.LoadAssetAtPath<GameObject>(unit);
            Assert.IsNull(root.GetComponent<RunTestOld>());
            Assert.AreEqual(7, root.GetComponent<RunTestNew>().hp);
        }

        [Test]
        public void RenameFieldRenamesTheSavedKey()
        {
            string field = Prefab<RunTestField>("Field", c => c.health = 7);
            Rewrite(field, "  health: 7", "  hp: 7");
            string script = ScriptPath<RunTestField>();
            Assert.AreEqual(2, Run("RenameField", "-script=" + script + " -from=health -to=hp -scandir=" + Folder).ExitCode,
                "the class still has health, the rename must be refused");
            string args = "-script=" + script + " -from=hp -to=health -scandir=" + Folder;
            RunResult dry = Ok("RenameField", args);
            Assert.IsTrue(dry.Plan.Any(p => (string)p["Action"] == "rewrite" && (string)p["Path"] == field), "the dry run did not plan Field");
            Says(dry, "1 key(s) hp to health", "would rename 1 key(s) in " + field, "would rename 1 key(s) in 1 file(s), hp to health");
            StringAssert.Contains("  hp: 7", Text(field), "the dry run renamed");
            Says(Ok("RenameField", args + " -apply"), null, "renamed 1 key(s) in " + field, "renamed 1 key(s) in 1 file(s), hp to health");
            StringAssert.Contains("  health: 7", Text(field));
            Assert.AreEqual(7, AssetDatabase.LoadAssetAtPath<GameObject>(field).GetComponent<RunTestField>().health);
        }

        [Test]
        public void RenameSerializeReferenceTypeBringsTheDataBack()
        {
            string asset = Folder + "/Ref.asset";
            var holder = ScriptableObject.CreateInstance<RunTestRefHolder>();
            holder.item = new RunTestRefItem { x = 7 };
            AssetDatabase.CreateAsset(holder, asset);
            Rewrite(asset, "class: RunTestRefItem", "class: RunTestRefGone");
            JObject report = Report("AuditMissingReference", 3, "", Folder);
            Assert.IsTrue(HasIssue(report, "R5", asset), report.ToString());
            string args = "-from=\"DotAsset.Tests DotAsset.Tests.RunTestRefGone\" -to=DotAsset.Tests.RunTestRefItem -scandir=" + Folder;
            RunResult dry = Ok("RenameSerializeReferenceType", args);
            Assert.IsTrue(dry.Plan.Any(p => (string)p["Action"] == "rewrite" && (string)p["Path"] == asset), "the dry run did not plan Ref.asset");
            string toName = "DotAsset.Tests DotAsset.Tests.RunTestRefItem";
            Says(dry, "1 entry to " + toName, "would repoint 1 [SerializeReference] entry in " + asset, "would change 1 entry in 1 file(s) to " + toName);
            StringAssert.Contains("class: RunTestRefGone", Text(asset), "the dry run renamed");
            Says(Ok("RenameSerializeReferenceType", args + " -apply"), null, "repointed 1 [SerializeReference] entry in " + asset, "changed 1 entry in 1 file(s) to " + toName);
            var item = AssetDatabase.LoadAssetAtPath<RunTestRefHolder>(asset).item as RunTestRefItem;
            Assert.IsNotNull(item, "the data did not come back as RunTestRefItem");
            Assert.AreEqual(7, item.x);
        }

        // The class moved to another namespace: the audit names it as the candidate, and the rename takes that name.
        [Test]
        public void AMovedSerializeReferenceClassIsTheAuditsCandidate()
        {
            string asset = Folder + "/Ref.asset";
            var holder = ScriptableObject.CreateInstance<RunTestRefHolder>();
            holder.item = new RunTestRefItem { x = 7 };
            AssetDatabase.CreateAsset(holder, asset);
            Rewrite(asset, "class: RunTestRefItem, ns: DotAsset.Tests,", "class: RunTestRefItem, ns: DotAsset.Before,");
            const string old = "DotAsset.Tests DotAsset.Before.RunTestRefItem", now = "DotAsset.Tests DotAsset.Tests.RunTestRefItem";
            JObject report = Report("AuditMissingReference", 3, "", Folder);
            Assert.IsTrue(HasIssue(report, "R5", asset), report.ToString());
            JToken group = report["MissingTypes"].FirstOrDefault(g => (string)g["Type"] == old);
            Assert.IsNotNull(group, report.ToString());
            CollectionAssert.Contains(group["Candidates"].Select(c => (string)c).ToArray(), now);

            Ok("RenameSerializeReferenceType", "-from=\"" + old + "\" -to=\"" + now + "\" -scandir=" + Folder + " -apply");
            JToken item = Export("AssetExport", asset)["Objects"].First(o => (bool?)o["Main"] == true)["Properties"]["item"];
            Assert.AreEqual(now, (string)item["$type"]);
            Assert.AreEqual(7, (int)item["x"]);
            Assert.IsFalse(HasIssue(Report("AuditMissingReference", AnyIssues, "", Folder), "R5", asset), "R5 is still reported after the rename");
        }

        const string RefsAssembly = "DotAsset.Tests.Runtime";
        const string Gone = RefsAssembly + " DotAsset.Tests.RunTestGone";

        // Data of every shape, numbered from seed so each value names the asset it belongs to. The texts read like the
        // type the tests rename and must survive as they are.
        static void Fill(RunTestRefs refs, int seed)
        {
            refs.note = Gone;
            refs.item = new RunTestFreeze { x = seed, label = Gone };
            refs.items = new System.Collections.Generic.List<RunTestEffect>
            {
                new RunTestFreezeLong { x = seed + 1 },
                new RunTestOuter.Inner { x = seed + 2 },
                null,
                new RunTestGlobalEffect { x = seed + 3 },
                new RunTestBox<RunTestPayload> { x = seed + 4, held = new RunTestPayload { amount = seed + 5 } },
                new RunTestBox<RunTestBox<RunTestPayload>> { held = new RunTestBox<RunTestPayload> { held = new RunTestPayload { amount = seed + 6 } } },
                new RunTestPair<RunTestPayload, RunTestFreeze> { first = new RunTestPayload { amount = seed + 7 }, second = new RunTestFreeze { x = seed + 8 } },
                new RunTestBox<RunTestPayload[]> { held = new[] { new RunTestPayload { amount = seed + 9 } } },
                new RunTestBox<System.Collections.Generic.List<RunTestPayload>> { held = new System.Collections.Generic.List<RunTestPayload> { new RunTestPayload { amount = seed + 10 } } },
                new RunTestBox<RunTestOuter.Inner> { held = new RunTestOuter.Inner { x = seed + 11 } },
            };
        }

        static GameObject Instance(string prefab, UnityEngine.SceneManagement.Scene scene, Transform parent, System.Action<RunTestRefs> set)
        {
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(prefab);
            var go = (GameObject)(scene.IsValid() ? PrefabUtility.InstantiatePrefab(asset, scene) : PrefabUtility.InstantiatePrefab(asset, parent));
            var refs = go.GetComponent<RunTestRefs>();
            set(refs);
            PrefabUtility.RecordPrefabInstancePropertyModifications(refs);
            return go;
        }

        // A variant that overrides the base's data, and has a child with data of its own when child is given.
        static string Variant(string name, string prefab, System.Action<RunTestRefs> set, System.Action<RunTestRefs> child = null)
        {
            string path = Folder + "/" + name + ".prefab";
            GameObject go = Instance(prefab, default(UnityEngine.SceneManagement.Scene), null, set);
            if (child != null)
            {
                var added = new GameObject("Added");
                added.transform.SetParent(go.transform);
                child(added.AddComponent<RunTestRefs>());
            }
            PrefabUtility.SaveAsPrefabAsset(go, path);
            Object.DestroyImmediate(go);
            return path;
        }

        static string SceneWith(string name, System.Action<UnityEngine.SceneManagement.Scene> build)
        {
            string path = Folder + "/" + name + ".unity";
            Assert.IsTrue(AssetDatabase.CopyAsset(Scene, path));
            InScene(path, scene =>
            {
                build(scene);
                UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(scene);
                UnityEditor.SceneManagement.EditorSceneManager.SaveScene(scene);
            });
            return path;
        }

        static void InScene(string path, System.Action<UnityEngine.SceneManagement.Scene> work)
        {
            var scene = UnityEditor.SceneManagement.EditorSceneManager.OpenScene(path, UnityEditor.SceneManagement.OpenSceneMode.Additive);
            try
            {
                work(scene);
            }
            finally
            {
                UnityEditor.SceneManagement.EditorSceneManager.CloseScene(scene, true);
            }
        }

        static void Own(UnityEngine.SceneManagement.Scene scene, System.Action<RunTestRefs> set)
        {
            var go = new GameObject("Own");
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go, scene);
            set(go.AddComponent<RunTestRefs>());
        }

        static string EffectAsset(string name, RunTestEffect effect)
        {
            string path = Folder + "/" + name + ".asset";
            var holder = ScriptableObject.CreateInstance<RunTestRefHolder>();
            holder.effect = effect;
            AssetDatabase.CreateAsset(holder, path);
            return path;
        }

        // Every value the asset holds as Unity loads it, managed references with their type and fields included.
        static string Values(string path)
        {
            System.Func<System.Collections.Generic.IEnumerable<Object>, string> json = all => string.Join("\n", all.Select(o => JsonUtility.ToJson(o)).ToArray());
            if (path.EndsWith(".unity"))
            {
                string found = null;
                InScene(path, scene => found = json(scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<RunTestRefs>(true)).Cast<Object>()));
                return found;
            }
            return json(AssetDatabase.LoadAllAssetsAtPath(path).Where(o => o is RunTestRefs || o is RunTestRefHolder).OrderBy(o => o.name));
        }

        // Renames the class in the type names a file holds, as a rename in C# leaves it. Not in the texts of Fill.
        static void Break(string path, string cls, string gone)
        {
            string text = Text(path);
            string broken = System.Text.RegularExpressions.Regex.Replace(text, System.Text.RegularExpressions.Regex.Escape(cls) + "(?![A-Za-z])", gone);
            Assert.AreNotEqual(text, broken, path + " does not hold " + cls);
            File.WriteAllText(DotAssetPaths.Absolute(path), broken);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        }

        static string[] MissingTypes(JObject report)
        {
            return (report["MissingTypes"] ?? new JArray()).Select(g => (string)g["Type"]).ToArray();
        }

        [TestCase("RunTestFreeze", "RunTestGone", "DotAsset.Tests.")]
        [TestCase("RunTestOuter/Inner", "RunTestOuter/Gone", "DotAsset.Tests.")]
        [TestCase("RunTestGlobalEffect", "RunTestGone", "")]
#if UNITY_2023_1_OR_NEWER
        // Only as an argument of generic classes, which Unity 2022.3 does not store.
        [TestCase("RunTestPayload", "RunTestGone", "DotAsset.Tests.")]
#endif
        public void RenameSerializeReferenceTypeReachesVariantsAndScenes(string cls, string gone, string ns)
        {
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            string own = Prefab<RunTestRefs>("Own", r => Fill(r, 100));
            string plain = Prefab<RunTestRefs>("Plain", r => r.item = new RunTestBurn { x = 1 });
            // Sorted before the prefab it is a variant of, so it is rewritten and imported first.
            string variant = Variant("AVariant", plain, r => Fill(r, 200), r => Fill(r, 300));
            string nest = Folder + "/Nest.prefab";
            var root = new GameObject("Nest");
            Instance(plain, default(UnityEngine.SceneManagement.Scene), root.transform, r => Fill(r, 400));
            Instance(plain, default(UnityEngine.SceneManagement.Scene), root.transform, r => r.note = "as it is");
            PrefabUtility.SaveAsPrefabAsset(root, nest);
            Object.DestroyImmediate(root);
            string scene = SceneWith("Refs", s =>
            {
                Instance(plain, s, null, r => Fill(r, 500));
                Own(s, r => Fill(r, 600));
            });
            // Overrides a text inside the managed reference of its base. The file names no type, only the text does.
            string text = Variant("Text", own, r => r.item.label = "DotAsset.Tests.Runtime " + ns + gone);
            string[] files = { own, variant, nest, scene };
            string[] all = { own, variant, nest, scene, plain, text };
            string[] texts = all.Select(Text).ToArray();
            string[] values = all.Select(Values).ToArray();
            string[] flat = values.Select(v => v.Replace("\n", " ")).ToArray();
            StringAssert.Contains("\"x\":500", flat[3], "the values do not show the managed references");
            Report("AuditMissingReference", 0, "", Folder);

            foreach (string file in files)
            {
                Break(file, cls, gone);
                Assert.AreNotEqual(values[System.Array.IndexOf(all, file)], Values(file), file + " still loads its data");
            }
            string old = RefsAssembly + " " + ns + gone;
            JObject report = Report("AuditMissingReference", 3, "", Folder);
            foreach (string file in files)
            {
                Assert.IsTrue(HasIssue(report, "R5", file), file + "\n" + report);
            }
            Assert.AreEqual(files.Length, ((JArray)report["Issues"]).Count, "one issue for each file with the type\n" + report);
            Assert.AreEqual(new[] { old }, MissingTypes(report));

            string args = "-from=\"" + old + "\" -to=\"" + RefsAssembly + " " + ns + cls + "\" -scandir=" + Folder;
            string[] broken = files.Select(Text).ToArray();
            RunResult dry = Ok("RenameSerializeReferenceType", args);
            Assert.AreEqual(files.OrderBy(f => f), dry.Plan.Select(p => (string)p["Path"]).OrderBy(f => f));
            Assert.AreEqual(broken, files.Select(Text).ToArray(), "the dry run wrote");
            Ok("RenameSerializeReferenceType", args + " -apply");
            for (int i = 0; i < all.Length; i++)
            {
                Assert.AreEqual(texts[i], Text(all[i]), all[i] + " is not the file it was");
                Assert.AreEqual(values[i], Values(all[i]), all[i] + " does not load the values it had");
            }
            Report("AuditMissingReference", 0, "", Folder);
        }

        [Test]
        public void ResaveAssetRefusesDataOfAMissingType()
        {
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            string own = Prefab<RunTestRefs>("Own", r => Fill(r, 100));
            string plain = Prefab<RunTestRefs>("Plain", r => r.item = new RunTestBurn { x = 1 });
            string added = Variant("Added", plain, r => { }, r => r.item = new RunTestFreeze { x = 2 });
            var paths = new List<string> { own, added };
#if UNITY_2023_1_OR_NEWER
            // Unity 2022.3 stores no generic class in a [SerializeReference] field.
            paths.Add(Prefab<RunTestRefs>("Box", r => r.item = new RunTestBox<RunTestFreeze> { held = new RunTestFreeze { x = 3 } }));
#endif
            // A ScriptableObject stored in a prefab.
            string sub = Prefab<BoxCollider>("Sub", c => { });
            var holder = ScriptableObject.CreateInstance<RunTestRefHolder>();
            holder.name = "Held";
            holder.effect = new RunTestFreeze { x = 4 };
            AssetDatabase.AddObjectToAsset(holder, sub);
            AssetDatabase.SaveAssetIfDirty(holder);
            paths.Add(sub);
            foreach (string path in paths)
            {
                string values = Values(path);
                Break(path, "RunTestFreeze", "RunTestGone");
                Assert.AreNotEqual(values, Values(path), path + " still loads its data");
                string file = Text(path);
                foreach (string args in new[] { "", "-apply" })
                {
                    RunResult r = Run("ResaveAsset", args, path);
                    string lines = string.Join("\n", r.Lines.ToArray());
                    Assert.AreEqual(1, r.ExitCode, path + " " + args + "\n" + lines);
                    StringAssert.Contains(path + ". Reason: holds [SerializeReference] data of type " + Gone + ", which no compiled class has; a resave would delete it. Run RenameSerializeReferenceType first", lines);
                    Assert.AreEqual(file, Text(path), "the refused resave wrote " + path);
                }
                Assert.IsTrue(HasIssue(Report("AuditMissingReference", 3, "", path), "R5", path), path);
                // Writes the .meta alone.
                Ok("ResaveAsset", "-metaonly -apply", path);
                Assert.AreEqual(file, Text(path));
                Ok("RenameSerializeReferenceType", "-from=\"" + Gone + "\" -to=DotAsset.Tests.RunTestFreeze -scandir=" + Folder + " -apply");
                Ok("ResaveAsset", "-apply", path);
                Assert.AreEqual(values, Values(path), path);
            }
        }

        [Test]
        public void ResaveAssetWarnsOfAMissingTypeItsFileKeeps()
        {
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            string plain = Prefab<RunTestRefs>("Plain", r => r.item = new RunTestBurn { x = 1 });
            string variant = Variant("Variant", plain, r => Fill(r, 200));
            string placed = SceneWith("Placed", s => Instance(plain, s, null, r => Fill(r, 300)));
            string scene = SceneWith("Own", s => Own(s, r => Fill(r, 400)));
            string asset = EffectAsset("Effect", new RunTestFreeze { x = 5 });
            string[] files = { variant, placed, scene, asset };
            string[] values = files.Select(Values).ToArray();
            foreach (string file in files)
            {
                Break(file, "RunTestFreeze", "RunTestGone");
            }
            foreach (string args in new[] { "", "-apply" })
            {
                // Not Ok: Unity logs errors of its own about the missing type.
                RunResult r = Run("ResaveAsset", args, Folder);
                Assert.AreEqual(0, r.ExitCode, string.Join("\n", r.Lines.ToArray()));
                foreach (string file in files)
                {
                    Assert.IsTrue(r.Lines.Any(l => l.StartsWith("W " + file + " holds [SerializeReference] data of type " + Gone + ",")), file + "\n" + string.Join("\n", r.Lines.ToArray()));
                }
                Assert.AreEqual(files.Length, r.Lines.Count(l => l.StartsWith("W ") && l.Contains("[SerializeReference]")), "a healthy file has a warning\n" + string.Join("\n", r.Lines.ToArray()));
            }
            Ok("RenameSerializeReferenceType", "-from=\"" + Gone + "\" -to=DotAsset.Tests.RunTestFreeze -scandir=" + Folder + " -apply");
            for (int i = 0; i < files.Length; i++)
            {
                Assert.AreEqual(Fields(values[i]), Fields(Values(files[i])), files[i] + " lost data");
            }
        }

        // The resave of a file with a missing type adds an empty entry to its list, the rest must be equal.
        static string Fields(string values)
        {
            return System.Text.RegularExpressions.Regex.Replace(values.Replace("\"", string.Empty), @"\{rid:-2,type:\{class:,ns:,asm:\},data:\{\}\},?", string.Empty);
        }

        [Test]
        public void ResaveAssetTakesASceneWithAMovedFromType()
        {
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            string plain = Prefab<RunTestRefs>("Plain", r => r.item = new RunTestBurn { x = 1 });
            string moved = Prefab<RunTestRefs>("Moved", r => r.item = new RunTestMovedNew { x = 2 });
            string variant = Variant("Variant", plain, r => r.item = new RunTestMovedNew { x = 3 });
            string asset = EffectAsset("Effect", new RunTestMovedNew { x = 4 });
            string scene = SceneWith("Refs", s =>
            {
                Instance(plain, s, null, r => r.item = new RunTestMovedNew { x = 5 });
                Own(s, r => r.item = new RunTestMovedNew { x = 6 });
            });
            string[] files = { moved, variant, asset, scene };
            string[] values = files.Select(Values).ToArray();
            foreach (string file in files)
            {
                Break(file, "RunTestMovedNew", "RunTestMovedOld");
            }
            // Only a scene, which the audit does not open, is reported for a type [MovedFrom] covers.
            JObject report = Report("AuditMissingReference", 3, "", Folder);
            Assert.AreEqual(new[] { scene }, report["Issues"].Select(i => (string)i["Asset"]).ToArray(), report.ToString());
            Ok("ResaveAsset", "", Folder);
            Ok("ResaveAsset", "-apply", Folder);
            Assert.AreEqual(values, files.Select(Values).ToArray());
            StringAssert.Contains("class: RunTestMovedNew,", Text(scene));
        }

        [Test]
        public void AuditMissingReferenceOpensOnlyPrefabsThatNameAMissingType()
        {
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            string own = Prefab<RunTestRefs>("Own", r => { r.item = new RunTestFreeze { x = 1 }; r.note = "own"; });
            Prefab<RunTestRefs>("Healthy", r => { r.item = new RunTestBurn { x = 2 }; r.note = "healthy"; });
            Variant("Inherits", own, r => r.note = "inherits");
            Break(own, "RunTestFreeze", "RunTestGone");
            RunTestRefs.Loaded.Clear();
            Report("AuditMissingReference", 3, "", Folder);
            CollectionAssert.Contains(RunTestRefs.Loaded, "own");
            CollectionAssert.DoesNotContain(RunTestRefs.Loaded, "healthy");
            CollectionAssert.DoesNotContain(RunTestRefs.Loaded, "inherits");
        }
    }
}
