using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace DotAsset.Tests
{
    // The refresh before a queued task: files other programs wrote are seen, unsaved work is never read over.
    public sealed class HostRefreshTests : RunFixture
    {
        // What imports the file, on the wrapper's route and on the Unity CLI's.
        const string ImportHint = "Rerun dotasset.py with --refresh always, or run unity recompile before unity command dotasset run";
        Scene open;

        [TearDown]
        public void CloseWhatIsOpen()
        {
            StageUtility.GoToMainStage();
            if (open.IsValid())
            {
                EditorSceneManager.CloseScene(open, true);
            }
            open = default(Scene);
        }

        static string Queue(string folder)
        {
            string dir = DotAssetPaths.Combine(DotAssetPaths.ProjectRoot, TaskQueueProtocol.QueueRelative + "/" + folder);
            Directory.CreateDirectory(dir);
            return dir;
        }

        // Takes a task the way the queue does, tick by tick, and returns its result. Null when it still waits.
        static JObject Next(string run, string args, string asset, string refresh = null, int ticks = 2)
        {
            LogAssert.ignoreFailingMessages = true;
            string id = Guid.NewGuid().ToString("N");
            string pending = Queue(TaskQueueProtocol.Pending) + "/" + id + ".json";
            string done = Queue(TaskQueueProtocol.Done) + "/" + id + ".json";
            Queue(TaskQueueProtocol.Processing);
            var task = new JObject { ["Id"] = id, ["RunName"] = run, ["ExtraArgs"] = args, ["Assets"] = asset == null ? new JArray() : new JArray(asset) };
            if (refresh != null)
            {
                task["Refresh"] = refresh;
            }
            File.WriteAllText(pending, task.ToString());
            try
            {
                for (int i = 0; i < ticks && File.Exists(pending); i++)
                {
                    TaskQueue.Take(pending, true);
                }
                return File.Exists(done) ? JObject.Parse(File.ReadAllText(done)) : null;
            }
            finally
            {
                File.Delete(pending);
                File.Delete(done);
            }
        }

        static string Lines(JObject result)
        {
            Assert.IsNotNull(result, "the task was not taken");
            return string.Join("\n", result["Lines"].Select(l => (string)l).ToArray());
        }

        static Rigidbody Body(string prefab)
        {
            return AssetDatabase.LoadAssetAtPath<GameObject>(prefab).GetComponent<Rigidbody>();
        }

        // An unsaved mass of 77, as after an edit in the Inspector.
        static void Edit(string prefab)
        {
            Body(prefab).mass = 77;
            EditorUtility.SetDirty(Body(prefab));
        }

        // Another program writes the file, Unity is not told.
        static void OnDisk(string asset, string from, string to)
        {
            string text = Text(asset);
            StringAssert.Contains(from, text);
            File.WriteAllText(Absolute(asset), text.Replace(from, to));
        }

        static void Refused(JObject result, params string[] says)
        {
            string lines = Lines(result);
            Assert.AreEqual(2, (int)result["ExitCode"], lines);
            foreach (string part in says)
            {
                StringAssert.Contains(part, lines);
            }
        }

        string EditRed()
        {
            return Spec(@"{'Targets': [{'AssetPath': '" + Red + @"', 'RenderQueue': 2450}]}") + " -apply";
        }

        [TestCase("auto", true, false, "Nothing", true, "Refresh")]
        [TestCase("auto", false, true, "Nothing", true, "Refresh")]
        [TestCase("auto", false, false, "Nothing", true, "Skip")]
        [TestCase("auto", false, false, "Changed", true, "Skip")]
        [TestCase("always", false, false, "Nothing", false, "Refresh")]
        [TestCase("never", true, true, "Nothing", true, "Skip")]
        [TestCase("never", false, true, "Changed", true, "Skip")]
        [TestCase("auto", false, true, "Changed", true, "Refuse")]
        [TestCase("auto", false, true, "Changed", false, "Warn")]
        [TestCase("always", false, false, "Changed", true, "Refuse")]
        [TestCase("always", true, true, "Changed", false, "Warn")]
        [TestCase("auto", true, true, "Changed", true, "Refuse")]
        [TestCase("auto", false, true, "Unproven", true, "Warn")]
        [TestCase("always", true, true, "Unproven", false, "Warn")]
        [TestCase("later", true, false, "Nothing", true, "Refresh")]
        public void Decide(string mode, bool headless, bool autoRefresh, string held, bool writes, string expected)
        {
            var state = (HostRefresh.Held)Enum.Parse(typeof(HostRefresh.Held), held);
            Assert.AreEqual(expected, HostRefresh.Decide(mode, headless, autoRefresh, state, writes).ToString());
        }

        [Test]
        public void AFileWrittenToDiskIsSeenByTheNextRun()
        {
            string copy = Folder + "/Written.mat";
            File.WriteAllText(Absolute(copy), Text(Red));
            Assert.IsNull(Next("MaterialExport", "", copy, null, 1), "the first tick only refreshes");
            JObject result = Next("MaterialExport", "", copy);
            Assert.AreEqual(0, (int)result["ExitCode"], Lines(result));
        }

        [Test]
        public void NeverLeavesAWrittenFileOut()
        {
            string copy = Folder + "/Written.mat";
            File.WriteAllText(Absolute(copy), Text(Red));
            JObject result = Next("MaterialExport", "", copy, "never", 1);
            Assert.AreNotEqual(0, (int)result["ExitCode"], Lines(result));
        }

        [Test]
        public void AnUnsavedAssetIsNotOverwritten()
        {
            Edit(Crate);
            OnDisk(Crate, "m_Mass: 5", "m_Mass: 6");
            Refused(Next("EditMaterial", EditRed(), null), Crate, "unsaved changes", "changed on disk");
            Assert.AreEqual(77, Body(Crate).mass, "the unsaved mass is gone");
            Assert.IsTrue(EditorUtility.IsDirty(Body(Crate)));

            JObject export = Next("MaterialExport", "", Red);
            Assert.AreEqual(0, (int)export["ExitCode"], Lines(export));
            StringAssert.Contains("were not imported before this run: " + Crate, Lines(export));
            Assert.AreEqual(1, (int)export["Warnings"]);
            Assert.AreEqual(77, Body(Crate).mass, "an export lost the unsaved mass");
            Refused(Next("EditMaterial", EditRed(), null, "always"), Crate);
            Assert.AreEqual(77, Body(Crate).mass, "--refresh always lost the unsaved mass");
        }

        // A warning known before the run is one of the run's own: in its count, summary, lines and log file.
        [Test]
        public void AWarningFromBeforeTheRunIsInAllOfItsResult()
        {
            Edit(Crate);
            JObject result = Next("MaterialExport", "", Red);
            const string said = "W files written to disk were not imported before this run: ";
            StringAssert.Contains(said, Lines(result));
            Assert.AreEqual(1, (int)result["Warnings"]);
            StringAssert.Contains(" 1 warning(s)", (string)result["Summary"]);
            StringAssert.Contains(said, File.ReadAllText((string)result["LogFile"]));
        }

        [Test]
        public void FileOnDiskIsNamed()
        {
            string png = Folder + "/Written.png";
            var texture = new Texture2D(4, 4);
            File.WriteAllBytes(Absolute(png), texture.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(texture);
            StringAssert.Contains("E no asset at " + png + ", the file is on disk but Unity has not imported it. " + ImportHint,
                Lines(Next("ImporterExport", "", png, "never")));
            // A wrong path, and a file Unity never imports, get no advice that cannot help.
            File.WriteAllText(Absolute(Folder + "/Backup.mat~"), "x");
            foreach (string path in new[] { Folder + "/Nowhere.png", Folder + "/Backup.mat~" })
            {
                string lines = Lines(Next("ImporterExport", "", path, "never"));
                StringAssert.Contains("E no asset at " + path, lines);
                StringAssert.DoesNotContain("on disk", lines);
            }
        }

        [TestCase(false, new[] { "A.cs(1,1): error CS1002: ; expected" }, null)]
        [TestCase(true, new string[0], "the errors are in Unity's Console")]
        [TestCase(true, new[] { "A.cs(1,1): error CS1002: ; expected" }, "A.cs(1,1): error CS1002: ; expected")]
        [TestCase(true, new[] { "A.cs(1,1): error CS1002: ; expected", "B", "C" }, "A.cs(1,1): error CS1002: ; expected (and 2 more)")]
        public void CompileErrorsAreNamed(bool failed, string[] errors, string named)
        {
            Assert.AreEqual(named == null ? null : "the scripts do not compile, this run used the last good build: " + named,
                CompileErrors.WarningFor(failed, errors));
        }

        [Test]
        public void AScriptOnDiskIsNamedWhenItsTypeIsNotFound()
        {
            string script = Folder + "/NotImportedYet.cs";
            File.WriteAllText(Absolute(script), "public class NotImportedYet { }\n");
            try
            {
                string error;
                Assert.IsNull(TypeResolver.Find("Game.NotImportedYet", null, out error));
                Assert.AreEqual("type 'Game.NotImportedYet' not found, " + script
                    + " is on disk but Unity has not imported it. " + ImportHint, error);
                Assert.IsNull(TypeResolver.Find(script, null, out error));
                StringAssert.Contains(ImportHint, error);
                Assert.IsNull(TypeResolver.Find("NoSuchType", null, out error));
                Assert.AreEqual("type 'NoSuchType' not found", error);
            }
            finally
            {
                // Gone before anything imports and compiles it.
                File.Delete(Absolute(script));
            }
        }

        [Test]
        public void AnUnsavedAssetWrittenWithAnOldDateIsNotOverwritten()
        {
            Edit(Crate);
            OnDisk(Crate, "m_Mass: 5", "m_Mass: 6");
            File.SetLastWriteTimeUtc(Absolute(Crate), DateTime.UtcNow.AddDays(-3));
            Refused(Next("EditMaterial", EditRed(), null), Crate);
            Assert.AreEqual(77, Body(Crate).mass, "the unsaved mass is gone");
        }

        [Test]
        public void AnUnsavedAssetIsKeptWhenItsMetaChanges()
        {
            Edit(Crate);
            OnDisk(Crate + ".meta", "userData:", "userData: x");
            Refused(Next("EditMaterial", EditRed(), null), Crate);
            Assert.AreEqual(77, Body(Crate).mass, "the unsaved mass is gone");
        }

        [Test]
        public void AnUnsavedVariantIsKeptWhenItsBaseChanges()
        {
            Edit(Heavy);
            OnDisk(Crate, "m_Mass: 5", "m_Mass: 6");
            JObject result = Next("MaterialExport", "", Red);
            Assert.AreEqual(77, Body(Heavy).mass, "the unsaved mass is gone");
            // Its own file is as Unity knows it, so runs go on, without the refresh.
            Assert.AreEqual(0, (int)result["ExitCode"], Lines(result));
            StringAssert.Contains(Heavy + " has unsaved changes in the editor, which an import could read over", Lines(result));
        }

        // The same content with a new date, as after switching branches and back, made Unity 6000.0 read it again.
        [Test]
        public void AnUnsavedAssetIsKeptWhenItsFileIsOnlyTouched()
        {
            var red = AssetDatabase.LoadAssetAtPath<Material>(Red);
            red.renderQueue = 2100;
            EditorUtility.SetDirty(red);
            File.SetLastWriteTimeUtc(Absolute(Red), DateTime.UtcNow.AddSeconds(5));
            JObject result = Next("PrefabExport", "", Crate);
            Assert.AreEqual(2100, red.renderQueue, "the unsaved render queue is gone");
            Assert.IsTrue(EditorUtility.IsDirty(red));
            Assert.AreEqual(0, (int)result["ExitCode"], Lines(result));
            StringAssert.Contains(Red + " has unsaved changes in the editor, which an import could read over", Lines(result));
        }

        // As URP's shader graphs are after their import: a dirty mark on what an importer built is nobody's work.
        [Test]
        public void ADirtyMarkOnAnImportResultIsNotUnsavedWork()
        {
            string uxml = Folder + "/Built.uxml";
            File.WriteAllText(Absolute(uxml), "<ui:UXML xmlns:ui=\"UnityEngine.UIElements\"><ui:Label text=\"a\" /></ui:UXML>");
            AssetDatabase.ImportAsset(uxml);
            EditorUtility.SetDirty(AssetDatabase.LoadMainAssetAtPath(uxml));
            string reason;
            Assert.AreEqual(HostRefresh.Held.Nothing, HostRefresh.Look(false, out reason), reason);
            EditorUtility.SetDirty(AssetImporter.GetAtPath(uxml));
            Assert.AreEqual(HostRefresh.Held.Unproven, HostRefresh.Look(false, out reason), "unsaved import settings are");
        }

        // TextMeshPro marks the texture of an imported font dirty when it draws text. What a texture, font or model
        // importer built is never saved back to its file either, their import settings are.
        [TestCase("Built.png")]
        [TestCase("Built.ttf")]
        [TestCase("Built.obj")]
        public void ADirtyMarkOnAnImportedFileIsNotUnsavedWork(string name)
        {
            string path = Imported(name);
            string reason;
            Assert.AreEqual(HostRefresh.Held.Nothing, HostRefresh.Look(false, out reason), reason);
            EditorUtility.SetDirty(AssetImporter.GetAtPath(path));
            Assert.AreEqual(HostRefresh.Held.Unproven, HostRefresh.Look(false, out reason), "unsaved import settings are");
            StringAssert.StartsWith(path + " has unsaved changes", reason);
        }

        // The runs that move, delete or write a file ask OpenWork. It refused such a file until the editor was restarted.
        [TestCase("Built.png")]
        [TestCase("Built.ttf")]
        [TestCase("Built.obj")]
        public void ADirtyMarkOnAnImportedFileStopsNoRun(string name)
        {
            string path = Imported(name);
            Assert.IsTrue(AssetDatabase.LoadAllAssetsAtPath(path).Any(o => EditorUtility.IsDirty(o)), "nothing is marked dirty");
            Assert.IsNull(OpenWork.UnsavedIn(path));
            Assert.IsNull(OpenWork.UnsavedIn(Folder), "the folder it is in");
            string moved = Folder + "/Moved" + Path.GetExtension(name);
            Ok("MoveAsset", "-from=" + path + " -to=" + moved + " -apply");
            Ok("DeleteAsset", "-apply -permanent", moved);
            Assert.IsFalse(File.Exists(Absolute(moved)));
        }

        [Test]
        public void AFileWrittenAfterTextWasDrawnIsSeenByTheNextRun()
        {
            Imported("Built.ttf");
            string copy = Folder + "/Written.mat";
            File.WriteAllText(Absolute(copy), Text(Red));
            JObject result = Next("MaterialExport", "", copy);
            Assert.AreEqual(0, (int)result["ExitCode"], Lines(result));
            Assert.AreEqual(0, (int)result["Warnings"], Lines(result));
        }

        [Test]
        public void ADirtyNativeAssetIsUnsavedWork()
        {
            string reason;
            foreach (string path in new[] { Red, Crate, Door })
            {
                UnityEngine.Object asset = AssetDatabase.LoadMainAssetAtPath(path);
                EditorUtility.SetDirty(asset);
                Assert.AreEqual(HostRefresh.Held.Unproven, HostRefresh.Look(false, out reason), path);
                StringAssert.StartsWith(path + " has unsaved changes", reason);
                EditorUtility.ClearDirty(asset);
            }
        }

        // A file of the kind its extension says, imported, with every object the importer made marked dirty.
        static string Imported(string name)
        {
            string path = Folder + "/" + name;
            switch (Path.GetExtension(name))
            {
                case ".png":
                    WritePng(path);
                    break;
                case ".ttf":
                    File.Copy(Font.GetPathsToOSFonts().First(f => f.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase)), Absolute(path));
                    break;
                default:
                    File.WriteAllText(Absolute(path), "v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
                    break;
            }
            AssetDatabase.ImportAsset(path);
            UnityEngine.Object[] built = AssetDatabase.LoadAllAssetsAtPath(path);
            Assert.IsNotEmpty(built);
            foreach (UnityEngine.Object o in built)
            {
                EditorUtility.SetDirty(o);
            }
            return path;
        }

        [Test]
        public void ASavedAssetIsNoLongerInTheWay()
        {
            Edit(Crate);
            OnDisk(Crate, "m_Mass: 5", "m_Mass: 6");
            AssetDatabase.SaveAssetIfDirty(AssetDatabase.LoadMainAssetAtPath(Crate));
            string reason;
            Assert.AreEqual(HostRefresh.Held.Nothing, HostRefresh.Look(false, out reason), reason);
        }

        [Test]
        public void AnUnsavedPrefabStageStopsTheRefresh()
        {
            PrefabStage stage = PrefabStageUtility.OpenPrefab(Crate);
            stage.prefabContentsRoot.GetComponent<Rigidbody>().mass = 77;
            EditorSceneManager.MarkSceneDirty(stage.scene);
            OnDisk(Crate, "m_Mass: 5", "m_Mass: 6");
            Refused(Next("EditMaterial", EditRed(), null), Crate + " is open in Prefab Mode");
            stage = PrefabStageUtility.GetCurrentPrefabStage();
            Assert.IsNotNull(stage, "Prefab Mode was left");
            Assert.AreEqual(77, stage.prefabContentsRoot.GetComponent<Rigidbody>().mass, "the unsaved mass is gone");
        }

        [Test]
        public void AnOpenSceneChangedOnDiskStopsTheRefresh()
        {
            open = EditorSceneManager.OpenScene(Scene, OpenSceneMode.Additive);
            string reason;
            Assert.AreEqual(HostRefresh.Held.Nothing, HostRefresh.Look(false, out reason), reason);
            string text = Text(Scene);
            File.WriteAllText(Absolute(Scene), text + "\n");
            Assert.AreEqual(HostRefresh.Held.Changed, HostRefresh.Look(false, out reason));
            StringAssert.StartsWith(Scene + " is open and was changed on disk. Load the disk version with --open-scene " + Scene, reason);
            // The host has nobody to ask and nothing to lose there, until the scene holds changes.
            Assert.AreEqual(HostRefresh.Held.Nothing, HostRefresh.Look(true, out reason), reason);
            EditorSceneManager.MarkSceneDirty(open);
            Assert.AreEqual(HostRefresh.Held.Changed, HostRefresh.Look(true, out reason));
            File.WriteAllText(Absolute(Scene), text);
            Assert.AreEqual(HostRefresh.Held.Nothing, HostRefresh.Look(false, out reason), "the content is back: " + reason);
        }

        // DeleteAsset on the scene open in the editor: it stays open, and Unity knows that its file is gone.
        [Test]
        public void AnOpenSceneThatWasDeletedDoesNotStopTheRefresh()
        {
            open = EditorSceneManager.OpenScene(Scene, OpenSceneMode.Additive);
            Assert.IsTrue(AssetDatabase.DeleteAsset(Scene));
            string reason;
            Assert.AreEqual(HostRefresh.Held.Nothing, HostRefresh.Look(false, out reason), reason);
            EditorSceneManager.MarkSceneDirty(open);
            Assert.AreEqual(HostRefresh.Held.Nothing, HostRefresh.Look(false, out reason), reason);
        }

        [Test]
        public void AnOpenSceneDeletedByAnotherProgramStopsTheRefresh()
        {
            open = EditorSceneManager.OpenScene(Scene, OpenSceneMode.Additive);
            File.Delete(Absolute(Scene));
            string reason;
            Assert.AreEqual(HostRefresh.Held.Changed, HostRefresh.Look(false, out reason));
            StringAssert.StartsWith(Scene + " is open and was deleted on disk", reason);
        }

        // The test projects use this package from a folder, a user's comes from Library/PackageCache like this one.
        [Test]
        public void AFileOfAnInstalledPackageIsCompared()
        {
            const string json = "Packages/com.unity.nuget.newtonsoft-json/package.json";
            StringAssert.Contains("PackageCache", Path.GetFullPath(json));
            Assert.AreEqual(HostRefresh.Held.Nothing, HostRefresh.Compare(json));
        }

        [Test]
        public void AnUnsavedProjectSettingIsSeen()
        {
            const string tags = "ProjectSettings/TagManager.asset";
            byte[] before = File.ReadAllBytes(Absolute(tags));
            UnityEngine.Object manager = AssetDatabase.LoadAllAssetsAtPath(tags)[0];
            try
            {
                // Unity 6000.7 marks the quality settings of a URP project as it starts and changes nothing in them.
                EditorUtility.SetDirty(manager);
                CollectionAssert.DoesNotContain(HostRefresh.DirtyFiles(), tags);

                var so = new SerializedObject(manager);
                so.FindProperty("layers").GetArrayElementAtIndex(30).stringValue = "HostRefreshTest";
                so.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(manager);
                CollectionAssert.Contains(HostRefresh.DirtyFiles(), tags);
                File.AppendAllText(Absolute(tags), "\n");
                string reason;
                Assert.AreEqual(HostRefresh.Held.Changed, HostRefresh.Look(true, out reason));
                StringAssert.StartsWith(tags + " has unsaved changes", reason);
                // Reimport is for assets, a settings file has none.
                StringAssert.DoesNotContain("Reimport", reason);
            }
            finally
            {
                File.WriteAllBytes(Absolute(tags), before);
                SettingsFile.Reload(tags);
                EditorUtility.ClearDirty(manager);
            }
        }
    }
}
