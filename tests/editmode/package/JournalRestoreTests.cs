using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DotAsset.Tests
{
    // What keeps a rollback or undo from restoring: work open in the editor, and a path it cannot write.
    public sealed class JournalRestoreTests
    {
        const string Folder = "Assets/DotAssetRestoreTest";

        [SetUp]
        public void SetUp()
        {
            AssetDatabase.CreateFolder("Assets", "DotAssetRestoreTest");
        }

        [TearDown]
        public void TearDown()
        {
            StageUtility.GoToMainStage();
            for (int i = SceneManager.sceneCount - 1; i >= 0; i--)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                if (scene.path.StartsWith(Folder + "/"))
                {
                    EditorSceneManager.CloseScene(scene, true);
                }
            }
            AssetDatabase.DeleteAsset(Folder);
        }

        [Test]
        public void OpenSceneBlocksItsFolder()
        {
            string path = Folder + "/Open.unity";
            Assert.IsTrue(EditorSceneManager.SaveScene(SceneManager.GetActiveScene(), path, true));
            EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            StringAssert.StartsWith("open in the editor", RunJournal.Blocked(path));
            StringAssert.StartsWith("holds " + path + ", open in the editor", RunJournal.Blocked(Folder));
            Assert.IsNull(RunJournal.Blocked(Folder + "Other"));
        }

        [Test]
        public void PrefabModeBlocksItsFolder()
        {
            string path = Folder + "/Open.prefab";
            var go = new GameObject("Open");
            PrefabUtility.SaveAsPrefabAsset(go, path);
            Object.DestroyImmediate(go);
            if (PrefabStageUtility.OpenPrefab(path) == null)
            {
                Assert.Ignore("Prefab Mode does not open in batch EditMode, the smoke test covers it with the editor open");
            }
            StringAssert.StartsWith("holds " + path + ", open in Prefab Mode", RunJournal.Blocked(Folder));
        }

        [Test]
        public void RestoreStopsAtAFileItCannotDelete()
        {
            string journal = Path.Combine(Path.GetTempPath(), "DotAssetRestore" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(journal);
            File.WriteAllText(Path.Combine(journal, "1"), "before");
            string kept = Folder + "/Kept.txt";
            string created = Folder + "/Created.txt";
            File.WriteAllText(DotAssetPaths.Absolute(kept), "after");
            File.WriteAllText(DotAssetPaths.Absolute(created), "new");
            var entries = new List<RunJournal.Entry>
            {
                new RunJournal.Entry { Path = kept, Existed = true, Backup = "1" },
                new RunJournal.Entry { Path = created, Existed = false },
            };
            // The refresh at the end of Restore imports the held file, Unity logs its own errors about it.
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            List<string> problems;
            using (new FileStream(DotAssetPaths.Absolute(created), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                problems = RunJournal.Restore(journal, entries, new RunLog("JournalRestoreTests", false));
            }
            Directory.Delete(journal, true);
            Assert.AreEqual(1, problems.Count, string.Join("\n", problems.ToArray()));
            StringAssert.StartsWith(created + ": ", problems[0]);
            Assert.AreEqual("after", File.ReadAllText(DotAssetPaths.Absolute(kept)), "the entry after the failure is left alone");
        }

        [Test]
        public void ReadOnlyFileTheRunNeverWroteDoesNotBlock()
        {
            // A run kept two files and failed writing the read-only one: the rollback still puts the other one back.
            string journal = Path.Combine(Path.GetTempPath(), "DotAssetRestore" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(journal);
            File.WriteAllText(Path.Combine(journal, "1"), "before");
            File.WriteAllText(Path.Combine(journal, "2"), "same");
            string written = Folder + "/Written.txt";
            string held = Folder + "/Held.txt";
            File.WriteAllText(DotAssetPaths.Absolute(written), "after");
            File.WriteAllText(DotAssetPaths.Absolute(held), "same");
            File.SetAttributes(DotAssetPaths.Absolute(held), FileAttributes.ReadOnly);
            var entries = new List<RunJournal.Entry>
            {
                new RunJournal.Entry { Path = written, Existed = true, Backup = "1" },
                new RunJournal.Entry { Path = held, Existed = true, Backup = "2" },
            };
            List<string> problems;
            string blocked;
            try
            {
                blocked = RunJournal.Blocked(held);
                problems = RunJournal.Restore(journal, entries, new RunLog("JournalRestoreTests", false));
            }
            finally
            {
                File.SetAttributes(DotAssetPaths.Absolute(held), FileAttributes.Normal);
                Directory.Delete(journal, true);
            }
            StringAssert.StartsWith("read-only on disk", blocked, "an undo's own check still names a read-only file");
            Assert.AreEqual(0, problems.Count, string.Join("\n", problems.ToArray()));
            Assert.AreEqual("before", File.ReadAllText(DotAssetPaths.Absolute(written)));
            Assert.AreEqual("same", File.ReadAllText(DotAssetPaths.Absolute(held)));
        }

        // A rollback puts the rest back only when every file was rewritten in place: an open scene the run saved may use
        // what it created.
        [Test]
        public void AnOpenSceneBlocksAllOnlyWhenTheRunCreatedSomething([Values(false, true)] bool created)
        {
            string scene = Folder + "/Open.unity";
            Assert.IsTrue(EditorSceneManager.SaveScene(SceneManager.GetActiveScene(), scene, true));
            EditorSceneManager.OpenScene(scene, OpenSceneMode.Additive);
            string journal = Path.Combine(Path.GetTempPath(), "DotAssetRestore" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(journal);
            File.WriteAllText(Path.Combine(journal, "1"), "before");
            File.WriteAllText(Path.Combine(journal, "2"), "another scene");
            string other = Folder + "/Other.txt";
            File.WriteAllText(DotAssetPaths.Absolute(other), "after");
            var entries = new List<RunJournal.Entry>
            {
                new RunJournal.Entry { Path = other, Existed = !created, Backup = created ? null : "1" },
                new RunJournal.Entry { Path = scene, Existed = true, Backup = "2" },
            };
            List<string> problems = RunJournal.Restore(journal, entries, new RunLog("JournalRestoreTests", false), true);
            Directory.Delete(journal, true);
            Assert.AreEqual(1, problems.Count, string.Join("\n", problems.ToArray()));
            StringAssert.StartsWith(scene + ": open in the editor", problems[0]);
            StringAssert.EndsWith(created ? "every path is as the run left it" : "every other path is back", problems[0]);
            Assert.AreEqual(created ? "after" : "before", File.ReadAllText(DotAssetPaths.Absolute(other)));
        }

        [Test]
        public void FailedRestoreSaysTheFileIsMissing()
        {
            // The run deleted the file and its backup cannot be copied back: the message says it is gone for now.
            string journal = Path.Combine(Path.GetTempPath(), "DotAssetRestore" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(journal);
            string gone = Folder + "/Gone.txt";
            var entries = new List<RunJournal.Entry> { new RunJournal.Entry { Path = gone, Existed = true, Backup = "1" } };
            List<string> problems = RunJournal.Restore(journal, entries, new RunLog("JournalRestoreTests", false));
            Directory.Delete(journal, true);
            Assert.AreEqual(1, problems.Count, string.Join("\n", problems.ToArray()));
            StringAssert.EndsWith("it is missing from disk until the run is undone", problems[0]);
        }

        [Test]
        public void MoveAssetRefusesAFolderWithUnsavedWork()
        {
            // A failed move rolls back by copying from the journal, which would lose the edit, so the move is refused.
            AssetDatabase.CreateFolder(Folder, "Sub");
            string mat = Folder + "/Sub/Unsaved.mat";
            AssetDatabase.CreateAsset(new Material(Shader.Find("Unlit/Color")), mat);
            var loaded = AssetDatabase.LoadAssetAtPath<Material>(mat);
            loaded.renderQueue = 2470;
            EditorUtility.SetDirty(loaded);
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            RunResult move = RunDispatcher.Run("MoveAsset", new string[0], "-from=" + Folder + "/Sub -to=" + Folder + "/Moved -apply", false);
            Assert.AreEqual(1, move.ExitCode, string.Join("\n", move.Lines.ToArray()));
            Assert.IsTrue(move.Lines.Any(l => l.Contains("unsaved changes")), string.Join("\n", move.Lines.ToArray()));
            Assert.IsTrue(AssetDatabase.IsValidFolder(Folder + "/Sub"), "the folder moved");
            Assert.AreEqual(2470, AssetDatabase.LoadAssetAtPath<Material>(mat).renderQueue, "the unsaved edit is gone");
        }

        [Test]
        public void MetaOnlyUndoIgnoresAReadOnlySourceFile()
        {
            // An import settings change journals only the .meta, so a read-only texture does not block its undo.
            string path = Folder + "/Rock_n.png";
            var texture = new Texture2D(2, 2);
            File.WriteAllBytes(DotAssetPaths.Absolute(path), texture.EncodeToPNG());
            Object.DestroyImmediate(texture);
            AssetDatabase.ImportAsset(path);
            string spec = Path.Combine(Path.GetTempPath(), "DotAssetRestore" + System.Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(spec, "{\"Targets\": [{\"AssetPath\": \"" + path + "\", \"Texture\": {\"TextureType\": \"NormalMap\"}}]}");
            RunResult edit;
            RunResult undo;
            try
            {
                edit = RunDispatcher.Run("EditImporter", new string[0], "-spec=\"" + spec + "\" -apply", false);
                Assert.AreEqual(0, edit.ExitCode, string.Join("\n", edit.Lines.ToArray()));
                Assert.AreEqual(TextureImporterType.NormalMap, ((TextureImporter)AssetImporter.GetAtPath(path)).textureType);
                string journal = edit.Outputs.Select(o => o.Replace('\\', '/')).FirstOrDefault(o => o.EndsWith("/journal.json"));
                Assert.IsNotNull(journal, "EditImporter -apply printed no journal");
                File.SetAttributes(DotAssetPaths.Absolute(path), FileAttributes.ReadOnly);
                undo = RunDispatcher.Run("UndoRun", new string[0], "-run=" + Path.GetFileName(Path.GetDirectoryName(journal)) + " -apply", false);
            }
            finally
            {
                File.SetAttributes(DotAssetPaths.Absolute(path), FileAttributes.Normal);
                File.Delete(spec);
            }
            Assert.AreEqual(0, undo.ExitCode, string.Join("\n", undo.Lines.ToArray()));
            Assert.AreEqual(TextureImporterType.Default, ((TextureImporter)AssetImporter.GetAtPath(path)).textureType);
        }

        [Test]
        public void RollBackDeletesAReadOnlyFilesBackup()
        {
            // A backup keeps the read-only attribute of its file, the rolled back journal still goes.
            string path = Folder + "/Held.txt";
            File.WriteAllText(DotAssetPaths.Absolute(path), "same");
            File.SetAttributes(DotAssetPaths.Absolute(path), FileAttributes.ReadOnly);
            var journal = new RunJournal("JournalRestoreTests");
            string dir = DotAssetPaths.Combine(RunJournal.Root, journal.Id);
            List<string> problems;
            try
            {
                RunJournal.Current = journal;
                RunJournal.Keep(path);
                RunJournal.Current = null;
                journal.RollBack(new RunLog("JournalRestoreTests", false), out problems);
            }
            finally
            {
                RunJournal.Current = null;
                File.SetAttributes(DotAssetPaths.Absolute(path), FileAttributes.Normal);
            }
            bool left = Directory.Exists(dir);
            bool recovered = RunJournal.RecoverInterrupted().Contains(journal.Id);
            DeleteJournal(dir);
            Assert.AreEqual(0, problems.Count, string.Join("\n", problems.ToArray()));
            Assert.IsFalse(left, "the rolled back journal is still there");
            Assert.IsFalse(recovered, "a rolled back journal was finalized as interrupted");
        }

        [Test]
        public void RollBackThatCannotDeleteItsFolderLeavesNoLog()
        {
            // Another program holds a backup, so the folder stays: without its journal.log, or the next run would take
            // the rolled back run for one that died.
            string path = Folder + "/Kept.txt";
            File.WriteAllText(DotAssetPaths.Absolute(path), "same");
            var journal = new RunJournal("JournalRestoreTests");
            string dir = DotAssetPaths.Combine(RunJournal.Root, journal.Id);
            List<string> problems;
            RunJournal.Current = journal;
            RunJournal.Keep(path);
            RunJournal.Current = null;
            List<FileStream> held = Directory.GetFiles(dir).Where(f => Path.GetFileName(f) != "journal.log")
                .Select(f => new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.Read)).ToList();
            try
            {
                journal.RollBack(new RunLog("JournalRestoreTests", false), out problems);
            }
            finally
            {
                held.ForEach(f => f.Dispose());
            }
            bool log = File.Exists(DotAssetPaths.Combine(dir, "journal.log"));
            bool recovered = RunJournal.RecoverInterrupted().Contains(journal.Id);
            DeleteJournal(dir);
            Assert.AreEqual(0, problems.Count, string.Join("\n", problems.ToArray()));
            Assert.IsFalse(log, "journal.log outlived the rollback");
            Assert.IsFalse(recovered, "a rolled back journal was finalized as interrupted");
        }

        // safe-1: a journal changed by hand names a file outside the project. Only a temp file made here.
        [Test]
        public void RestoreRefusesAPathOutsideTheProject()
        {
            string journal = Path.Combine(Path.GetTempPath(), "DotAssetRestore" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(journal);
            string outside = DotAssetPaths.Normalize(journal) + ".outside.txt";
            File.WriteAllText(outside, "mine");
            var entries = new List<RunJournal.Entry> { new RunJournal.Entry { Path = outside, Existed = false } };
            List<string> problems;
            bool stays;
            try
            {
                problems = RunJournal.Restore(journal, entries, new RunLog("JournalRestoreTests", false));
                stays = File.Exists(outside);
            }
            finally
            {
                File.Delete(outside);
                Directory.Delete(journal, true);
            }
            Assert.IsTrue(stays, "the file outside the project was deleted");
            Assert.AreEqual(1, problems.Count, string.Join("\n", problems.ToArray()));
            StringAssert.Contains("not a project asset path", problems[0]);
        }

        [Test]
        public void UndoRunRefusesAPathOutsideTheProject()
        {
            string id = "safe1-" + System.Guid.NewGuid().ToString("N");
            string journal = DotAssetPaths.Combine(RunJournal.Root, id);
            Directory.CreateDirectory(journal);
            string outside = DotAssetPaths.Normalize(Path.Combine(Path.GetTempPath(), id + ".txt"));
            File.WriteAllText(outside, "mine");
            // After matches the file, so nothing but the path itself stands against the undo.
            var json = new Newtonsoft.Json.Linq.JObject
            {
                ["Id"] = id,
                ["Seq"] = 0,
                ["RunName"] = "EditAsset",
                ["Entries"] = new Newtonsoft.Json.Linq.JArray(Newtonsoft.Json.Linq.JObject.FromObject(
                    new RunJournal.Entry { Path = outside, Existed = false, After = RunJournal.Hash(outside) })),
            };
            File.WriteAllText(DotAssetPaths.Combine(journal, RunJournal.FileName), json.ToString());
            RunResult undo;
            bool stays;
            try
            {
                UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
                undo = RunDispatcher.Run("UndoRun", new string[0], "-run=" + id + " -apply", false);
                stays = File.Exists(outside);
            }
            finally
            {
                File.Delete(outside);
                DeleteJournal(journal);
            }
            Assert.IsTrue(stays, "the file outside the project was deleted");
            Assert.AreEqual(1, undo.ExitCode, string.Join("\n", undo.Lines.ToArray()));
            StringAssert.Contains("not a project asset path", string.Join("\n", undo.Lines.ToArray()));
        }

        // safe-2: a file the journal cannot copy leaves no entry, so the rest of the run can still be put back.
        [Test]
        public void AFileTheJournalCannotCopyDoesNotStopTheRollback()
        {
            string a = Text("A.txt", "a");
            string b = Text("B.txt", "b");
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            List<string> problems = null;
            string message = null;
            WithJournal((journal, dir) =>
            {
                RunJournal.Keep(a);
                Write(a, "a2");
                using (Hold(b))
                {
                    var error = Assert.Throws<IOException>(() => RunJournal.Keep(b));
                    message = error.Message;
                    AssertLogged(dir, a);
                    RunJournal.Current = null;
                    journal.RollBack(new RunLog("JournalRestoreTests", false), out problems);
                }
            });
            Assert.AreEqual(0, problems.Count, string.Join("\n", problems.ToArray()));
            Assert.AreEqual("a", Read(a));
            Assert.AreEqual("b", Read(b));
            StringAssert.StartsWith(b + " could not be copied into the journal (", message);
            StringAssert.EndsWith("), nothing of it was written", message);
        }

        [Test]
        public void UndoRunRestoresTheRestOfARunWithAHeldFile()
        {
            string a = Material("A");
            string b = Material("B");
            string spec = Path.Combine(Path.GetTempPath(), "DotAssetRestore" + System.Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(spec, "{\"Targets\": [{\"AssetPath\": \"" + a + "\", \"RenderQueue\": 2470}, {\"AssetPath\": \"" + b + "\", \"RenderQueue\": 2470}]}");
            string before = Read(a);
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            string dir = null;
            try
            {
                RunResult edit;
                using (Hold(b))
                {
                    edit = RunDispatcher.Run("EditMaterial", new string[0], "-spec=\"" + spec + "\" -apply", false);
                }
                string lines = string.Join("\n", edit.Lines.ToArray());
                Assert.AreEqual(1, edit.ExitCode, lines);
                Assert.AreNotEqual(before, Read(a), "A was not written, the test shows nothing");
                string journal = edit.Outputs.Select(o => o.Replace('\\', '/')).FirstOrDefault(o => o.EndsWith("/journal.json"));
                Assert.IsNotNull(journal, lines);
                dir = Path.GetDirectoryName(journal);
                CollectionAssert.AreEqual(new[] { a }, RunJournal.EntriesOf(RunJournal.Load(journal)).Select(e => e.Path).ToArray());
                RunResult undo = RunDispatcher.Run("UndoRun", new string[0], "-run=" + Path.GetFileName(dir) + " -apply", false);
                Assert.AreEqual(0, undo.ExitCode, string.Join("\n", undo.Lines.ToArray()));
                StringAssert.Contains(b + " could not be copied into the journal", lines);
            }
            finally
            {
                File.Delete(spec);
                if (dir != null)
                {
                    DeleteJournal(dir);
                }
            }
            Assert.AreEqual(before, Read(a));
        }

        // keep-fail: a file the journal cannot copy fails its target, the targets after it are still written.
        [Test]
        public void EditMaterialFailsOnlyTheHeldTargetAndUndoRestoresTheRest()
        {
            string a = Material("A");
            string b = Material("B");
            string c = Material("C");
            string spec = Path.Combine(Path.GetTempPath(), "DotAssetRestore" + System.Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(spec, "{\"Targets\": [" + string.Join(", ", new[] { a, b, c }
                .Select(p => "{\"AssetPath\": \"" + p + "\", \"RenderQueue\": 2470}").ToArray()) + "]}");
            string[] before = { Read(a), Read(b), Read(c) };
            try
            {
                RunResult edit = RunHolding(b, "EditMaterial", new string[0], "-spec=\"" + spec + "\" -apply -atomic=false");
                AssertOnlyFailed(edit, b);
                Assert.AreNotEqual(before[0], Read(a), "A was not written");
                Assert.AreEqual(before[1], Read(b), "the held file was written");
                Assert.AreNotEqual(before[2], Read(c), "C was not tried");
                Undo(edit);
            }
            finally
            {
                File.Delete(spec);
            }
            CollectionAssert.AreEqual(before, new[] { Read(a), Read(b), Read(c) });
        }

        [Test]
        public void DeleteAssetFailsOnlyTheHeldTargetAndUndoRestoresTheRest()
        {
            string a = Material("A");
            string b = Material("B");
            string c = Material("C");
            RunResult delete = RunHolding(b, "DeleteAsset", new[] { a, b, c }, "-scandir=" + Folder + " -force -permanent -apply -atomic=false");
            AssertOnlyFailed(delete, b);
            Assert.IsFalse(File.Exists(DotAssetPaths.Absolute(a)), "A was not deleted");
            Assert.IsTrue(File.Exists(DotAssetPaths.Absolute(b)), "the held file was deleted");
            Assert.IsFalse(File.Exists(DotAssetPaths.Absolute(c)), "C was not tried");
            Undo(delete);
            Assert.IsTrue(File.Exists(DotAssetPaths.Absolute(a)) && File.Exists(DotAssetPaths.Absolute(c)));
        }

        // Unity reads no dependencies from a file another program holds, so a material it uses looks unused.
        [TestCase("Used.mat")]
        [TestCase("Used.mat,User.prefab,Other.mat")]
        [TestCase("User.prefab,Used.mat,Other.mat")]
        public void DeleteAssetDeletesNothingWhileAFileCannotBeRead(string names)
        {
            string material = Material("Used");
            string other = Material("Other");
            string prefab = Folder + "/User.prefab";
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.GetComponent<MeshRenderer>().sharedMaterial = AssetDatabase.LoadAssetAtPath<Material>(material);
            PrefabUtility.SaveAsPrefabAsset(go, prefab);
            Object.DestroyImmediate(go);
            string[] targets = names.Split(',').Select(n => Folder + "/" + n).ToArray();
            foreach (string args in new[] { "", " -permanent -apply -atomic=false" })
            {
                RunResult delete = RunHolding(prefab, "DeleteAsset", targets, "-scandir=" + Folder + args);
                string lines = string.Join("\n", delete.Lines.ToArray());
                Assert.AreEqual(1, delete.ExitCode, lines);
                StringAssert.Contains(prefab + " cannot be read, another program holds it", lines);
                Assert.IsTrue(new[] { prefab, material, other }.All(p => File.Exists(DotAssetPaths.Absolute(p))), "something was deleted\n" + lines);
            }
        }

        [Test]
        public void ResaveAssetFailsOnlyTheHeldTarget()
        {
            string a = Material("A");
            string b = Material("B");
            string c = Material("C");
            RunResult resave = RunHolding(b, "ResaveAsset", new[] { a, b, c }, "-apply -atomic=false");
            AssertOnlyFailed(resave, b);
            StringAssert.IsMatch(@"resaved (2 asset\(s\)|0 asset\(s\), 2 unchanged)", string.Join("\n", resave.Lines.ToArray()));
        }

        // A new file has nothing to copy, so here the journal's own log is what cannot be written.
        [Test]
        public void CreateAssetFailsTheTargetsItsJournalCannotTake()
        {
            string first = Text("First.txt", "first");
            string one = Folder + "/One.mat";
            string two = Folder + "/Two.mat";
            string spec = Path.Combine(Path.GetTempPath(), "DotAssetRestore" + System.Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(spec, "{\"Assets\": [{\"Kind\": \"Material\", \"Path\": \"" + one + "\"}, {\"Kind\": \"Material\", \"Path\": \"" + two + "\"}]}");
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            var ctx = new RunContext
            {
                RunName = "CreateAsset",
                Group = CommandGroup.Import,
                Assets = new List<string>(),
                Args = RunArgs.Parse("-spec=\"" + spec.Replace('\\', '/') + "\""),
                Log = new RunLog("JournalRestoreTests", false),
            };
            ExitCode code = ExitCode.Success;
            try
            {
                WithJournal((journal, dir) =>
                {
                    RunJournal.Keep(first);
                    using (new FileStream(DotAssetPaths.Combine(dir, "journal.log"), FileMode.Open, FileAccess.Read, FileShare.None))
                    {
                        code = new CreateAssetCommand().Execute(ctx);
                    }
                });
            }
            finally
            {
                File.Delete(spec);
            }
            Assert.AreEqual(ExitCode.Failed, code);
            CollectionAssert.AreEqual(new[] { one, two }, ctx.FailedTargets);
            Assert.IsFalse(File.Exists(DotAssetPaths.Absolute(one)) || File.Exists(DotAssetPaths.Absolute(two)), "a file in no journal was created");
        }

        // Five held files waited 2 s each, a run waits about 5 s in all.
        [Test]
        public void HeldFilesShareOneWaitPerRun()
        {
            string[] files = Enumerable.Range(1, 5).Select(i => Text("Held" + i + ".txt", "x")).ToArray();
            string other = Text("Other.txt", "x");
            var keeps = new System.Diagnostics.Stopwatch();
            var replace = new System.Diagnostics.Stopwatch();
            List<FileStream> held = files.Concat(new[] { other }).Select(Hold).ToList();
            try
            {
                WithJournal((journal, dir) =>
                {
                    keeps.Start();
                    foreach (string file in files)
                    {
                        Assert.Throws<IOException>(() => RunJournal.Keep(file));
                    }
                    keeps.Stop();
                    replace.Start();
                    Assert.Throws<IOException>(() => DotAssetPaths.ReplaceText(DotAssetPaths.Absolute(other), "y"));
                    replace.Stop();
                });
            }
            finally
            {
                held.ForEach(f => f.Dispose());
            }
            Assert.Less(keeps.Elapsed.TotalSeconds, 8, "Keep");
            Assert.Less(replace.Elapsed.TotalSeconds, 1, "ReplaceText after the wait ran out");
        }

        // A virus scanner holds many files of a large migration for a moment each. Those waits must not use up what the
        // run may wait for files that stay held, or the next short one fails and rolls everything back.
        [Test]
        public void AWaitThatEndsWellIsNotTakenFromTheRun()
        {
            var wait = new DotAssetPaths.HeldWait();
            int before = wait.Left;
            int tries = 0;
            DotAssetPaths.RetryWhileHeld(() =>
            {
                if (++tries < 4)
                {
                    throw new IOException("held");
                }
            }, null, wait);
            Assert.AreEqual(4, tries);
            Assert.AreEqual(before, wait.Left, "a write that went through used the run's wait");

            Assert.Throws<IOException>(() => DotAssetPaths.RetryWhileHeld(() => { throw new IOException("held"); }, null, wait));
            Assert.Less(wait.Left, before, "a file that stayed held used nothing");
        }

        static RunResult RunHolding(string held, string run, string[] assets, string args)
        {
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            using (Hold(held))
            {
                return RunDispatcher.Run(run, assets, args, false);
            }
        }

        static void AssertOnlyFailed(RunResult r, string target)
        {
            string lines = string.Join("\n", r.Lines.ToArray());
            Assert.AreEqual(1, r.ExitCode, lines);
            string[] failed = r.Lines.Where(l => l.Contains(" failed for ")).ToArray();
            Assert.AreEqual(1, failed.Length, lines);
            StringAssert.Contains(" failed for " + target + ". Reason: " + target + " could not be copied into the journal", failed[0], lines);
        }

        static void Undo(RunResult r)
        {
            string journal = r.Outputs.Select(o => o.Replace('\\', '/')).FirstOrDefault(o => o.EndsWith("/journal.json"));
            Assert.IsNotNull(journal, string.Join("\n", r.Lines.ToArray()));
            string dir = Path.GetDirectoryName(journal);
            RunResult undo = RunDispatcher.Run("UndoRun", new string[0], "-run=" + Path.GetFileName(dir) + " -apply", false);
            DeleteJournal(dir);
            Assert.AreEqual(0, undo.ExitCode, string.Join("\n", undo.Lines.ToArray()));
        }

        [Test]
        public void AFolderWithOneHeldFileIsNotJournaledAtAll()
        {
            Directory.CreateDirectory(DotAssetPaths.Absolute(Folder + "/Sub"));
            string sub = Folder + "/Sub";
            string a = Text("Sub/A.txt", "a");
            string b = Text("Sub/B.txt", "b");
            string c = Text("Sub/C.txt", "c");
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            List<string> problems = null;
            WithJournal((journal, dir) =>
            {
                // The run wrote B before it came to the folder, that entry stays.
                RunJournal.Keep(b);
                Write(b, "b2");
                using (Hold(c))
                {
                    StringAssert.StartsWith(sub + " could not be copied", Assert.Throws<IOException>(() => RunJournal.Keep(sub)).Message);
                    AssertLogged(dir, b);
                    // Asked again it fails again: a folder taken for kept would be deleted with C in no journal.
                    Assert.Throws<IOException>(() => RunJournal.Keep(sub));
                }
                RunJournal.Keep(sub);
                AssertLogged(dir, b, sub, a, c);
                Directory.Delete(DotAssetPaths.Absolute(sub), true);
                RunJournal.Current = null;
                journal.RollBack(new RunLog("JournalRestoreTests", false), out problems);
            });
            Assert.AreEqual(0, problems.Count, string.Join("\n", problems.ToArray()));
            Assert.AreEqual("a b c", Read(a) + " " + Read(b) + " " + Read(c));
        }

        [Test]
        public void ARecoveredRunHasNoEntryForWhatTheJournalDropped()
        {
            Directory.CreateDirectory(DotAssetPaths.Absolute(Folder + "/Sub"));
            string sub = Folder + "/Sub";
            string inside = Text("Sub/Inside.txt", "inside");
            string a = Text("A.txt", "a");
            string b = Text("B.txt", "b");
            string c = Text("C.txt", "c");
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            WithJournal((journal, dir) =>
            {
                RunJournal.Keep(a);
                Write(a, "a2");
                using (Hold(inside))
                {
                    Assert.Throws<IOException>(() => RunJournal.Keep(sub));
                }
                // The copy of B is made, its line is not.
                using (new FileStream(dir + "/journal.log", FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    Assert.Throws<IOException>(() => RunJournal.Keep(b));
                }
                RunJournal.Keep(c);
                Write(c, "c2");
                AssertLogged(dir, a, c);
                // The run dies here.
                RunJournal.Current = null;
                CollectionAssert.Contains(RunJournal.RecoverInterrupted(), journal.Id);
                var entries = RunJournal.EntriesOf(RunJournal.Load(dir + "/" + RunJournal.FileName));
                CollectionAssert.AreEqual(new[] { a, c }, entries.Select(e => e.Path).ToArray());
                RunResult undo = RunDispatcher.Run("UndoRun", new string[0], "-run=" + journal.Id + " -apply", false);
                Assert.AreEqual(0, undo.ExitCode, string.Join("\n", undo.Lines.ToArray()));
            });
            Assert.AreEqual("a b c inside", Read(a) + " " + Read(b) + " " + Read(c) + " " + Read(inside));
        }

        [Test]
        public void AMetaOnlyEntryOutlivesAFailedFullKeep()
        {
            string a = Text("A.txt", "a");
            Write(a + ".meta", "meta");
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            string meta = null;
            List<string> problems = null;
            WithJournal((journal, dir) =>
            {
                RunJournal.KeepMeta(a);
                Write(a + ".meta", "meta2");
                using (Hold(a))
                {
                    Assert.Throws<IOException>(() => RunJournal.Keep(a));
                }
                RunJournal.Entry entry = AssertLogged(dir, a);
                Assert.IsTrue(entry.MetaOnly, "the entry says the file was copied");
                RunJournal.Current = null;
                problems = RunJournal.Restore(dir, new List<RunJournal.Entry> { entry }, new RunLog("JournalRestoreTests", false));
                meta = File.ReadAllText(dir + "/" + entry.Backup + ".meta");
            });
            Assert.AreEqual(0, problems.Count, string.Join("\n", problems.ToArray()));
            Assert.AreEqual("meta", meta);
        }

        [TestCase("Keep")]
        [TestCase("Close")]
        [TestCase("Recover")]
        [TestCase("Restore")]
        [TestCase("Delete")]
        public void AFileHeldForAMomentDoesNoHarm(string step)
        {
            string a = Text("A.txt", "a");
            string created = Folder + "/New.txt";
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            List<string> problems = null;
            string after = null;
            WithJournal((journal, dir) =>
            {
                if (step == "Keep")
                {
                    WhileHeldForAMoment(a, () => RunJournal.Keep(a));
                    AssertLogged(dir, a);
                }
                RunJournal.Keep(a);
                Write(a, "a2");
                RunJournal.Keep(created);
                Write(created, "new");
                RunJournal.Current = null;
                if (step == "Close" || step == "Recover")
                {
                    WhileHeldForAMoment(a, () =>
                    {
                        if (step == "Close")
                        {
                            journal.Close();
                        }
                        else
                        {
                            RunJournal.RecoverInterrupted();
                        }
                    });
                    after = RunJournal.EntriesOf(RunJournal.Load(dir + "/" + RunJournal.FileName)).First(e => e.Path == a).After;
                    Assert.AreEqual(RunJournal.Hash(a), after);
                }
                WhileHeldForAMoment(step == "Restore" ? a : step == "Delete" ? created : null,
                    () => journal.RollBack(new RunLog("JournalRestoreTests", false), out problems));
            });
            Assert.AreEqual(0, problems.Count, string.Join("\n", problems.ToArray()));
            Assert.AreEqual("a", Read(a));
            Assert.IsFalse(File.Exists(DotAssetPaths.Absolute(created)), "the created file is still there");
        }

        [Test]
        public void ManyHeldFilesDoNotAddUpAtClose()
        {
            // 2 s each would be 16 s, together they wait 5 s.
            string[] paths = Enumerable.Range(0, 8).Select(i => Text("Held" + i + ".txt", "x")).ToArray();
            WithJournal((journal, dir) =>
            {
                foreach (string path in paths)
                {
                    RunJournal.Keep(path);
                }
                List<FileStream> held = paths.Select(Hold).ToList();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    journal.Close();
                }
                finally
                {
                    held.ForEach(h => h.Dispose());
                }
                Assert.Less(clock.ElapsedMilliseconds, 11000);
                Assert.IsTrue(RunJournal.EntriesOf(RunJournal.Load(dir + "/" + RunJournal.FileName)).All(e => e.After.StartsWith(RunJournal.Unreadable)));
            });
        }

        [TestCase("Save")]
        [TestCase("Move")]
        [TestCase("Delete")]
        public void UnityDoesNotWriteWhatTheHookCannotKeep(string action)
        {
            // Only the journal is held, so nothing but the hook stands between Unity and the file.
            string path = Material("Hooked");
            string before = Read(path);
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            string other = Text("Other.txt", "other");
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            WithJournal((journal, dir) =>
            {
                RunJournal.Keep(other);
                using (new FileStream(dir + "/journal.log", FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    if (action == "Save")
                    {
                        mat.renderQueue = 2470;
                        EditorUtility.SetDirty(mat);
#if UNITY_6000_0_OR_NEWER
                        AssetDatabase.SaveAssetIfDirty(mat);
#else
                        // Unity 2022.3 asks the hook only in SaveAssets. SaveAssetIfDirty passes it by there, which is
                        // why every command calls Keep itself.
                        AssetDatabase.SaveAssets();
#endif
                    }
                    else if (action == "Move")
                    {
                        AssetDatabase.MoveAsset(path, Folder + "/Moved.mat");
                    }
                    else
                    {
                        AssetDatabase.DeleteAsset(path);
                    }
                }
                AssertLogged(dir, other);
            });
            Assert.IsTrue(File.Exists(DotAssetPaths.Absolute(path)), action + " went through without a journal entry");
            Assert.AreEqual(before, Read(path), action + " went through without a journal entry");
        }

        // The current run's journal for body, gone again afterwards.
        static void WithJournal(System.Action<RunJournal, string> body)
        {
            var journal = new RunJournal("JournalRestoreTests");
            string dir = DotAssetPaths.Combine(RunJournal.Root, journal.Id);
            RunJournal.Current = journal;
            try
            {
                body(journal, dir);
            }
            finally
            {
                RunJournal.Current = null;
                DeleteJournal(dir);
            }
        }

        // The log names exactly these paths, in this order, after the scene list, and every entry has all its copies.
        // Returns the last one.
        static RunJournal.Entry AssertLogged(string dir, params string[] paths)
        {
            var entries = File.ReadAllLines(dir + "/journal.log").Skip(1)
                .Select(l => Newtonsoft.Json.Linq.JObject.Parse(l).ToObject<RunJournal.Entry>()).ToList();
            CollectionAssert.AreEqual(new[] { RunJournal.BuildSceneList }.Concat(paths).ToArray(), entries.Select(e => e.Path).ToArray());
            foreach (RunJournal.Entry e in entries.Where(e => e.Existed))
            {
                Assert.IsTrue(e.Folder || e.MetaOnly || File.Exists(dir + "/" + e.Backup), e.Path + " has no backup");
                Assert.IsTrue(!e.HadMeta || File.Exists(dir + "/" + e.Backup + ".meta"), e.Path + " has no .meta backup");
            }
            return entries[entries.Count - 1];
        }

        static void WhileHeldForAMoment(string path, System.Action action)
        {
            if (path == null)
            {
                action();
                return;
            }
            FileStream held = Hold(path);
            var release = new System.Threading.Thread(() =>
            {
                System.Threading.Thread.Sleep(300);
                held.Dispose();
            });
            release.Start();
            try
            {
                action();
            }
            finally
            {
                release.Join();
            }
        }

        static FileStream Hold(string path)
        {
            return new FileStream(DotAssetPaths.Absolute(path), FileMode.Open, FileAccess.Read, FileShare.None);
        }

        static string Text(string name, string text)
        {
            Write(Folder + "/" + name, text);
            return Folder + "/" + name;
        }

        static string Material(string name)
        {
            string path = Folder + "/" + name + ".mat";
            AssetDatabase.CreateAsset(new Material(Shader.Find("Unlit/Color")), path);
            return path;
        }

        static void Write(string path, string text)
        {
            File.WriteAllText(DotAssetPaths.Absolute(path), text);
        }

        static string Read(string path)
        {
            return File.ReadAllText(DotAssetPaths.Absolute(path));
        }

        static void DeleteJournal(string dir)
        {
            if (!Directory.Exists(dir))
            {
                return;
            }
            foreach (string file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }
            Directory.Delete(dir, true);
        }
    }
}
