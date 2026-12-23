using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

namespace DotAsset.Tests
{
    // Settings files under ProjectSettings/: a run's change is on disk and in Unity's memory when it returns, and an
    // undo puts both back. TearDown writes every settings file back and loads it, whatever the test did.
    public sealed class ProjectSettingsTests : RunFixture
    {
        const string Player = "ProjectSettings/ProjectSettings.asset";
        const string Physics3D = "ProjectSettings/DynamicsManager.asset";
        const string Build = "ProjectSettings/EditorBuildSettings.asset";
        const string Graphics = "ProjectSettings/GraphicsSettings.asset";
        readonly Dictionary<string, byte[]> files = new Dictionary<string, byte[]>();

        [SetUp]
        public void KeepSettings()
        {
            files.Clear();
            foreach (string file in Directory.GetFiles(Absolute("ProjectSettings")))
            {
                files["ProjectSettings/" + Path.GetFileName(file)] = File.ReadAllBytes(file);
            }
        }

        [TearDown]
        public void PutSettingsBack()
        {
            foreach (string file in Directory.GetFiles(Absolute("ProjectSettings")).Where(f => !files.ContainsKey("ProjectSettings/" + Path.GetFileName(f))))
            {
                File.Delete(file);
            }
            foreach (var file in files)
            {
                Object live = Live(file.Key);
                bool same = File.ReadAllBytes(Absolute(file.Key)).SequenceEqual(file.Value);
                if (!same)
                {
                    File.WriteAllBytes(Absolute(file.Key), file.Value);
                }
                if (!same)
                {
                    AssetDatabase.ImportAsset(file.Key);
                }
                if (live != null && (!same || EditorUtility.IsDirty(live)))
                {
                    Object loaded = InternalEditorUtility.LoadSerializedFileAndForget(file.Key)[0];
                    EditorUtility.CopySerialized(loaded, live);
                    EditorUtility.ClearDirty(live);
                    Object.DestroyImmediate(loaded, true);
                }
            }
        }

        static Object Live(string path)
        {
            return AssetDatabase.LoadAllAssetsAtPath(path).FirstOrDefault(o => o != null);
        }

        void AssertAsBefore(params string[] except)
        {
            foreach (var file in files.Where(f => !except.Contains(f.Key)))
            {
                CollectionAssert.AreEqual(file.Value, File.ReadAllBytes(Absolute(file.Key)), file.Key + " changed");
            }
            Assert.AreEqual(files.Count, Directory.GetFiles(Absolute("ProjectSettings")).Length, "a file was left in ProjectSettings/");
        }

        static string Lines(RunResult r)
        {
            return string.Join("\n", r.Lines.ToArray());
        }

        static string Undo(RunResult r)
        {
            string journal = r.Outputs.Select(o => o.Replace('\\', '/')).FirstOrDefault(o => o.EndsWith("/journal.json"));
            Assert.IsNotNull(journal, "no journal\n" + Lines(r));
            return "-run=" + Path.GetFileName(Path.GetDirectoryName(journal)) + " -apply";
        }

        string Gravity(string value)
        {
            return Spec(@"{'Targets': [{'AssetPath': '" + Physics3D + @"', 'Properties': {'m_Gravity': " + value + "}}]}");
        }

        string Example()
        {
            return Spec(@"{'Targets': [
                {'AssetPath': '" + Player + @"',
                 'Properties': {'productName': 'My Game', 'activeInputHandler': 1},
                 'ArrayOps': [{'Property': 'applicationIdentifier', 'Append': {'first': 'Android', 'second': 'com.example.game'}}]},
                {'AssetPath': '" + Physics3D + @"', 'Properties': {'m_Gravity': [0, -20, 0]}}]}");
        }

