using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DotAsset.Tests
{
    // What every Edit and Migrate run owes its target, over the registry: a run without a case here fails the first test.
    // (1) Another program changed the file while Unity still holds the old content and imported nothing: the change
    // stays, next to the run's own. (2) Unity has the scene asset loaded, as after a dry run: the run works.
    public sealed partial class TargetGuardTests : RunFixture
    {
        // One run on one target. From becomes To in the file (or its .meta) behind Unity's back.
        sealed class Guarded
        {
            public string Path;
            public bool Meta;
            public string From;
            public string To;
            public string Args;
            public string Asset;
            // What the run itself writes, in the same file, and what it takes out.
            public string Mine;
            public string Gone;
            // Where the file is afterwards, when not at Path.
            public string After;
            // The run must refuse and leave the file as the other program wrote it.
            public bool Refuses;
            public Action Then;
        }

        const string Clip = Folder + "/Wave.anim";
        const string Blue = Folder + "/Blue.mat";
        const string Tint = Folder + "/Tint.mat";
        const string Moved = Folder + "/Moved.asset";
        const string Physics3D = "ProjectSettings/DynamicsManager.asset";
        const string GhostGuid = "d07a55e7d07a55e7d07a55e7d07a55e7";
        const string RefsAssembly = "DotAsset.Tests.Runtime DotAsset.Tests.";
        const string Queue = "m_CustomRenderQueue: -1";
        const string TheirQueue = "m_CustomRenderQueue: 2901";

        // By run name, with a ": detail" where a run writes several kinds of file.
        static readonly Dictionary<string, Func<TargetGuardTests, Guarded>> OnDisk = new Dictionary<string, Func<TargetGuardTests, Guarded>>
        {
            { "EditAsset", t => new Guarded
                {
                    Path = Red, From = Queue, To = TheirQueue, Mine = "m_DoubleSidedGI: 1",
                    Args = t.Target(Red, "'Properties': {'m_DoubleSidedGI': true}"),
                } },
            { "EditAsset: sub-asset", t => new Guarded
                {
                    Path = NewBundle(), From = "damage: 1", To = "damage: 2", Mine = "enabled: 1",
                    Args = t.Target(Moved, "'Sub': 'Inner', 'Properties': {'enabled': true}"),
                } },
            { "EditMaterial", t => new Guarded
                {
                    Path = Red, From = Queue, To = TheirQueue, Mine = "m_DoubleSidedGI: 1", Args = t.Target(Red, "'DoubleSidedGI': true"),
                } },
            { "EditImporter: texture", t => new Guarded
                {
                    Path = NewPng(), Meta = true, From = "isReadable: 0", To = "isReadable: 1", Mine = "enableMipMap: 0",
                    Args = t.Target(Folder + "/Dot.png", "'Texture': {'Mipmaps': false}"),
                } },
            { "EditImporter: model", t => new Guarded
                {
                    Path = NewModel(), Meta = true, From = "globalScale: 1", To = "globalScale: 2", Mine = "isReadable: 1",
                    Args = t.Target(Folder + "/Tri.obj", "'Properties': {'m_IsReadable': true}"),
                } },
            { "EditAnimatorController", t => new Guarded
                {
                    Path = Door, From = "m_Name: Closed", To = "m_Name: Shut", Mine = "m_Name: Fast",
                    Args = t.Target(Door, "'Ops': [{'Op': 'AddParameter', 'Name': 'Fast', 'Type': 'Bool'}]"),
                } },
            { "EditAnimationClip", t => new Guarded
                {
                    Path = NewClip(), From = "functionName: Step", To = "functionName: Stride", Mine = "m_LoopTime: 0",
                    Args = t.Target(Clip, "'Settings': {'LoopTime': false}"),
                } },
            { "EditPrefab", t => new Guarded
                {
                    Path = Crate, From = "m_Mass: 5", To = "m_Mass: 6", Mine = "m_Name: Arm",
                    Args = t.Target(Crate, "'Ops': [{'Op': 'AddGameObject', 'Parent': 'Crate', 'Name': 'Arm'}]"),
                } },
            { "EditScene", t => new Guarded
                {
                    Path = Scene, From = "m_FogDensity: 0.01", To = "m_FogDensity: 0.02", Mine = "m_Name: Arm",
                    Args = t.Target(Scene, "'Ops': [{'Op': 'AddGameObject', 'Name': 'Arm'}]"),
                } },
            { "EditProjectSettings", t => new Guarded
                {
                    Path = Physics3D, From = "m_BounceThreshold: 2", To = "m_BounceThreshold: 3", Mine = "m_Gravity: {x: 0, y: -20, z: 0}",
                    Args = t.Target(Physics3D, "'Properties': {'m_Gravity': [0, -20, 0]}"),
                } },
            { "DeleteAsset", t => new Guarded
                {
                    // The undo brings back the file that was there, not the one Unity knew.
                    Path = NewTint(), From = Queue, To = TheirQueue, Args = "-scandir=" + Folder, Asset = Tint,
                    Then = () => Ok("UndoRun", "-run=last -apply"),
                } },
            { "DuplicateAsset", t => new Guarded
                {
                    Path = Red, From = Queue, To = TheirQueue, Args = "-from=" + Red + " -to=" + Blue, After = Blue,
                } },
            { "MoveAsset", t => new Guarded
                {
                    Path = Red, From = Queue, To = TheirQueue, Args = "-from=" + Red + " -to=" + Blue, After = Blue,
                } },
            { "RebindAnimation", t => new Guarded
                {
                    Path = NewClip(), From = "functionName: Step", To = "functionName: Stride", Mine = "path: Body/ArmL",
                    Args = "-from=Body/Arm -to=Body/ArmL -scandir=" + Folder,
                } },
            { "RemapReference: asset", t =>
                {
                    NewBlue();
                    return new Guarded
                    {
                        Path = NewClip(), From = "functionName: Step", To = "functionName: Stride", Mine = AssetDatabase.AssetPathToGUID(Blue),
                        Args = "-from=" + Red + " -to=" + Blue + " -scandir=" + Folder,
                    };
                } },
            { "RemapReference: prefab", t =>
                {
                    NewBlue();
                    return new Guarded
                    {
                        Path = Crate, From = "m_Mass: 5", To = "m_Mass: 6", Mine = AssetDatabase.AssetPathToGUID(Blue),
                        Args = "-from=" + Red + " -to=" + Blue + " -scandir=" + Folder,
                    };
                } },
            { "RemapReference: model", t =>
                {
                    NewBlue();
                    return new Guarded
                    {
                        Path = NewModel(), Meta = true, From = "globalScale: 1", To = "globalScale: 2", Mine = AssetDatabase.AssetPathToGUID(Blue),
                        Args = "-from=" + Red + " -to=" + Blue + " -scandir=" + Folder,
                    };
                } },
            { "RemapScript", t => new Guarded
                {
                    Path = NewPrefab<RunTestOld>(), From = "m_IsTrigger: 0", To = "m_IsTrigger: 1", Mine = AssetDatabase.AssetPathToGUID(ScriptPath<RunTestNew>()),
                    Args = "-from=" + ScriptPath<RunTestOld>() + " -to=" + ScriptPath<RunTestNew>() + " -scandir=" + Folder,
                } },
            { "RemoveMissingScripts", t =>
                {
                    string ghost = NewPrefab<RunTestOld>();
                    Rewrite(ghost, AssetDatabase.AssetPathToGUID(ScriptPath<RunTestOld>()), GhostGuid);
                    return new Guarded { Path = ghost, From = "m_IsTrigger: 0", To = "m_IsTrigger: 1", Gone = GhostGuid, Args = "", Asset = ghost };
                } },
#if UNITY_6000_0_OR_NEWER
            { "RemoveMissingScripts: asset", t => new Guarded
                {
                    Path = NewBundle(GhostGuid), From = "damage: 1", To = "damage: 2", Gone = "m_Name: Inner", Args = "", Asset = Moved,
                } },
#endif
            { "RenameField", t =>
                {
                    string field = NewPrefab<RunTestField>();
                    Rewrite(field, "  health: 1", "  hp: 1");
                    return new Guarded
                    {
                        Path = field, From = "m_IsTrigger: 0", To = "m_IsTrigger: 1", Mine = "  health: 1",
                        Args = "-script=" + ScriptPath<RunTestField>() + " -from=hp -to=health -scandir=" + Folder,
                    };
                } },
            { "RenameSerializeReferenceType", t => new Guarded
                {
                    Path = NewRefs(), From = "m_IsTrigger: 0", To = "m_IsTrigger: 1", Mine = "class: RunTestFreeze",
                    Args = "-from=\"" + RefsAssembly + "RunTestGone\" -to=DotAsset.Tests.RunTestFreeze -scandir=" + Folder,
                } },
            { "RenameShaderProperty", t => new Guarded
                {
                    Path = NewTint(), From = Queue, To = TheirQueue, Mine = "_DotAssetTint", Args = "-from=_Color -to=_DotAssetTint", Asset = Tint,
                } },
            { "ResaveAsset", t => new Guarded { Path = Red, From = Queue, To = TheirQueue, Args = "", Asset = Red } },
            { "ResaveAsset: prefab", t => new Guarded { Path = Crate, From = "m_Mass: 5", To = "m_Mass: 6", Args = "", Asset = Crate } },
            { "ResaveAsset: scene", t => new Guarded { Path = Scene, From = "m_FogDensity: 0.01", To = "m_FogDensity: 0.02", Args = "", Asset = Scene } },
            { "ResaveAsset: import settings", t => new Guarded
                {
                    Path = NewPng(), Meta = true, From = "isReadable: 0", To = "isReadable: 1", Args = "", Asset = Folder + "/Dot.png",
                } },
            { "UndoRun", t =>
                {
                    Ok("EditMaterial", t.Target(Red, "'DoubleSidedGI': true") + " -apply");
                    return new Guarded { Path = Red, From = Queue, To = TheirQueue, Args = "-run=last", Refuses = true };
                } },
        };

        // The arguments of each run on the scene Unity has loaded, and its asset when it takes one.
        static readonly Dictionary<string, Func<TargetGuardTests, Guarded>> OnScene = new Dictionary<string, Func<TargetGuardTests, Guarded>>
        {
            { "EditScene", t => new Guarded { Args = t.Target(Scene, "'Ops': [{'Op': 'AddGameObject', 'Name': 'Arm'}]"), Mine = "m_Name: Arm" } },
            { "DeleteAsset", t => new Guarded { Args = "-scandir=" + Folder, Asset = Scene } },
            { "DuplicateAsset", t => new Guarded { Args = "-from=" + Scene + " -to=" + Folder + "/Copy.unity" } },
            { "MoveAsset", t => new Guarded { Args = "-from=" + Scene + " -to=" + Folder + "/Copy.unity" } },
            { "RemapReference", t =>
                {
                    NewBlue();
                    t.EditScene("{'Op': 'AddGameObject', 'Name': 'Ball', 'Components': [{'Type': 'MeshRenderer', 'Properties': {'m_Materials': ['" + Red + "']}}]}");
                    return new Guarded { Args = "-from=" + Red + " -to=" + Blue + " -scandir=" + Folder, Mine = AssetDatabase.AssetPathToGUID(Blue) };
                } },
            { "RemapReference: prefab", t =>
                {
                    Assert.IsTrue(AssetDatabase.CopyAsset(Crate, Folder + "/Crate2.prefab"));
                    return new Guarded
                    {
                        Args = "-from=" + Crate + " -to=" + Folder + "/Crate2.prefab -scandir=" + Folder,
                        Mine = AssetDatabase.AssetPathToGUID(Folder + "/Crate2.prefab"),
                    };
                } },
            { "RemapScript", t =>
                {
                    t.EditScene("{'Op': 'AddGameObject', 'Name': 'Unit', 'Components': ['RunTestOld']}");
                    return new Guarded
                    {
                        Args = "-from=" + ScriptPath<RunTestOld>() + " -to=" + ScriptPath<RunTestNew>() + " -scandir=" + Folder,
                        Mine = AssetDatabase.AssetPathToGUID(ScriptPath<RunTestNew>()),
                    };
                } },
            { "RemoveMissingScripts", t =>
                {
                    t.EditScene("{'Op': 'AddGameObject', 'Name': 'Unit', 'Components': ['RunTestOld']}");
                    Rewrite(Scene, AssetDatabase.AssetPathToGUID(ScriptPath<RunTestOld>()), GhostGuid);
                    return new Guarded { Args = "", Asset = Scene, Gone = GhostGuid };
                } },
            { "RenameField", t =>
                {
                    t.EditScene("{'Op': 'AddGameObject', 'Name': 'Unit', 'Components': ['RunTestField']}");
                    Rewrite(Scene, "  health: 1", "  hp: 1");
                    return new Guarded { Args = "-script=" + ScriptPath<RunTestField>() + " -from=hp -to=health -scandir=" + Folder, Mine = "  health: 1" };
                } },
            { "RenameSerializeReferenceType", t =>
                {
                    t.EditScene("{'Op': 'AddGameObject', 'Name': 'Unit', 'Components': [{'Type': 'RunTestRefs', 'Properties': {'item': {'$type': 'RunTestFreeze', 'x': 7}}}]}");
                    Rewrite(Scene, "class: RunTestFreeze", "class: RunTestGone");
                    return new Guarded
                    {
                        Args = "-from=\"" + RefsAssembly + "RunTestGone\" -to=DotAsset.Tests.RunTestFreeze -scandir=" + Folder, Mine = "class: RunTestFreeze",
                    };
                } },
            { "ResaveAsset", t => new Guarded { Args = "", Asset = Scene } },
            { "UndoRun", t =>
                {
                    t.EditScene("{'Op': 'AddGameObject', 'Name': 'Arm'}");
                    return new Guarded { Args = "-run=last", Gone = "m_Name: Arm" };
                } },
        };

        static readonly Dictionary<string, string> NoScene = new Dictionary<string, string>
        {
            { "EditAnimationClip", "writes clips" },
            { "EditAnimatorController", "writes controllers" },
            { "EditAsset", "refuses a scene and names EditScene" },
            { "EditImporter", "writes import settings" },
            { "EditMaterial", "writes materials" },
            { "EditPrefab", "writes prefabs" },
            { "EditProjectSettings", "writes ProjectSettings/" },
            { "RebindAnimation", "writes the files that hold clips" },
            { "RenameShaderProperty", "writes materials" },
        };

        byte[] physics;

        [SetUp]
        public void KeepPhysics()
        {
            physics = File.ReadAllBytes(Absolute(Physics3D));
        }

        [TearDown]
        public void PutPhysicsBack()
        {
            if (File.ReadAllBytes(Absolute(Physics3D)).SequenceEqual(physics))
            {
                return;
            }
            File.WriteAllBytes(Absolute(Physics3D), physics);
            AssetDatabase.ImportAsset(Physics3D);
            Object live = AssetDatabase.LoadAllAssetsAtPath(Physics3D).First(o => o != null);
            Object loaded = InternalEditorUtility.LoadSerializedFileAndForget(Physics3D)[0];
            EditorUtility.CopySerialized(loaded, live);
            EditorUtility.ClearDirty(live);
            Object.DestroyImmediate(loaded, true);
        }

        string Target(string path, string rest)
        {
            return Spec("{'Targets': [{'AssetPath': '" + path + "', " + rest + "}]}");
        }

        void EditScene(string op)
        {
            Ok("EditScene", Target(Scene, "'Ops': [" + op + "]") + " -apply");
        }

        static void NewBlue()
        {
            AssetDatabase.CreateAsset(new Material(Shader.Find("Unlit/Color")), Blue);
        }

        static string NewTint()
        {
            AssetDatabase.CreateAsset(new Material(Shader.Find("Unlit/Color")), Tint);
            return Tint;
        }

        static string NewPng()
        {
            string png = Folder + "/Dot.png";
            WritePng(png);
            return png;
        }

        // Its material slot is remapped to Red.
        static string NewModel()
        {
            string model = Folder + "/Tri.obj";
            File.WriteAllText(Absolute(model), "o Tri\nv 0 0 0\nv 1 0 0\nv 0 1 0\nusemtl Mat0\nf 1 2 3\n");
            AssetDatabase.ImportAsset(model);
            var importer = (ModelImporter)AssetImporter.GetAtPath(model);
            importer.isReadable = false;
            importer.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), "Mat0"), AssetDatabase.LoadAssetAtPath<Material>(Red));
            importer.SaveAndReimport();
            return model;
        }

        // An item with the sub-asset Inner, whose script is gone when a GUID for it is given.
        static string NewBundle(string script = null)
        {
            var item = ScriptableObject.CreateInstance<ItemDefinition>();
            item.damage = 1;
            AssetDatabase.CreateAsset(item, Moved);
            var inner = ScriptableObject.CreateInstance<BundleConfig>();
            inner.name = "Inner";
            AssetDatabase.AddObjectToAsset(inner, item);
            AssetDatabase.SaveAssetIfDirty(item);
            if (script != null)
            {
                string text = Text(Moved).Replace(AssetDatabase.AssetPathToGUID(ScriptPath<BundleConfig>()), script);
                AssetDatabase.DeleteAsset(Moved);
                File.WriteAllText(Absolute(Moved), text);
                AssetDatabase.ImportAsset(Moved);
            }
            return Moved;
        }

        static string NewPrefab<T>(Action<T> set = null) where T : Component
        {
            string path = Folder + "/Unit.prefab";
            var go = new GameObject("Unit", typeof(BoxCollider));
            var component = go.AddComponent<T>();
            if (set != null)
            {
                set(component);
            }
            PrefabUtility.SaveAsPrefabAsset(go, path);
            Object.DestroyImmediate(go);
            return path;
        }

        static string NewRefs()
        {
            string path = NewPrefab<RunTestRefs>(r => r.item = new RunTestFreeze { x = 7 });
            Rewrite(path, "class: RunTestFreeze", "class: RunTestGone");
            return path;
        }

        static string FileOf(Guarded g, string path)
        {
            return Text(path + (g.Meta ? ".meta" : string.Empty));
        }

        // Another program writes the file, Unity is not told and keeps what it has loaded.
        static Object[] ChangeOnDisk(Guarded g)
        {
            // Unity logs an error when all objects of a scene are asked for.
            Object[] objects = g.Path == Scene ? new[] { AssetDatabase.LoadMainAssetAtPath(Scene) } : AssetDatabase.LoadAllAssetsAtPath(g.Path);
            Object[] held = objects.Concat(new Object[] { AssetImporter.GetAtPath(g.Path) }).ToArray();
            string file = Absolute(g.Path + (g.Meta ? ".meta" : string.Empty));
            string text = File.ReadAllText(file);
            StringAssert.Contains(g.From, text);
            File.WriteAllText(file, text.Replace(g.From, g.To));
            return held;
        }

        static string Lines(RunResult r)
        {
            return "exit " + r.ExitCode + "\n" + string.Join("\n", r.Lines.ToArray());
        }

        static IEnumerable<string> RunsThatWrite()
        {
            return CommandRegistry.All.Values
                .Where(c => c.GetType().Assembly == typeof(DotAssetCommand).Assembly && (c.Group == CommandGroup.Edit || c.Group == CommandGroup.Migrate))
                .Select(c => c.Name);
        }

        static string RunOf(string name)
        {
            return name.Split(':')[0];
        }

        [Test]
        public void EveryRunThatWritesHasACase()
        {
            string[] runs = RunsThatWrite().OrderBy(n => n, StringComparer.Ordinal).ToArray();
            Assert.Greater(runs.Length, 15);
            CollectionAssert.AreEqual(runs, OnDisk.Keys.Select(RunOf).Distinct().OrderBy(n => n, StringComparer.Ordinal), "OnDisk: a file changed by another program");
            CollectionAssert.AreEqual(runs, OnScene.Keys.Select(RunOf).Distinct().Concat(NoScene.Keys).OrderBy(n => n, StringComparer.Ordinal),
                "OnScene: a scene Unity has loaded, or NoScene with the reason");
        }

        static IEnumerable<string> DiskCases()
        {
            return OnDisk.Keys;
        }

        static IEnumerable<string> SceneCases()
        {
            return OnScene.Keys;
        }

        [Test]
        public void AChangeAnotherProgramMadeIsKept([ValueSource("DiskCases")] string name)
        {
            Guarded g = OnDisk[name](this);
            Object[] held = ChangeOnDisk(g);
            string theirs = FileOf(g, g.Path);

            RunResult r = Run(RunOf(name), g.Args + " -apply", g.Asset == null ? new string[0] : new[] { g.Asset });

            GC.KeepAlive(held);
            if (g.Refuses)
            {
                Assert.AreEqual(1, r.ExitCode, Lines(r));
                Assert.AreEqual(theirs, FileOf(g, g.Path), Lines(r));
                return;
            }
            Assert.AreEqual(0, r.ExitCode, Lines(r));
            Assert.AreEqual(0, r.Errors, Lines(r));
            if (g.Then != null)
            {
                g.Then();
            }
            string now = FileOf(g, g.After ?? g.Path);
            Assert.IsTrue(now.Contains(g.To), "the other program's change is gone, " + Lines(r));
            if (g.Mine != null)
            {
                Assert.IsTrue(now.Contains(g.Mine), "the run did not write, " + Lines(r));
            }
            if (g.Gone != null)
            {
                Assert.IsFalse(now.Contains(g.Gone), "the run did not write, " + Lines(r));
            }
        }

        // The dry run plans from the file as it is, and still writes nothing. The -apply after it keeps the change too.
        [Test]
        public void ADryRunReadsTheChangeAndWritesNothing([ValueSource("DiskCases")] string name)
        {
            Guarded g = OnDisk[name](this);
            Object[] held = ChangeOnDisk(g);
            string file = Text(g.Path);
            string meta = File.Exists(Absolute(g.Path + ".meta")) ? Text(g.Path + ".meta") : null;
            string[] assets = g.Asset == null ? new string[0] : new[] { g.Asset };

            RunResult dry = Run(RunOf(name), g.Args, assets);

            GC.KeepAlive(held);
            Assert.AreEqual(g.Refuses ? 1 : 0, dry.ExitCode, Lines(dry));
            Assert.AreEqual(file, Text(g.Path), "the dry run wrote, " + Lines(dry));
            Assert.AreEqual(meta, meta == null ? null : Text(g.Path + ".meta"), "the dry run wrote the .meta, " + Lines(dry));
            if (!g.Refuses)
            {
                RunResult r = Ok(RunOf(name), g.Args + " -apply", assets);
                if (g.Then != null)
                {
                    g.Then();
                }
                Assert.IsTrue(FileOf(g, g.After ?? g.Path).Contains(g.To), "the other program's change is gone, " + Lines(r));
            }
        }

        // Ok also fails on an error Unity logs in a run that ends with exit 0.
        [Test]
        public void ALoadedSceneIsWritten([ValueSource("SceneCases")] string name)
        {
            Guarded g = OnScene[name](this);
            string[] assets = g.Asset == null ? new string[0] : new[] { g.Asset };
            foreach (string apply in new[] { string.Empty, " -apply" })
            {
                Assert.IsNotNull(AssetDatabase.LoadMainAssetAtPath(Scene));
                Assert.IsTrue(AssetDatabase.IsMainAssetAtPathLoaded(Scene));
                Ok(RunOf(name), g.Args + apply, assets);
            }
            if (g.Mine != null)
            {
                StringAssert.Contains(g.Mine, Text(Scene));
            }
            if (g.Gone != null)
            {
                StringAssert.DoesNotContain(g.Gone, Text(Scene));
            }
        }

        static void OnDiskChange(string file, string from, string to)
        {
            string text = File.ReadAllText(Absolute(file));
            StringAssert.Contains(from, text);
            File.WriteAllText(Absolute(file), text.Replace(from, to));
        }

        static int TimesReadAgain(RunResult r)
        {
            return r.Lines.Count(l => l.StartsWith("I read ") && l.EndsWith(" again, it was changed on disk"));
        }

        // The first save must not make the file look changed by somebody else, and nothing of it may be read away.
        [TestCase("EditAsset", Red, "'Properties': {'m_DoubleSidedGI': true}", "'Properties': {'m_EnableInstancingVariants': true}",
            "m_CustomRenderQueue: -1", "m_CustomRenderQueue: 2901", "m_DoubleSidedGI: 1", "m_EnableInstancingVariants: 1")]
        [TestCase("EditMaterial", Red, "'DoubleSidedGI': true", "'EnableInstancing': true",
            "m_CustomRenderQueue: -1", "m_CustomRenderQueue: 2901", "m_DoubleSidedGI: 1", "m_EnableInstancingVariants: 1")]
        [TestCase("EditImporter", Folder + "/Dot.png", "'Texture': {'Mipmaps': false}", "'Texture': {'WrapMode': 'Clamp'}",
            "isReadable: 0", "isReadable: 1", "enableMipMap: 0", "wrapU: 1")]
        public void ATargetListedTwiceKeepsAllThreeChanges(string run, string path, string first, string second, string from, string to, string one, string two)
        {
            string file = run == "EditImporter" ? NewPng() + ".meta" : path;
            Object[] held = AssetDatabase.LoadAllAssetsAtPath(path);
            OnDiskChange(file, from, to);
            string target = "{'AssetPath': '" + path + "', ";
            RunResult r = Ok(run, Spec("{'Targets': [" + target + first + "}, " + target + second + "}]}") + " -apply");
            GC.KeepAlive(held);
            string now = Text(file);
            foreach (string change in new[] { to, one, two })
            {
                Assert.IsTrue(now.Contains(change), change + " is gone, " + Lines(r));
            }
            Assert.AreEqual(1, TimesReadAgain(r), Lines(r));
            Assert.AreEqual(0, TimesReadAgain(Ok(run, Spec("{'Targets': [" + target + first + "}]}") + " -apply")), "the run's own save counts as a change");
        }

        // What refers to the asset, in memory and in other assets, still finds it, with both changes.
        [Test]
        public void WhatRefersToTheAssetStillFindsIt()
        {
            NewBundle();
            var item = AssetDatabase.LoadAssetAtPath<ItemDefinition>(Moved);
            BundleConfig inner = AssetDatabase.LoadAllAssetsAtPath(Moved).OfType<BundleConfig>().Single();
            var holder = ScriptableObject.CreateInstance<RunTestHolder>();
            holder.any = inner;
            AssetDatabase.CreateAsset(holder, Folder + "/Holder.asset");
            var red = AssetDatabase.LoadAssetAtPath<Material>(Red);
            var go = new GameObject("Ball", typeof(MeshRenderer));
            try
            {
                go.GetComponent<MeshRenderer>().sharedMaterial = red;
                OnDiskChange(Moved, "damage: 1", "damage: 2");
                OnDiskChange(Red, Queue, TheirQueue);

                Ok("EditAsset", Target(Moved, "'Sub': 'Inner', 'Properties': {'enabled': true}") + " -apply");
                Ok("EditMaterial", Target(Red, "'DoubleSidedGI': true") + " -apply");

                Assert.IsTrue(item != null && inner != null && red != null, "an object is gone");
                Assert.AreEqual(2, item.damage);
                Assert.IsTrue(inner.enabled);
                Assert.AreEqual(inner, holder.any);
                Assert.AreEqual(inner, AssetDatabase.LoadAllAssetsAtPath(Moved).OfType<BundleConfig>().Single());
                Assert.AreEqual(red, go.GetComponent<MeshRenderer>().sharedMaterial);
                Assert.AreEqual(2901, red.renderQueue);
                Assert.IsTrue(red.doubleSidedGI);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        // The asset one pair maps from is itself a file another pair changes, and is read again before the next file.
        [Test]
        public void AMappedAssetThatIsReadAgainStillMaps()
        {
            NewBlue();
            string[] paths = { Folder + "/A.asset", Folder + "/B.asset", Folder + "/Z.asset" };
            var made = paths.Select(p => ScriptableObject.CreateInstance<RunTestHolder>()).ToArray();
            for (int i = 0; i < paths.Length; i++)
            {
                made[i].any = i == 0 ? AssetDatabase.LoadAssetAtPath<Material>(Red) : i == 2 ? made[0] : null;
                AssetDatabase.CreateAsset(made[i], paths[i]);
            }
            OnDiskChange(paths[0], "m_EditorClassIdentifier: ", "m_EditorClassIdentifier: x");
            RunResult r = Ok("RemapReference", Spec("{'Pairs': [{'From': '" + Red + "', 'To': '" + Blue + "'}, {'From': '" + paths[0] + "', 'To': '" + paths[1] + "'}]}")
                + " -scandir=" + Folder + " -apply");
            Assert.AreEqual(1, TimesReadAgain(r), Lines(r));
            StringAssert.Contains(AssetDatabase.AssetPathToGUID(Blue), Text(paths[0]), Lines(r));
            StringAssert.Contains(AssetDatabase.AssetPathToGUID(paths[1]), Text(paths[2]), Lines(r));
        }

        [Test]
        public void UnsavedWorkIsNeverReadOver([Values("EditAsset", "EditMaterial", "RenameShaderProperty", "ResaveAsset")] string run)
        {
            NewTint();
            var tint = AssetDatabase.LoadAssetAtPath<Material>(Tint);
            tint.renderQueue = 2100;
            EditorUtility.SetDirty(tint);
            OnDiskChange(Tint, Queue, TheirQueue);
            string file = Text(Tint);
            string args = run == "EditAsset" ? Target(Tint, "'Properties': {'m_DoubleSidedGI': true}")
                : run == "EditMaterial" ? Target(Tint, "'DoubleSidedGI': true")
                : run == "RenameShaderProperty" ? "-from=_Color -to=_DotAssetTint" : string.Empty;
            foreach (string apply in new[] { string.Empty, " -apply" })
            {
                RunResult r = Run(run, args + apply, run.StartsWith("Edit") ? new string[0] : new[] { Tint });
                Assert.AreEqual(1, r.ExitCode, Lines(r));
                StringAssert.Contains(Tint + " has unsaved changes in the editor", Lines(r));
                Assert.AreEqual(2100, tint.renderQueue, "the unsaved work is gone");
                Assert.AreEqual(file, Text(Tint));
            }
            EditorUtility.ClearDirty(tint);
        }

        // Nothing but the target is read again: unsaved work in what is built from it or uses it stays.
        [Test]
        public void UnsavedWorkInAChildMaterialIsKept()
        {
            string child = Folder + "/Child.mat";
            AssetDatabase.CreateAsset(new Material(AssetDatabase.LoadAssetAtPath<Material>(Red)) { parent = AssetDatabase.LoadAssetAtPath<Material>(Red) }, child);
            var variant = AssetDatabase.LoadAssetAtPath<Material>(child);
            variant.SetFloat("_Glossiness", 0.25f);
            EditorUtility.SetDirty(variant);
            OnDiskChange(Red, Queue, TheirQueue);
            Ok("EditMaterial", Target(Red, "'DoubleSidedGI': true"));
            Assert.AreEqual(0.25f, variant.GetFloat("_Glossiness"), "the unsaved work is gone");
            Assert.IsTrue(EditorUtility.IsDirty(variant));
            EditorUtility.ClearDirty(variant);
        }

        // An import of a model, or of the base of a variant, does read over them.
        [Test]
        public void UnsavedWorkInAPrefabOfAModelIsKept()
        {
            string model = NewModel();
            string prefab = Folder + "/OfModel.prefab";
            var go = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(model));
            go.AddComponent<Rigidbody>().mass = 5;
            PrefabUtility.SaveAsPrefabAsset(go, prefab);
            Object.DestroyImmediate(go);
            var body = AssetDatabase.LoadAssetAtPath<GameObject>(prefab).GetComponent<Rigidbody>();
            body.mass = 77;
            EditorUtility.SetDirty(body);
            OnDiskChange(model + ".meta", "globalScale: 1", "globalScale: 2");
            RunResult r = Run("EditImporter", Target(model, "'Properties': {'m_IsReadable': true}"));
            Kept(r, model, prefab);
        }

        [Test]
        public void UnsavedWorkInAVariantIsKept()
        {
            var body = AssetDatabase.LoadAssetAtPath<GameObject>(Heavy).GetComponent<Rigidbody>();
            body.mass = 77;
            EditorUtility.SetDirty(body);
            OnDiskChange(Crate, "m_Mass: 5", "m_Mass: 6");
            Kept(Run("ResaveAsset", "", Crate), Crate, Heavy);
        }

        static void Kept(RunResult r, string changed, string unsaved)
        {
            var body = AssetDatabase.LoadAssetAtPath<GameObject>(unsaved).GetComponent<Rigidbody>();
            Assert.AreEqual(77, body.mass, "the unsaved work is gone, " + Lines(r));
            Assert.AreEqual(1, r.ExitCode, Lines(r));
            StringAssert.Contains(changed + " was changed on disk, and reading it again would drop the unsaved changes of " + unsaved, Lines(r));
            EditorUtility.ClearDirty(body);
        }

        [Test]
        public void ADeletedFileIsNotWrittenAgain([Values(false, true)] bool metaOnly)
        {
            var red = AssetDatabase.LoadAssetAtPath<Material>(Red);
            string gone = Absolute(Red) + (metaOnly ? ".meta" : string.Empty);
            byte[] bytes = File.ReadAllBytes(gone);
            File.Delete(gone);
            foreach (string apply in new[] { string.Empty, " -apply" })
            {
                RunResult r = Run("EditMaterial", Target(Red, "'DoubleSidedGI': true") + apply);
                Assert.AreEqual(1, r.ExitCode, Lines(r));
                StringAssert.Contains("was deleted on disk and Unity has not noticed", Lines(r));
                Assert.IsFalse(File.Exists(gone), "the deleted file is back");
            }
            Assert.IsTrue(red != null);
            File.WriteAllBytes(gone, bytes);
        }

        // As Git leaves a file with autocrlf: every line differs, the content does not.
        [Test]
        public void OnlyOtherLineEndingsAreNoReasonToFail()
        {
            File.WriteAllText(Absolute(Red), Text(Red).Replace("\r\n", "\n").Replace("\n", "\r\n"));
            Ok("EditMaterial", Target(Red, "'DoubleSidedGI': true"));
            Ok("EditMaterial", Target(Red, "'DoubleSidedGI': true") + " -apply");
            StringAssert.Contains("m_DoubleSidedGI: 1", Text(Red));
        }

        // A merge left its markers in the file. Unity cannot read it, and a save would throw one side away.
        [Test]
        public void AFileUnityCannotReadIsNotWrittenOver()
        {
            var red = AssetDatabase.LoadAssetAtPath<Material>(Red);
            OnDiskChange(Red, "  " + Queue, "<<<<<<< HEAD\n  " + Queue + "\n=======\n  " + TheirQueue + "\n>>>>>>> other");
            string file = Text(Red);
            RunResult r = Run("EditMaterial", Target(Red, "'DoubleSidedGI': true") + " -apply");
            GC.KeepAlive(red);
            Assert.AreEqual(file, Text(Red), Lines(r));
            Assert.AreEqual(1, r.ExitCode, Lines(r));
        }
    }
}
