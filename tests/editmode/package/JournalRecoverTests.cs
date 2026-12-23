using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;

namespace DotAsset.Tests
{
    // A run that died before it closed its journal: the journal.log it left is finalized by the next start or run.
    public sealed class JournalRecoverTests
    {
        const string Folder = "Assets/DotAssetRecoverTest";

        // Journal folders from before the test, TearDown deletes every other one.
        HashSet<string> journals;

        static IEnumerable<string> JournalDirs()
        {
            return Directory.Exists(RunJournal.Root) ? Directory.GetDirectories(RunJournal.Root) : new string[0];
        }

        [SetUp]
        public void SetUp()
        {
            journals = new HashSet<string>(JournalDirs());
            AssetDatabase.CreateFolder("Assets", "DotAssetRecoverTest");
        }

        [TearDown]
        public void TearDown()
        {
            RunJournal.Current = null;
            RunJournal.TaskId = null;
            foreach (string dir in JournalDirs())
            {
                if (!journals.Contains(dir))
                {
                    Directory.Delete(dir, true);
                }
            }
            AssetDatabase.DeleteAsset(Folder);
        }

        [Test]
        public void RecoverFinalizesALogAndNamesItsTask()
        {
            string path = Folder + "/Kept.txt";
            File.WriteAllText(DotAssetPaths.Absolute(path), "before");
            RunJournal.TaskId = "task-1";
            var journal = new RunJournal("RecoverTest");
            RunJournal.Current = journal;
            RunJournal.Keep(path);
            // The run dies here: Close is never called.
            RunJournal.Current = null;
            RunJournal.TaskId = null;
            string dir = DotAssetPaths.Combine(RunJournal.Root, journal.Id);
            try
            {
                string log = DotAssetPaths.Combine(dir, "journal.log");
                Assert.AreEqual("task-1", (string)JObject.Parse(File.ReadAllLines(log)[0])["Task"]);
                File.WriteAllText(DotAssetPaths.Absolute(path), "written before the crash");

                List<string> finalized = RunJournal.RecoverInterrupted();
                CollectionAssert.Contains(finalized, journal.Id);
                Assert.IsFalse(File.Exists(log), "the log is replaced by journal.json");
                JObject json = RunJournal.Load(DotAssetPaths.Combine(dir, RunJournal.FileName));
                Assert.AreEqual(true, (bool)json["Interrupted"]);
                Assert.AreEqual("task-1", (string)json["Task"]);
                Assert.AreEqual(RunJournal.Hash(path), (string)json["Entries"][0]["After"], "After is the state when it was recovered");
                CollectionAssert.DoesNotContain(RunJournal.RecoverInterrupted(), journal.Id, "a journal is finalized once");
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        static string NewFile(string name)
        {
            string path = Folder + "/" + name;
            File.WriteAllText(DotAssetPaths.Absolute(path), "before");
            AssetDatabase.ImportAsset(path);
            return path;
        }

        static string Dir(RunJournal journal)
        {
            return DotAssetPaths.Combine(RunJournal.Root, journal.Id);
        }

        static JObject Recovered(RunJournal journal)
        {
            return RunJournal.Load(DotAssetPaths.Combine(Dir(journal), RunJournal.FileName));
        }

        // A journal of a run that keeps the paths and dies before Close.
        static RunJournal Died(params string[] paths)
        {
            var journal = new RunJournal("RecoverTest");
            RunJournal.Current = journal;
            foreach (string path in paths)
            {
                RunJournal.Keep(path);
            }
            RunJournal.Current = null;
            return journal;
        }

        [Test]
        public void RecoverSkipsALineTheCrashCutOff()
        {
            string first = NewFile("First.txt");
            string second = NewFile("Second.txt");
            RunJournal journal = Died(first, second);
            File.AppendAllText(DotAssetPaths.Combine(Dir(journal), "journal.log"), "{\"Path\":\"" + Folder + "/Third.txt\",\"Exis");

            CollectionAssert.Contains(RunJournal.RecoverInterrupted(), journal.Id);
            JObject json = Recovered(journal);
            Assert.AreEqual(true, (bool)json["Interrupted"]);
            CollectionAssert.AreEqual(new[] { first, second }, RunJournal.EntriesOf(json).Select(e => e.Path).ToArray());
        }

        [Test]
        public void RecoverMergesTwoLinesOfOnePath()
        {
            string path = NewFile("Twice.txt");
            var journal = new RunJournal("RecoverTest");
            RunJournal.Current = journal;
            RunJournal.KeepMeta(path);
            RunJournal.Keep(path);
            RunJournal.Current = null;
            string log = DotAssetPaths.Combine(Dir(journal), "journal.log");
            Assert.AreEqual(2, File.ReadAllLines(log).Count(l => l.Contains(path)), "the log names the path twice");
            File.WriteAllText(DotAssetPaths.Absolute(path), "written before the crash");

            CollectionAssert.Contains(RunJournal.RecoverInterrupted(), journal.Id);
            List<RunJournal.Entry> entries = RunJournal.EntriesOf(Recovered(journal));
            Assert.AreEqual(1, entries.Count, "one entry per path");
            Assert.AreEqual(path, entries[0].Path);
            Assert.IsFalse(entries[0].MetaOnly, "the file was copied by the later line");

            RunResult undo = RunDispatcher.Run("UndoRun", new string[0], "-run=" + journal.Id + " -apply", false);
            Assert.AreEqual(0, undo.ExitCode, string.Join("\n", undo.Lines.ToArray()));
            Assert.AreEqual("before", File.ReadAllText(DotAssetPaths.Absolute(path)));
        }

        [Test]
        public void RecoverLeavesAnUnreadableLogAndFinishesTheOthers()
        {
            RunJournal journal = Died(NewFile("Good.txt"));
            // Named to be listed before the good journal, so stopping at it would show.
            string torn = DotAssetPaths.Combine(RunJournal.Root, "00000000-torn-header");
            Directory.CreateDirectory(torn);
            string log = DotAssetPaths.Combine(torn, "journal.log");
            File.WriteAllText(log, "{\"Id\":\"00000000-torn-header\",\"Se");

            List<string> finalized = null;
            Assert.DoesNotThrow(() => finalized = RunJournal.RecoverInterrupted());
            CollectionAssert.Contains(finalized, journal.Id);
            Assert.IsTrue(File.Exists(log), "the unreadable log was removed");
            Assert.IsFalse(File.Exists(DotAssetPaths.Combine(torn, RunJournal.FileName)), "a journal.json from an unreadable log");
        }
    }
}