        [Test]
        public void AddToBuildIsOnDisk()
        {
            string scene = Folder + "/Level.unity";
            RunResult r = Ok("CreateAsset", Spec(@"{'Assets': [{'Kind': 'Scene', 'Path': '" + scene + @"', 'AddToBuild': true}]}"));
            StringAssert.Contains(scene, Text(Build), "the scene list is only in memory");
            Assert.IsFalse(EditorUtility.IsDirty(Live(Build)), "the scene list is still marked unsaved");
            RunResult plan = Ok("UndoRun", Undo(r).Replace(" -apply", string.Empty));
            Assert.IsTrue(plan.Plan.Any(p => (string)p["Action"] == "remove from build" && (string)p["Path"] == scene), Lines(plan));
            Ok("UndoRun", Undo(r));
            Assert.IsFalse(File.Exists(Absolute(scene)));
            Assert.IsFalse(EditorBuildSettings.scenes.Any(s => s.path == scene));
            AssertAsBefore();
        }

        [Test]
        public void AMovedBuildSceneIsOnDisk()
        {
            string scene = Folder + "/Level.unity";
            string moved = Folder + "/Moved.unity";
            Ok("CreateAsset", Spec(@"{'Assets': [{'Kind': 'Scene', 'Path': '" + scene + @"', 'AddToBuild': true}]}"));
            RunResult r = Ok("MoveAsset", "-from=" + scene + " -to=" + moved + " -apply");
            Assert.AreEqual(EditorBuildSettings.scenes.Any(s => s.path == moved), Text(Build).Contains(moved), "the file does not say what the scene list says");
            Ok("UndoRun", Undo(r));
            Assert.IsTrue(EditorBuildSettings.scenes.Any(s => s.path == scene));
            StringAssert.Contains(scene, Text(Build));
            Assert.IsFalse(Text(Build).Contains(moved), "the undo left the moved path in the file");
        }

        [Test]
        public void AMapWrittenInAnyOrderPasses()
        {
            Object copy = InternalEditorUtility.LoadSerializedFileAndForget(Player)[0];
            try
            {
                var map = JArray.Parse(@"[{'first': 'iPhone', 'second': 'com.b'}, {'first': 'Android', 'second': 'com.a'}]");
                var wc = new WriteContext { Changes = new List<JObject>() };
                bool ok = PropertyIO.Write(copy, new JObject { ["applicationIdentifier"] = map }, null, wc);
                Assert.IsTrue(ok, string.Join("\n", wc.Errors.ToArray()));
                Assert.AreEqual(1, wc.Changes.Count);

                // The same entries in another order change nothing.
                wc = new WriteContext { Changes = new List<JObject>() };
                Assert.IsTrue(PropertyIO.Write(copy, new JObject { ["applicationIdentifier"] = map }, null, wc), string.Join("\n", wc.Errors.ToArray()));
                Assert.AreEqual(0, wc.Changes.Count, "an order Unity does not keep counts as a change");

                // A new key moves the entry, which its index does not follow.
                wc = new WriteContext { Changes = new List<JObject>() };
                Assert.IsTrue(PropertyIO.Write(copy, new JObject { ["applicationIdentifier[0].first"] = "tvOS", ["applicationIdentifier[0].second"] = "com.c" }, null, wc),
                    string.Join("\n", wc.Errors.ToArray()));
                Assert.AreEqual("applicationIdentifier", (string)wc.Changes.Single()["Property"]);

                // Unity keeps one entry per key, the other would be lost without a word.
                map[0]["first"] = "Android";
                wc = new WriteContext { Changes = new List<JObject>() };
                Assert.IsFalse(PropertyIO.Write(copy, new JObject { ["applicationIdentifier"] = map }, null, wc), "a key given twice passed");
            }
            finally
            {
                Object.DestroyImmediate(copy, true);
            }
        }

        [Test]
        public void ASettingIsOnDiskAndInMemory()
        {
            RunResult r = Ok("EditProjectSettings", Example() + " -apply");
            Assert.AreEqual("My Game", PlayerSettings.productName);
            Assert.AreEqual(new Vector3(0, -20, 0), Physics.gravity);
            StringAssert.Contains("productName: My Game", Text(Player));
            StringAssert.Contains("Android: com.example.game", Text(Player));
            StringAssert.Contains("{x: 0, y: -20, z: 0}", Text(Physics3D));
            Assert.IsNull(OpenWork.UnsavedIn(Player));
            StringAssert.Contains("restart", Lines(r));
            Assert.AreEqual(0, r.Errors, "Unity logged an error\n" + Lines(r));
            Assert.AreEqual(1, r.Warnings, Lines(r));
            JToken read = Export("AssetExport", Player)["Objects"][0]["Properties"];
            Assert.AreEqual("My Game", (string)read["productName"]);
            AssertAsBefore(Player, Physics3D);
        }

