using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // An UndoRun that fails at a restore stays open, so the same undo goes through once the problem is gone.
    public sealed class UndoRetryTests
    {
        const string Folder = "Assets/DotAssetUndoTest";
        const string Mat = Folder + "/Undo.mat";
        string spec;

        [SetUp]
        public void SetUp()
        {
            AssetDatabase.CreateFolder("Assets", "DotAssetUndoTest");
            AssetDatabase.CreateAsset(new Material(Shader.Find("Unlit/Color")), Mat);
            spec = Path.Combine(Path.GetTempPath(), "DotAssetUndo" + System.Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(spec, "{\"Targets\": [{\"AssetPath\": \"" + Mat + "\", \"RenderQueue\": 2480}]}");
        }

        [TearDown]
        public void TearDown()
        {
            File.Delete(spec);
            AssetDatabase.DeleteAsset(Folder);
        }

        static int Queue()
        {
            return AssetDatabase.LoadAssetAtPath<Material>(Mat).renderQueue;
        }

        [Test]
        public void FailedUndoCanBeRetried()
        {
            int before = Queue();
            RunResult edit = RunDispatcher.Run("EditMaterial", new string[0], "-spec=\"" + spec + "\" -apply", false);
            Assert.AreEqual(0, edit.ExitCode, string.Join("\n", edit.Lines.ToArray()));
            string journal = edit.Outputs.Select(o => o.Replace('\\', '/')).FirstOrDefault(o => o.EndsWith("/journal.json"));
            Assert.IsNotNull(journal, "EditMaterial -apply printed no journal");
            string run = "-run=" + Path.GetFileName(Path.GetDirectoryName(journal)) + " -apply";
            Assert.AreEqual(2480, Queue());

            // Held open by another program: readable, not writable, not read-only, so only the restore's copy fails.
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            RunResult failed;
            using (new FileStream(DotAssetPaths.Absolute(Mat), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                failed = RunDispatcher.Run("UndoRun", new string[0], run, false);
            }
            Assert.AreEqual(1, failed.ExitCode, string.Join("\n", failed.Lines.ToArray()));
            Assert.AreEqual(2480, Queue(), "the failed undo changed the material");

            RunResult retried = RunDispatcher.Run("UndoRun", new string[0], run, false);
            Assert.AreEqual(0, retried.ExitCode, string.Join("\n", retried.Lines.ToArray()));
            Assert.AreEqual(before, Queue());
            Assert.AreEqual(2, RunDispatcher.Run("UndoRun", new string[0], run, false).ExitCode, "a second undo is refused");
        }

        // Undo.mat with the render queue, through EditMaterial. Returns the -run=<id> -apply that undoes it.
        string Edit(int queue)
        {
            File.WriteAllText(spec, "{\"Targets\": [{\"AssetPath\": \"" + Mat + "\", \"RenderQueue\": " + queue + "}]}");
            return RunOf(Finish(0, "EditMaterial", "-spec=\"" + spec + "\" -apply"));
        }

        static RunResult Finish(int code, string run, string args)
        {
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            RunResult r = RunDispatcher.Run(run, new string[0], args, false);
            Assert.AreEqual(code, r.ExitCode, run + " " + args + "\n" + string.Join("\n", r.Lines.ToArray()));
            return r;
        }

        [Test]
        public void TheDryRunNamesTheFileAndRestoresNothing()
        {
            string run = Edit(2470);
            RunResult dry = Finish(0, "UndoRun", run.Replace(" -apply", string.Empty));
            Assert.IsTrue(dry.Plan.Any(p => (string)p["Path"] == Mat && (string)p["Action"] == "rewrite"), "Undo.mat is not planned as a rewrite");
            Assert.AreEqual(2470, Queue(), "the dry run restored Undo.mat");
            StringAssert.Contains("m_CustomRenderQueue: 2470", File.ReadAllText(DotAssetPaths.Absolute(Mat)));
            Finish(0, "UndoRun", run);
        }

        // As a VCS checkout leaves a file. The refused undo is not counted as done.
        [Test]
        public void AReadOnlyFileRefusesTheUndoUntilItIsWritable()
        {
            int before = Queue();
            string run = Edit(2475);
            string file = DotAssetPaths.Absolute(Mat);
            File.SetAttributes(file, FileAttributes.ReadOnly);
            RunResult refused;
            try
            {
                refused = Finish(1, "UndoRun", run);
            }
            finally
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }
            StringAssert.Contains("read-only on disk", string.Join("\n", refused.Lines.ToArray()));
            Assert.AreEqual(2475, Queue(), "the refused undo changed the material");
            Finish(0, "UndoRun", run);
            Assert.AreEqual(before, Queue());
            Finish(2, "UndoRun", run);
        }

        [Test]
        public void ALaterChangeRefusesTheUndo()
        {
            string first = Edit(2490);
            Edit(2491);
            RunResult refused = Finish(1, "UndoRun", first);
            StringAssert.Contains("changed after EditMaterial wrote it", string.Join("\n", refused.Lines.ToArray()));
            Assert.AreEqual(2491, Queue(), "the refused undo changed the material");
        }

        // A journal from before 0.9.5 has no Seq. Its name sorts last here, which must not make it the newest run.
        [Test]
        public void LastPassesOverAJournalWithoutASeq()
        {
            int before = Queue();
            Edit(2470);
            const string id = "99991231-235959-999";
            string legacy = DotAssetPaths.Combine(RunJournal.Root, id);
            Directory.CreateDirectory(legacy);
            try
            {
                File.WriteAllText(DotAssetPaths.Combine(legacy, RunJournal.FileName), "{\"Id\": \"" + id + "\", \"RunName\": \"MoveAsset\", \"Entries\": []}");
                Finish(0, "UndoRun", "-run=last -apply");
            }
            finally
            {
                // The undo prunes the oldest journals as it closes, this one counts as the oldest.
                if (Directory.Exists(legacy))
                {
                    Directory.Delete(legacy, true);
                }
            }
            Assert.AreEqual(before, Queue(), "-run=last did not undo the edit");
        }

        const string Moved = Folder + "/Moved";

        static string MoveIntoANewFolder()
        {
            string run = RunOf(Finish(0, "MoveAsset", "-from=" + Mat + " -to=" + Moved + "/Undo.mat -apply"));
            Assert.IsFalse(File.Exists(DotAssetPaths.Absolute(Mat)), "Undo.mat was not moved");
            return run;
        }

        [Test]
        public void AMoveUndoneKeepsTheGuidAndTakesTheNewFolderAway()
        {
            string guid = AssetDatabase.AssetPathToGUID(Mat);
            Finish(0, "UndoRun", MoveIntoANewFolder());
            Assert.IsTrue(File.Exists(DotAssetPaths.Absolute(Mat)), "Undo.mat is not back");
            StringAssert.Contains("guid: " + guid, File.ReadAllText(DotAssetPaths.Absolute(Mat) + ".meta"));
            Assert.IsFalse(Directory.Exists(DotAssetPaths.Absolute(Moved)), "the folder the move made is left");
        }

        // The undo would delete the added file with the folder.
        [Test]
        public void AFileAddedToTheNewFolderRefusesTheUndo()
        {
            string run = MoveIntoANewFolder();
            string later = DotAssetPaths.Absolute(Moved + "/Later.txt");
            File.WriteAllText(later, "added after the move");
            RunResult refused = Finish(1, "UndoRun", run);
            StringAssert.Contains(Moved + ". Reason: changed after MoveAsset wrote it", string.Join("\n", refused.Lines.ToArray()));
            Assert.IsTrue(File.Exists(later) && File.Exists(DotAssetPaths.Absolute(Moved + "/Undo.mat")), "the refused undo removed a file");
            File.Delete(later);
            File.Delete(later + ".meta");
            Finish(0, "UndoRun", run);
            Assert.IsTrue(File.Exists(DotAssetPaths.Absolute(Mat)), "Undo.mat is not back");
            Assert.IsFalse(Directory.Exists(DotAssetPaths.Absolute(Moved)), "the folder the move made is left");
        }

        // Any run finalizes the journal of a run that died, here an export. An edit by hand after that is a later change.
        [Test]
        public void TheNextRunRecoversARunThatDiedBeforeAnyoneEdits()
        {
            int before = Queue();
            string run = Edit(2500);
            string dir = DotAssetPaths.Combine(RunJournal.Root, run.Substring(5).Replace(" -apply", string.Empty));
            string closed = DotAssetPaths.Combine(dir, RunJournal.FileName);
            JObject json = RunJournal.Load(closed);
            var log = new System.Collections.Generic.List<string> { new JObject { ["Id"] = json["Id"], ["Seq"] = json["Seq"], ["RunName"] = json["RunName"] }.ToString(Newtonsoft.Json.Formatting.None) };
            foreach (JObject entry in (JArray)json["Entries"])
            {
                entry.Remove("After");
                log.Add(entry.ToString(Newtonsoft.Json.Formatting.None));
            }
            File.WriteAllText(DotAssetPaths.Combine(dir, "journal.log"), string.Join("\n", log.ToArray()) + "\n{\"Path\": \"Assets/cut off");
            File.Delete(closed);

            Finish(0, "TypeCatalogExport", "-filter=RunTestField");
            Assert.IsTrue(File.Exists(closed), "the export did not recover the run");

            string file = DotAssetPaths.Absolute(Mat);
            string text = File.ReadAllText(file);
            StringAssert.Contains("m_CustomRenderQueue: 2500", text);
            File.WriteAllText(file, text.Replace("m_CustomRenderQueue: 2500", "m_CustomRenderQueue: 2505"));
            RunResult refused = Finish(1, "UndoRun", run);
            StringAssert.Contains("changed after", string.Join("\n", refused.Lines.ToArray()));
            StringAssert.Contains("m_CustomRenderQueue: 2505", File.ReadAllText(file), "the refused undo took the edit by hand away");
            File.WriteAllText(file, text);
            RunResult undone = Finish(0, "UndoRun", run);
            StringAssert.Contains("stopped before it finished", string.Join("\n", undone.Lines.ToArray()));
            Assert.AreEqual(before, Queue());
        }

        static string RunOf(RunResult r)
        {
            string journal = r.Outputs.Select(o => o.Replace('\\', '/')).FirstOrDefault(o => o.EndsWith("/journal.json"));
            Assert.IsNotNull(journal, "the run printed no journal\n" + string.Join("\n", r.Lines.ToArray()));
            return "-run=" + Path.GetFileName(Path.GetDirectoryName(journal)) + " -apply";
        }

        [Test]
        public void PartialUndoOfAWriteCanBeRetried()
        {
            // R5-4: with -atomic=false a failed undo keeps the paths it already put back. A retry takes them as back,
            // not as changed after the run. The restore goes newest first, so Undo2.mat is back before Undo.mat fails.
            const string Mat2 = Folder + "/Undo2.mat";
            AssetDatabase.CreateAsset(new Material(Shader.Find("Unlit/Color")), Mat2);
            string before = RunJournal.Hash(Mat), before2 = RunJournal.Hash(Mat2);
            File.WriteAllText(spec, "{\"Targets\": [{\"AssetPath\": \"" + Mat + "\", \"RenderQueue\": 2480}, {\"AssetPath\": \"" + Mat2 + "\", \"RenderQueue\": 2480}]}");
            RunResult edit = RunDispatcher.Run("EditMaterial", new string[0], "-spec=\"" + spec + "\" -apply", false);
            Assert.AreEqual(0, edit.ExitCode, string.Join("\n", edit.Lines.ToArray()));
            string run = RunOf(edit);

            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            RunResult partial;
            using (new FileStream(DotAssetPaths.Absolute(Mat), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                partial = RunDispatcher.Run("UndoRun", new string[0], run + " -atomic=false", false);
            }
            Assert.AreEqual(1, partial.ExitCode, string.Join("\n", partial.Lines.ToArray()));
            Assert.AreEqual(before2, RunJournal.Hash(Mat2), "Undo2.mat was not put back before Undo.mat stopped the undo");

            RunResult retried = RunDispatcher.Run("UndoRun", new string[0], run, false);
            Assert.AreEqual(0, retried.ExitCode, string.Join("\n", retried.Lines.ToArray()));
            Assert.AreEqual(before, RunJournal.Hash(Mat));
            Assert.AreEqual(before2, RunJournal.Hash(Mat2));
        }

        [Test]
        public void PartialUndoOfACreateCanBeRetried()
        {
            // R5-4: a created path the failed undo already deleted is back too.
            const string A = Folder + "/NewA.mat", B = Folder + "/NewB.mat";
            File.WriteAllText(spec, "{\"Assets\": [{\"Kind\": \"Material\", \"Path\": \"" + A + "\", \"Shader\": \"Unlit/Color\"}, {\"Kind\": \"Material\", \"Path\": \"" + B + "\", \"Shader\": \"Unlit/Color\"}]}");
            RunResult create = RunDispatcher.Run("CreateAsset", new string[0], "-spec=\"" + spec + "\" -apply", false);
            Assert.AreEqual(0, create.ExitCode, string.Join("\n", create.Lines.ToArray()));
            string run = RunOf(create);

            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            RunResult partial;
            using (new FileStream(DotAssetPaths.Absolute(A), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                partial = RunDispatcher.Run("UndoRun", new string[0], run + " -atomic=false", false);
            }
            Assert.AreEqual(1, partial.ExitCode, string.Join("\n", partial.Lines.ToArray()));
            Assert.IsFalse(File.Exists(DotAssetPaths.Absolute(B)), "NewB.mat was not deleted before NewA.mat stopped the undo");

            RunResult retried = RunDispatcher.Run("UndoRun", new string[0], run, false);
            Assert.AreEqual(0, retried.ExitCode, string.Join("\n", retried.Lines.ToArray()));
            Assert.IsFalse(File.Exists(DotAssetPaths.Absolute(A)));
            Assert.IsFalse(File.Exists(DotAssetPaths.Absolute(B)));
        }

        [Test]
        public void UndoRefusesAPathItCannotRead()
        {
            // Unreadable now cannot be told apart from changed, so nothing is restored until it can be read.
            RunResult edit = RunDispatcher.Run("EditMaterial", new string[0], "-spec=\"" + spec + "\" -apply", false);
            Assert.AreEqual(0, edit.ExitCode, string.Join("\n", edit.Lines.ToArray()));
            string journal = edit.Outputs.Select(o => o.Replace('\\', '/')).FirstOrDefault(o => o.EndsWith("/journal.json"));
            string run = "-run=" + Path.GetFileName(Path.GetDirectoryName(journal)) + " -apply";
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            RunResult refused;
            // Unity 2022.3 keeps the file open after the edit, so it could not be held alone.
            AssetDatabase.ReleaseCachedFileHandles();
            using (new FileStream(DotAssetPaths.Absolute(Mat), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                refused = RunDispatcher.Run("UndoRun", new string[0], run, false);
            }
            Assert.AreEqual(1, refused.ExitCode, string.Join("\n", refused.Lines.ToArray()));
            Assert.IsTrue(refused.Lines.Any(l => l.Contains("could not be read")), string.Join("\n", refused.Lines.ToArray()));
            Assert.AreEqual(2480, Queue(), "the refused undo changed the material");
            Assert.AreEqual(0, RunDispatcher.Run("UndoRun", new string[0], run, false).ExitCode, "readable again, the undo goes through");
        }

        [Test]
        public void LastTakesOnlyThisCallersRunAndNeverAnUndo()
        {
            // B5: -run=last refuses another caller's run, and after an undo it refuses to redo.
            int before = Queue();
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            try
            {
                RunJournal.Caller = "agent-a";
                RunResult edit = RunDispatcher.Run("EditMaterial", new string[0], "-spec=\"" + spec + "\" -apply", false);
                Assert.AreEqual(0, edit.ExitCode, string.Join("\n", edit.Lines.ToArray()));
                string journal = edit.Outputs.Select(o => o.Replace('\\', '/')).First(o => o.EndsWith("/journal.json"));
                Assert.AreEqual("agent-a", (string)RunJournal.Load(journal)["Caller"]);

                RunJournal.Caller = "agent-b";
                RunResult other = RunDispatcher.Run("UndoRun", new string[0], "-run=last -apply", false);
                Assert.AreEqual(2, other.ExitCode, string.Join("\n", other.Lines.ToArray()));
                Assert.IsTrue(other.Lines.Any(l => l.Contains("caller agent-a")), string.Join("\n", other.Lines.ToArray()));
                RunJournal.Caller = null;
                Assert.AreEqual(2, RunDispatcher.Run("UndoRun", new string[0], "-run=last -apply", false).ExitCode, "no caller is not agent-a");
                Assert.AreEqual(2480, Queue(), "a refused undo changed the material");

                RunJournal.Caller = "agent-a";
                RunResult undo = RunDispatcher.Run("UndoRun", new string[0], "-run=last -apply", false);
                Assert.AreEqual(0, undo.ExitCode, string.Join("\n", undo.Lines.ToArray()));
                Assert.AreEqual(before, Queue());
                RunResult redo = RunDispatcher.Run("UndoRun", new string[0], "-run=last -apply", false);
                Assert.AreEqual(2, redo.ExitCode, string.Join("\n", redo.Lines.ToArray()));
                Assert.IsTrue(redo.Lines.Any(l => l.Contains("is an undo")), string.Join("\n", redo.Lines.ToArray()));
                Assert.AreEqual(before, Queue(), "-run=last redid the run");
            }
            finally
            {
                RunJournal.Caller = null;
            }
        }
    }
}
