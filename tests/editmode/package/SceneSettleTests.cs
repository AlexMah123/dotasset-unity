using System.Collections;
using System.Reflection;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace DotAsset.Tests
{
    // The settle after a run that saved a scene open in the editor, outside the editor queue as the CLI adapter runs it.
    public sealed class SceneSettleTests
    {
        const string Folder = "Assets/DotAssetSettleTest";
        const string Path = Folder + "/Open.unity";
        Scene scene;

        [SetUp]
        public void SetUp()
        {
            AssetDatabase.CreateFolder("Assets", "DotAssetSettleTest");
            Assert.IsTrue(EditorSceneManager.SaveScene(SceneManager.GetActiveScene(), Path, true));
            scene = EditorSceneManager.OpenScene(Path, OpenSceneMode.Additive);
            SceneSession.SavedOpenScenes.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            SceneSession.SavedOpenScenes.Clear();
            if (scene.IsValid())
            {
                EditorSceneManager.CloseScene(scene, true);
            }
            AssetDatabase.DeleteAsset(Folder);
        }

        // Unity's own follow-up after the save: a change with no undo that marks the scene dirty.
        void DirtyWithoutUndo()
        {
            SceneManager.MoveGameObjectToScene(new GameObject("Late"), scene);
            EditorSceneManager.MarkSceneDirty(scene);
        }

        static IEnumerator WaitWhileBusy()
        {
            double deadline = EditorApplication.timeSinceStartup + 10;
            while (SceneSettle.Busy && EditorApplication.timeSinceStartup < deadline)
            {
                yield return null;
            }
            Assert.IsFalse(SceneSettle.Busy, "the settle did not end within 10 seconds");
        }

        [Test]
        public void NoSavedSceneMeansNoSettle()
        {
            Assert.IsFalse(SceneSettle.Begin(new RunResult(), r => Assert.Fail("done called without a settle")));
            Assert.IsFalse(SceneSettle.Busy);
        }

        [UnityTest]
        public IEnumerator SavesAgainAfterUnityUpdatesTheScene()
        {
            SceneSession.SavedOpenScenes.Add(Path);
            RunResult done = null;
            Assert.IsTrue(SceneSettle.Begin(new RunResult(), r => done = r));
            Assert.AreEqual(0, SceneSession.SavedOpenScenes.Count, "Begin takes the saved scenes");
            DirtyWithoutUndo();
            yield return WaitWhileBusy();
            Assert.IsNotNull(done, "done was not called");
            Assert.IsFalse(scene.isDirty);
            CollectionAssert.Contains(done.Lines, "I saved " + Path + " again after Unity updated it");
            Assert.AreEqual(0, done.Warnings);
        }

        [UnityTest]
        public IEnumerator LeavesAPersonsEditUnsaved()
        {
            SceneSession.SavedOpenScenes.Add(Path);
            RunResult done = null;
            Assert.IsTrue(SceneSettle.Begin(new RunResult(), r => done = r));
            Undo.IncrementCurrentGroup();
            var go = new GameObject("Edit");
            SceneManager.MoveGameObjectToScene(go, scene);
            Undo.RegisterCreatedObjectUndo(go, "Edit");
            EditorSceneManager.MarkSceneDirty(scene);
            yield return WaitWhileBusy();
            Assert.IsNotNull(done, "done was not called");
            Assert.IsTrue(scene.isDirty, "the person's edit was saved");
            CollectionAssert.Contains(done.Lines, "W " + Path + " was edited in the editor right after the run saved it. Those changes are left unsaved");
            Assert.AreEqual(1, done.Warnings);
        }

        // A scanner or a sync client likes to open a file that was just written. Unity's save would stop the editor with a
        // dialog then, and headless the change was left unsaved without a word.
        [UnityTest]
        public IEnumerator ASceneAnotherProgramHoldsIsLeftUnsavedAndNamed([Values(false, true)] bool letGo)
        {
            LogAssert.ignoreFailingMessages = true;
            SceneSession.SavedOpenScenes.Add(Path);
            byte[] before = System.IO.File.ReadAllBytes(DotAssetPaths.Absolute(Path));
            RunResult done = null;
            Assert.IsTrue(SceneSettle.Begin(new RunResult(), r => done = r));
            DirtyWithoutUndo();
            using (new System.IO.FileStream(DotAssetPaths.Absolute(Path), System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite))
            {
                double until = EditorApplication.timeSinceStartup + 1;
                while (letGo ? EditorApplication.timeSinceStartup < until : SceneSettle.Busy)
                {
                    yield return null;
                }
                CollectionAssert.AreEqual(before, System.IO.File.ReadAllBytes(DotAssetPaths.Absolute(Path)));
            }
            yield return WaitWhileBusy();
            Assert.IsNotNull(done, "done was not called");
            string lines = string.Join("\n", done.Lines.ToArray());
            Assert.AreEqual(!letGo, scene.isDirty, lines);
            Assert.AreEqual(letGo ? 0 : 1, done.Warnings, lines);
            StringAssert.Contains(letGo ? "I saved " + Path + " again" : "W " + Path + " was updated by Unity right after the run saved it, and another program holds the file", lines);
        }

        // SA-5: a warning that comes after Run has reported is in the summary line and the saved log, not only the count.
        [UnityTest]
        public IEnumerator ALateWarningIsInTheSummaryAndTheLog()
        {
            string log = System.IO.Path.GetTempFileName();
            SceneSession.SavedOpenScenes.Add(Path);
            var before = new RunResult { Summary = "EditScene succeeded, 0 warning(s), 0 error(s), 0.1s", LogFile = log };
            before.Lines.Add("I " + before.Summary);
            RunResult done = null;
            Assert.IsTrue(SceneSettle.Begin(before, r => done = r));
            Undo.IncrementCurrentGroup();
            var go = new GameObject("Edit");
            SceneManager.MoveGameObjectToScene(go, scene);
            Undo.RegisterCreatedObjectUndo(go, "Edit");
            EditorSceneManager.MarkSceneDirty(scene);
            yield return WaitWhileBusy();
            string saved = System.IO.File.ReadAllText(log);
            System.IO.File.Delete(log);
            Assert.AreEqual("EditScene succeeded, 1 warning(s), 0 error(s), 0.1s", done.Summary);
            CollectionAssert.Contains(done.Lines, "I " + done.Summary);
            StringAssert.Contains("W " + Path, saved);
            StringAssert.Contains(done.Summary, saved);
        }

        [Test]
        public void TheSweepPutsItsWarningsIntoTheSummaryAndTheLog()
        {
            string queue = DotAssetPaths.Combine(DotAssetPaths.ProjectRoot, TaskQueueProtocol.QueueRelative);
            string processing = DotAssetPaths.Combine(queue, TaskQueueProtocol.Processing);
            string done = DotAssetPaths.Combine(queue, TaskQueueProtocol.Done);
            System.IO.Directory.CreateDirectory(processing);
            System.IO.Directory.CreateDirectory(done);
            string settledId = System.Guid.NewGuid().ToString("N");
            string cutId = System.Guid.NewGuid().ToString("N");
            string log = System.IO.Path.GetTempFileName();
            string journal = DotAssetPaths.Combine(RunJournal.Root, "test-" + cutId);
            var result = new RunResult { RunName = "EditScene", Summary = "EditScene succeeded, 0 warning(s), 0 error(s), 0.1s", LogFile = log };
            result.Lines.Add("I " + result.Summary);
            string cutLog = null;
            try
            {
                Json.WriteFile(processing + "/" + settledId + ".json", new JObject { ["RunName"] = "EditScene" });
                Json.WriteFile(processing + "/" + settledId + ".settling", result.ToJson());
                Json.WriteFile(processing + "/" + cutId + ".json", new JObject { ["RunName"] = "EditScene", ["ExtraArgs"] = "-apply" });
                System.IO.Directory.CreateDirectory(journal);
                Json.WriteFile(journal + "/journal.json", new JObject { ["Id"] = "test-" + cutId, ["Interrupted"] = true, ["Task"] = cutId });

                typeof(TaskQueue).GetMethod("SweepStaleProcessing", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, null);

                JObject settled = JObject.Parse(System.IO.File.ReadAllText(done + "/" + settledId + ".json"));
                Assert.AreEqual("EditScene succeeded, 1 warning(s), 0 error(s), 0.1s", (string)settled["Summary"]);
                string saved = System.IO.File.ReadAllText(log);
                StringAssert.Contains("W Unity reloaded", saved);
                StringAssert.Contains((string)settled["Summary"], saved);

                JObject cut = JObject.Parse(System.IO.File.ReadAllText(done + "/" + cutId + ".json"));
                cutLog = (string)cut["LogFile"];
                Assert.IsNotNull(cutLog, "no log for the cut run");
                StringAssert.Contains("its journal test-" + cutId, System.IO.File.ReadAllText(cutLog));
            }
            finally
            {
                System.IO.File.Delete(log);
                if (cutLog != null)
                {
                    System.IO.File.Delete(cutLog);
                }
                System.IO.File.Delete(done + "/" + settledId + ".json");
                System.IO.File.Delete(done + "/" + cutId + ".json");
                if (System.IO.Directory.Exists(journal))
                {
                    System.IO.Directory.Delete(journal, true);
                }
            }
        }
    }
}