        [Test]
        public void UndoPutsFileAndMemoryBack()
        {
            string name = PlayerSettings.productName;
            Vector3 gravity = Physics.gravity;
            RunResult r = Ok("EditProjectSettings", Example() + " -apply");
            RunResult undo = Ok("UndoRun", Undo(r));
            AssertAsBefore();
            Assert.AreEqual(name, PlayerSettings.productName);
            Assert.AreEqual(gravity, Physics.gravity);
            Assert.IsNull(OpenWork.UnsavedIn(Player));
            // The undo is a run like any other, undoing it brings the change back.
            Ok("UndoRun", Undo(undo));
            Assert.AreEqual("My Game", PlayerSettings.productName);
            StringAssert.Contains("productName: My Game", Text(Player));
        }

        [Test]
        public void ADryRunLeavesTheFileAlone()
        {
            string name = PlayerSettings.productName;
            RunResult r = Ok("EditProjectSettings", Example());
            AssertAsBefore();
            Assert.AreEqual(name, PlayerSettings.productName);
            Assert.IsNull(OpenWork.UnsavedIn(Player));
            Assert.IsTrue(Planned(r, "Property", "productName"), Lines(r));
            Assert.IsTrue(Planned(r, "Property", "applicationIdentifier"), Lines(r));
            Assert.IsTrue(Planned(r, "Target", Physics3D), Lines(r));
        }

        [Test]
        public void AValueAlreadyThereIsNotSaved()
        {
            Vector3 g = Physics.gravity;
            RunResult r = Ok("EditProjectSettings", Gravity(new JArray(g.x, g.y, g.z).ToString(Newtonsoft.Json.Formatting.None)) + " -apply");
            StringAssert.Contains("already there", Lines(r));
            Assert.IsFalse(r.Outputs.Any(o => o.EndsWith("journal.json")), Lines(r));
            AssertAsBefore();
        }

        [Test]
        public void AReferenceToAnAssetIsSaved()
        {
            Ok("EditProjectSettings", Spec(@"{'Targets': [{'AssetPath': '" + Player + @"', 'ArrayOps': [{'Property': 'preloadedAssets', 'Append': '" + Red + @"'}]}]}") + " -apply");
            StringAssert.Contains(AssetDatabase.AssetPathToGUID(Red), Text(Player));
            CollectionAssert.Contains(PlayerSettings.GetPreloadedAssets(), AssetDatabase.LoadAssetAtPath<Material>(Red));
        }

        [Test]
        public void OtherPathsAndFilesAreTurnedDown()
        {
            foreach (string path in new[] { Red, "Packages/manifest.json", "Library/x.asset", "ProjectSettings/../Assets/x.asset" })
            {
                RunResult r = Run("EditProjectSettings", Spec(@"{'Targets': [{'AssetPath': '" + path + @"', 'Properties': {'a': 1}}]}") + " -apply");
                Assert.AreEqual(2, r.ExitCode, path + "\n" + Lines(r));
            }
            foreach (string path in new[] { "ProjectSettings/PackageManagerSettings.asset", "ProjectSettings/SceneTemplateSettings.json", "ProjectSettings/Nothing.asset", "ProjectSettings/Sub/File.asset" })
            {
                RunResult r = Run("EditProjectSettings", Spec(@"{'Targets': [{'AssetPath': '" + path + @"', 'Properties': {'a': 1}}]}") + " -apply");
                Assert.AreEqual(1, r.ExitCode, path + "\n" + Lines(r));
                StringAssert.Contains(path + " is not a settings file Unity loads as an asset", Lines(r));
            }
            RunResult twice = Run("EditProjectSettings", Spec(@"{'Targets': [{'AssetPath': '" + Player + @"', 'Properties': {'productName': 'A'}},
                {'AssetPath': '" + Player + @"', 'Properties': {'nothing': 'B'}}]}") + " -apply");
            Assert.AreEqual(2, twice.ExitCode, "one file in two targets could end half written\n" + Lines(twice));
            RunResult asset = Run("EditAsset", Gravity("[0, -20, 0]"));
            Assert.AreEqual(2, asset.ExitCode, Lines(asset));
            StringAssert.Contains("EditProjectSettings", Lines(asset));
            AssertAsBefore();
        }

