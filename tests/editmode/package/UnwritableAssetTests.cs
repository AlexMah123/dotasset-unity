using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // r9-3: files a run can load but not write. A style sheet or UXML file is imported from text, so a change to the
    // loaded object never reaches it. A prefab with a Missing Script is one Unity does not save.
    public sealed class UnwritableAssetTests : RunFixture
    {
        const string DeadGuid = "d07a55e7d07a55e7d07a55e7d07a55e7";
        const string OldTex = Folder + "/Old.png";
        const string NewTex = Folder + "/New.png";
        const string Sheet = Folder + "/Sheet.uss";
        const string Page = Folder + "/Page.uxml";
        const string Ghost = Folder + "/Ghost.prefab";

        static string Lines(RunResult r)
        {
            return r.RunName + " exit " + r.ExitCode + "\n" + string.Join("\n", r.Lines.ToArray());
        }

        static void WriteUiFiles()
        {
            WritePng(OldTex);
            WritePng(NewTex);
            File.WriteAllText(Absolute(Sheet), ".a { background-image: url(\"Old.png\"); }\n");
            AssetDatabase.ImportAsset(Sheet);
            File.WriteAllText(Absolute(Page), "<ui:UXML xmlns:ui=\"UnityEngine.UIElements\">\n"
                + "  <ui:VisualElement style=\"background-image: url(&apos;Old.png&apos;);\" />\n</ui:UXML>\n");
            AssetDatabase.ImportAsset(Page);
        }

        // Saves go as a prefab, then takes the script of its RunTestOld components away.
        static string SaveBroken(GameObject go, string path)
        {
            PrefabUtility.SaveAsPrefabAsset(go, path);
            Object.DestroyImmediate(go);
            Break(path);
            return path;
        }

        static void Break(string path)
        {
            Rewrite(path, AssetDatabase.AssetPathToGUID(ScriptPath<RunTestOld>()), DeadGuid);
        }

        static string NewGhost()
        {
            var go = new GameObject("Ghost");
            go.AddComponent<RunTestOld>();
            return SaveBroken(go, Ghost);
        }

        static GameObject Instance(string prefab)
        {
            return (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(prefab));
        }

        static bool Dirty(string path)
        {
            return AssetDatabase.LoadAllAssetsAtPath(path).Any(o => o != null && EditorUtility.IsDirty(o));
        }

        [Test]
        public void RemapSaysNoToAStyleSheet()
        {
            WriteUiFiles();
            byte[] sheet = File.ReadAllBytes(Absolute(Sheet));
            byte[] page = File.ReadAllBytes(Absolute(Page));
            string args = "-from=" + OldTex + " -to=" + NewTex + " -scandir=" + Folder;
            foreach (string apply in new[] { string.Empty, " -apply", " -apply -atomic=false", string.Empty })
            {
                RunResult r = Run("RemapReference", args + apply);
                string lines = Lines(r);
                Assert.AreEqual(1, r.ExitCode, lines);
                CollectionAssert.AreEquivalent(new[] { Page, Sheet }, r.FailedTargets, lines);
                StringAssert.Contains(Sheet + " is imported from a text file, DotAsset cannot save changes to it yet", lines);
                StringAssert.Contains(Page + " is imported from a text file, DotAsset cannot save changes to it yet", lines);
                StringAssert.DoesNotContain("unsaved changes", lines);
                StringAssert.DoesNotContain("did not write", lines);
                Assert.IsFalse(Dirty(Sheet) || Dirty(Page), "a loaded object was left changed\n" + lines);
                CollectionAssert.Contains(AssetDatabase.GetDependencies(Sheet, false), OldTex);
            }
            CollectionAssert.AreEqual(sheet, File.ReadAllBytes(Absolute(Sheet)));
            CollectionAssert.AreEqual(page, File.ReadAllBytes(Absolute(Page)));
        }

        [Test]
        public void RemapPutsTheOtherFilesBackWhenAStyleSheetFails()
        {
            WriteUiFiles();
            var mat = new Material(Shader.Find("Unlit/Texture"));
            mat.mainTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(OldTex);
            string holder = Folder + "/Holder.mat";
            AssetDatabase.CreateAsset(mat, holder);
            byte[] before = File.ReadAllBytes(Absolute(holder));
            RunResult r = Run("RemapReference", "-from=" + OldTex + " -to=" + NewTex + " -scandir=" + Folder + " -apply");
            Assert.AreEqual(1, r.ExitCode, Lines(r));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(Absolute(holder)), Lines(r));
        }

        [Test]
        public void RemapIsSilentAboutAStyleSheetWithNothingToChange()
        {
            WriteUiFiles();
            string blue = Folder + "/Blue.mat";
            AssetDatabase.CreateAsset(new Material(Shader.Find("Unlit/Color")), blue);
            RunResult r = Ok("RemapReference", "-from=" + Red + " -to=" + blue + " -scandir=" + Folder + " -apply");
            StringAssert.DoesNotContain(Sheet, Lines(r));
            StringAssert.DoesNotContain(Page, Lines(r));
            Assert.AreEqual(blue, MaterialOf(Crate));
        }

        [Test]
        public void ResaveSaysNoToAMissingScript()
        {
            NewGhost();
            byte[] before = File.ReadAllBytes(Absolute(Ghost));
            foreach (string args in new[] { string.Empty, "-apply" })
            {
                RunResult r = Run("ResaveAsset", args, Ghost);
                string lines = Lines(r);
                Assert.AreEqual(1, r.ExitCode, lines);
                CollectionAssert.AreEqual(new[] { Ghost }, r.FailedTargets, lines);
                StringAssert.Contains(Ghost + " has a Missing Script, Unity does not save it. RemapScript or RemoveMissingScripts first", lines);
                StringAssert.DoesNotContain("resaved", lines);
            }
            CollectionAssert.AreEqual(before, File.ReadAllBytes(Absolute(Ghost)));
        }

        [Test]
        public void ResaveNamesThePrefabAMissingScriptComesFrom()
        {
            // Unity refuses these as well, the missing script is only inherited.
            string nested = Folder + "/Nested.prefab";
            string variant = Folder + "/Variant.prefab";
            string clean = Folder + "/Ghost.prefab";
            var go = new GameObject("Ghost");
            go.AddComponent<RunTestOld>();
            PrefabUtility.SaveAsPrefabAsset(go, clean);
            Object.DestroyImmediate(go);
            var parent = new GameObject("Nested");
            Instance(clean).transform.SetParent(parent.transform);
            PrefabUtility.SaveAsPrefabAsset(parent, nested);
            Object.DestroyImmediate(parent);
            GameObject instance = Instance(clean);
            PrefabUtility.SaveAsPrefabAsset(instance, variant);
            Object.DestroyImmediate(instance);
            Break(clean);
            foreach (string path in new[] { nested, variant })
            {
                RunResult r = Run("ResaveAsset", string.Empty, path);
                Assert.AreEqual(1, r.ExitCode, Lines(r));
                StringAssert.Contains(path + " has a Missing Script, Unity does not save it. RemapScript or RemoveMissingScripts first, on " + clean + " it comes from", Lines(r));

                // The refusal is Unity's own: without it nothing is written.
                System.DateTime time = File.GetLastWriteTimeUtc(Absolute(path));
                UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
                AssetDatabase.ForceReserializeAssets(new[] { path }, ForceReserializeAssetsOptions.ReserializeAssetsAndMetadata);
                Assert.AreEqual(time, File.GetLastWriteTimeUtc(Absolute(path)), path + " can be saved, do not refuse it");
            }
        }

        [Test]
        public void ResaveTakesHealthyFiles()
        {
            // A folder with prefabs, a variant and a scene, and a scene that itself holds a Missing Script: one false
            // refusal would put the whole folder back.
            string ghostScene = Folder + "/Ghost.unity";
            Ok("CreateAsset", Spec("{'Assets': [{'Kind': 'Scene', 'Path': '" + ghostScene
                + "', 'Ops': [{'Op': 'AddGameObject', 'Name': 'Own', 'Components': ['DotAsset.Tests.RunTestOld']}]}]}"));
            Break(ghostScene);
            WriteUiFiles();
            var files = new[] { Crate, Heavy, Scene, ghostScene, Red, Door };
            foreach (string path in files)
            {
                // A key no class has, gone once Unity wrote the file.
                Rewrite(path, "%TAG !u! tag:unity3d.com,2011:\n", "%TAG !u! tag:unity3d.com,2011:\n# stale\n");
            }
            Ok("ResaveAsset", string.Empty, Folder);
            Ok("ResaveAsset", "-apply", Folder);
            foreach (string path in files)
            {
                StringAssert.DoesNotContain("# stale", Text(path), path + " was not resaved");
            }
        }

        [Test]
        public void ResaveOfTheMetaTakesAMissingScript()
        {
            NewGhost();
            Ok("ResaveAsset", "-metaonly", Ghost);
            Ok("ResaveAsset", "-metaonly -apply", Ghost);
        }

        [Test]
        public void ResaveFailsAFileUnityCouldNotWrite()
        {
            // Unity 6.7 leaves a file alone when a resave would not change it, so take a line out for it to write back.
            string full = File.ReadAllText(Absolute(Red));
            string cut = full.Replace("  m_CustomRenderQueue: -1\n", string.Empty);
            Assert.AreNotEqual(full, cut);
            File.WriteAllText(Absolute(Red), cut);
            AssetDatabase.ImportAsset(Red, ImportAssetOptions.ForceUpdate);
            byte[] before = File.ReadAllBytes(Absolute(Red));
            RunResult r;
            using (new FileStream(Absolute(Red), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                r = Run("ResaveAsset", "-apply", Red);
            }
            Assert.AreEqual(1, r.ExitCode, Lines(r));
            CollectionAssert.AreEqual(new[] { Red }, r.FailedTargets, Lines(r));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(Absolute(Red)));
        }

        [Test]
        public void AMessageNamesAPathOnlyInFull()
        {
            Assert.IsTrue(AssetScan.Names("Error while saving Prefab: 'Assets/A.prefab'. Not allowed", "Assets/A.prefab"));
            Assert.IsTrue(AssetScan.Names("cannot write C:/Game/Assets/A.prefab.", "Assets/A.prefab"));
            Assert.IsFalse(AssetScan.Names("cannot write Assets/A.prefab.asset", "Assets/A.prefab"));
            Assert.IsFalse(AssetScan.Names("cannot write MyAssets/A.prefab", "Assets/A.prefab"));
            Assert.IsFalse(AssetScan.Names("cannot write Assets/A.prefabs/B.mat", "Assets/A.prefab"));
        }

        // The guard for the class. Every run that writes, on a folder with a .uss, a .uxml and a prefab with a Missing
        // Script: one that succeeds and says it wrote a file has changed the file or its .meta.
        [Test]
        public void NoRunClaimsAFileItDidNotWrite()
        {
            string asset = Folder + "/Made";
            var targets = new[] { Sheet, Page, Ghost };
            string dir = "-scandir=" + Folder;
            var runs = new Dictionary<string, System.Func<string, string[]>>
            {
                { "EditAnimationClip", p => Edit(p, "'Ops': [{'Op': 'SetEvent', 'Time': 0, 'Function': 'Step'}]") },
                { "EditAnimatorController", p => Edit(p, "'Ops': [{'Op': 'AddParameter', 'Name': 'P', 'Type': 'Bool'}]") },
                { "EditAsset", p => Edit(p, "'Properties': {'m_Name': 'Renamed'}") },
                { "EditImporter", p => Edit(p, "'Properties': {'m_UserData': 'x'}") },
                { "EditMaterial", p => Edit(p, "'RenderQueue': 2450") },
                { "EditPrefab", p => Edit(p, "'Ops': [{'Op': 'AddGameObject', 'Parent': 'Ghost', 'Name': 'Lid'}]") },
                { "EditProjectSettings", p => Edit(p, "'Properties': {'m_Name': 'Renamed'}") },
                { "EditScene", p => Edit(p, "'Ops': [{'Op': 'AddGameObject', 'Name': 'Lid'}]") },
                { "DeleteAsset", p => new[] { "-force -permanent", p } },
                { "DuplicateAsset", p => new[] { "-from=" + p + " -to=" + asset + Path.GetExtension(p) } },
                { "MoveAsset", p => new[] { "-from=" + p + " -to=" + asset + Path.GetExtension(p) } },
                { "RebindAnimation", p => new[] { "-from=Body -to=Torso " + dir } },
                { "RemapReference", p => new[] { "-from=" + OldTex + " -to=" + NewTex + " " + dir } },
                { "RemapScript", p => new[] { "-from=" + DeadGuid + " -to=" + ScriptPath<RunTestNew>() + " " + dir } },
                { "RemoveMissingScripts", p => new[] { string.Empty, p } },
                { "RenameField", p => new[] { "-script=" + ScriptPath<RunTestField>() + " -from=gone -to=other " + dir } },
                { "RenameSerializeReferenceType", p => new[] { "-from=\"Gone Gone\" -to=DotAsset.Tests.RunTestRefItem " + dir } },
                { "RenameShaderProperty", p => new[] { "-from=_Gone -to=_Color " + dir } },
                { "ResaveAsset", p => new[] { string.Empty, p } },
            };
            // UndoRun restores bytes, it never saves through Unity.
            CollectionAssert.AreEquivalent(CommandRegistry.All.Values
                .Where(c => c.GetType().Assembly == typeof(ResaveAssetCommand).Assembly && (c.Group == CommandGroup.Edit || c.Group == CommandGroup.Migrate))
                .Select(c => c.Name).Where(n => n != "UndoRun"), runs.Keys, "a run is missing here, or gone");
            var claims = new List<string>();
            foreach (var run in runs)
            {
                foreach (string target in targets)
                {
                    AssetDatabase.DeleteAsset(Folder + "/Made" + Path.GetExtension(target));
                    foreach (string t in targets)
                    {
                        AssetDatabase.DeleteAsset(t);
                    }
                    WriteUiFiles();
                    NewGhost();
                    // Stale metas, so that a resave has something to write.
                    foreach (string t in targets)
                    {
                        string meta = Absolute(t) + ".meta";
                        File.WriteAllText(meta, File.ReadAllText(meta).Replace("  assetBundleVariant: \n", string.Empty));
                    }
                    var before = targets.ToDictionary(t => t, State);
                    string[] args = run.Value(target);
                    RunResult r = Run(run.Key, args[0] + " -apply", args.Skip(1).ToArray());
                    foreach (string t in targets)
                    {
                        // "copied X -> Y" names the source, which a copy leaves alone.
                        bool claimed = r.ExitCode == 0 && r.Lines.Any(l => l.StartsWith("I ") && !l.StartsWith("I copied ") && AssetScan.Names(l, t));
                        if (claimed && State(t) == before[t])
                        {
                            claims.Add(t + " is as it was after " + Lines(r));
                        }
                    }
                    if (r.ExitCode != 0 && r.FailedTargets.Count > 0)
                    {
                        Assert.IsFalse(targets.Any(Dirty), "a refused file was left changed in memory\n" + Lines(r));
                    }
                }
            }
            Assert.IsEmpty(claims, string.Join("\n\n", claims.ToArray()));
        }

        string[] Edit(string path, string rest)
        {
            return new[] { Spec("{'Targets': [{'AssetPath': '" + path + "', " + rest + "}]}") };
        }

        static string State(string path)
        {
            return RunJournal.Hash(path) + "|" + (File.Exists(Absolute(path) + ".meta") ? File.ReadAllText(Absolute(path) + ".meta") : "absent");
        }
    }
}