        [Test]
        public void UnsavedChangesAreRefused()
        {
            PlayerSettings.productName = "Typed By Hand";
            RunResult r = Run("EditProjectSettings", Example() + " -apply");
            Assert.AreEqual(1, r.ExitCode, Lines(r));
            CollectionAssert.AreEqual(new[] { Player }, r.FailedTargets, Lines(r));
            StringAssert.Contains("unsaved changes", Lines(r));
            Assert.AreEqual("Typed By Hand", PlayerSettings.productName);
            AssertAsBefore(Physics3D);
        }

        [Test]
        public void ABadValueLeavesFileAndMemory()
        {
            string name = PlayerSettings.productName;
            RunResult r = Run("EditProjectSettings", Spec(@"{'Targets': [{'AssetPath': '" + Player + @"', 'Properties': {'productName': 'My Game', 'noSuchSetting': 1}}]}") + " -apply");
            Assert.AreEqual(1, r.ExitCode, Lines(r));
            Assert.AreEqual(name, PlayerSettings.productName);
            Assert.IsNull(OpenWork.UnsavedIn(Player));
            AssertAsBefore();
        }

        [Test]
        public void AFileThatCannotBeWrittenLeavesMemory()
        {
            Vector3 gravity = Physics.gravity;
            RunResult r;
            using (new FileStream(Absolute(Physics3D), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                r = Run("EditProjectSettings", Gravity("[0, -20, 0]") + " -apply");
            }
            Assert.AreEqual(1, r.ExitCode, Lines(r));
            CollectionAssert.Contains(r.FailedTargets, Physics3D);
            Assert.AreEqual(gravity, Physics.gravity, "the change stayed in memory");
            Assert.IsFalse(r.Outputs.Any(o => o.EndsWith("journal.json")), Lines(r));

            File.SetAttributes(Absolute(Physics3D), FileAttributes.ReadOnly);
            try
            {
                r = Run("EditProjectSettings", Gravity("[0, -20, 0]") + " -apply");
            }
            finally
            {
                File.SetAttributes(Absolute(Physics3D), FileAttributes.Normal);
            }
            Assert.AreEqual(1, r.ExitCode, Lines(r));
            Assert.AreEqual(gravity, Physics.gravity, "the change stayed in memory");
            AssertAsBefore();
        }

        [Test]
        public void AtomicPutsAnEarlierFileBack()
        {
            Vector3 gravity = Physics.gravity;
            string spec = Spec(@"{'Targets': [{'AssetPath': '" + Physics3D + @"', 'Properties': {'m_Gravity': [0, -20, 0]}},
                {'AssetPath': '" + Player + @"', 'Properties': {'noSuchSetting': 1}}]}");
            RunResult r = Run("EditProjectSettings", spec + " -apply -atomic");
            Assert.AreEqual(1, r.ExitCode, Lines(r));
            Assert.AreEqual(gravity, Physics.gravity);
            AssertAsBefore();
        }

        static IEnumerable<JObject> Throws()
        {
            // Read once the live object has its new values.
            Assert.AreEqual(new Vector3(0, -20, 0), new SerializedObject(Live(Physics3D)).FindProperty("m_Gravity").vector3Value, "the failure came too early to prove anything");
            throw new System.InvalidOperationException("stopped in the middle");
#pragma warning disable 162
            yield break;
#pragma warning restore 162
        }

        [Test]
        public void AFailureAfterTheFileIsWrittenPutsBothBack()
        {
            Vector3 gravity = Physics.gravity;
            Object copy = SettingsFile.Load(Physics3D);
            try
            {
                var so = new SerializedObject(copy);
                so.FindProperty("m_Gravity").vector3Value = new Vector3(0, -20, 0);
                so.ApplyModifiedPropertiesWithoutUndo();
                var e = Assert.Throws<System.InvalidOperationException>(() => SettingsFile.Apply(copy, Live(Physics3D), Physics3D, Throws()));
                StringAssert.Contains("stopped in the middle", e.Message);
            }
            finally
            {
                SettingsFile.Drop(copy);
            }
            Assert.AreEqual(gravity, Physics.gravity, "the change stayed in memory");
            Assert.IsNull(OpenWork.UnsavedIn(Physics3D));
            AssertAsBefore();
        }

        [Test]
        public void AnUndoThatCannotWriteChangesNothingAndCanBeRetried()
        {
            Vector3 gravity = Physics.gravity;
            string undo = Undo(Ok("EditProjectSettings", Gravity("[0, -20, 0]") + " -apply"));
            using (new FileStream(Absolute(Physics3D), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                RunResult r = Run("UndoRun", undo);
                Assert.AreEqual(1, r.ExitCode, Lines(r));
            }
            Assert.AreEqual(new Vector3(0, -20, 0), Physics.gravity);
            StringAssert.Contains("{x: 0, y: -20, z: 0}", Text(Physics3D));
            Ok("UndoRun", undo);
            Assert.AreEqual(gravity, Physics.gravity);
            AssertAsBefore();
        }

        [Test]
        public void AnEditedJournalReachesNoOtherSettingsFile()
        {
            RunResult run = Ok("EditProjectSettings", Gravity("[0, -20, 0]") + " -apply");
            string undo = Undo(run);
            string file = run.Outputs.First(o => o.EndsWith("journal.json"));
            string journal = File.ReadAllText(file);
            StringAssert.Contains(Physics3D, journal);
            foreach (string edited in new[]
            {
                journal.Replace(Physics3D, "ProjectSettings/ProjectVersion.txt"),
                journal.Replace(Physics3D, "ProjectSettings/PackageManagerSettings.asset"),
                journal.Replace(Physics3D, "ProjectSettings/Sub/DynamicsManager.asset"),
                journal.Replace("\"Existed\": true", "\"Existed\": false"),
            })
            {
                Assert.AreNotEqual(journal, edited);
                File.WriteAllText(file, edited);
                RunResult r = Run("UndoRun", undo);
                Assert.AreEqual(1, r.ExitCode, edited + Lines(r));
                AssertAsBefore(Physics3D);
                Assert.IsTrue(File.Exists(Absolute(Physics3D)), "the undo deleted a settings file");
            }
        }

        [Test]
        public void ADryRunCannotKeepASettingsFile()
        {
            var log = new RunLog("ProjectSettingsTests", false);
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            RunJournal.BeginDryRun(log);
            try
            {
                Assert.Throws<System.InvalidOperationException>(() => RunJournal.KeepSettings(Physics3D));
            }
            finally
            {
                RunJournal.EndDryRun();
            }
            StringAssert.Contains("the dry run tried to write " + Physics3D, log.FirstError);
        }

        [Test]
        public void UnsavedBuildSettingsAreNotTheRunsToWrite()
        {
            string byHand = Folder + "/ByHand.unity";
            EditorBuildSettings.scenes = EditorBuildSettings.scenes.Concat(new[] { new EditorBuildSettingsScene(byHand, true) }).ToArray();
            // Not a run that saves a scene: Unity writes the list itself then.
            RunResult r = Ok("MoveAsset", "-from=" + Red + " -to=" + Folder + "/Moved.mat -apply");
            StringAssert.Contains("unsaved changes before the run", Lines(r));
            Assert.IsTrue(EditorUtility.IsDirty(Live(Build)));
            AssertAsBefore();
        }

        [Test]
        public void AChangeMadeAfterTheRunSurvivesARefresh()
        {
            Ok("EditProjectSettings", Example() + " -apply");
            PlayerSettings.companyName = "Typed By Hand";
            AssetDatabase.Refresh();
            Assert.AreEqual("Typed By Hand", PlayerSettings.companyName, "Unity loaded the file the run wrote over it");
            Assert.AreEqual("My Game", PlayerSettings.productName);
        }
    }
}
