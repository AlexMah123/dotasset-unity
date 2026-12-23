using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;

namespace DotAsset.Tests
{
    // The journal keeps the newest 200 folders. One that still has work to undo, an interrupted run or a rollback
    // that could not finish, is kept past the cap until UndoRun has undone it.
    public sealed class JournalPruneTests : RunFixture
    {
        readonly List<string> made = new List<string>();

        string Fake(string name, long seq, JObject extra)
        {
            string dir = DotAssetPaths.Combine(RunJournal.Root, "DotAssetPruneTest-" + name);
            Directory.CreateDirectory(dir);
            var json = new JObject { ["Id"] = "DotAssetPruneTest-" + name, ["Seq"] = seq, ["RunName"] = "EditAsset" };
            json.Merge(extra);
            json["Entries"] = new JArray();
            File.WriteAllText(DotAssetPaths.Combine(dir, RunJournal.FileName), json.ToString());
            made.Add(dir);
            return dir;
        }

        [TearDown]
        public void DeleteFakes()
        {
            foreach (string dir in made)
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, true);
                }
            }
            made.Clear();
        }

        [Test]
        public void PruneKeepsJournalsWithWorkLeftToUndo()
        {
            // The oldest four, behind 200 newer ones, so all four are past the cap.
            string interrupted = Fake("interrupted", 1, new JObject { ["Interrupted"] = true });
            string incomplete = Fake("incomplete", 2, new JObject { ["RollbackIncomplete"] = true });
            string undone = Fake("undone", 3, new JObject { ["Interrupted"] = true, ["UndoneBy"] = "x" });
            string plain = Fake("plain", 4, new JObject());
            for (int i = 0; i < 200; i++)
            {
                Fake("filler" + i, 100 + i, new JObject());
            }

            // Any writing run prunes when its journal closes.
            Ok("CreateAsset", Spec(@"{'Assets': [{'Kind': 'Folder', 'Path': '" + Folder + @"/Pruned'}]}"));

            Assert.IsTrue(Directory.Exists(interrupted), "an interrupted run's journal was pruned, it can no longer be undone");
            Assert.IsTrue(Directory.Exists(incomplete), "a journal whose rollback could not finish was pruned");
            Assert.IsFalse(Directory.Exists(undone), "an undone journal was kept past the cap");
            Assert.IsFalse(Directory.Exists(plain), "a finished journal was kept past the cap");
        }

        [Test]
        public void SizePrunesTheOldestButNeverTheNewestThirty()
        {
            // A folder of its own, so the project's journals are left alone. Each journal holds 1000 bytes and more.
            string root = DotAssetPaths.Combine(Path.GetTempPath().Replace('\\', '/').TrimEnd('/'), "DotAssetPruneSize" + System.Guid.NewGuid().ToString("N"));
            try
            {
                var dirs = new List<string>();
                for (int i = 0; i < 40; i++)
                {
                    string dir = DotAssetPaths.Combine(root, "j" + i);
                    Directory.CreateDirectory(dir);
                    var json = new JObject { ["Id"] = "j" + i, ["Seq"] = 100 + i, ["RunName"] = "EditAsset", ["Entries"] = new JArray() };
                    if (i == 0)
                    {
                        json["Interrupted"] = true;
                    }
                    File.WriteAllText(DotAssetPaths.Combine(dir, RunJournal.FileName), json.ToString());
                    File.WriteAllBytes(DotAssetPaths.Combine(dir, "backup"), new byte[1000]);
                    dirs.Add(dir);
                }
                long each = new DirectoryInfo(dirs[39]).GetFiles().Sum(f => f.Length);

                // Room for about 35: the oldest go, the interrupted one stays.
                RunJournal.Prune(root, each * 35 + each / 2);
                Assert.IsTrue(Directory.Exists(dirs[0]), "an interrupted journal was pruned for size");
                Assert.IsFalse(Directory.Exists(dirs[1]), "the folder is over the limit and the oldest journal is still there");
                Assert.AreEqual(35, Directory.GetDirectories(root).Length);

                RunJournal.Prune(root, 0);
                Assert.AreEqual(31, Directory.GetDirectories(root).Length, "the newest 30 and the interrupted one stay");
                Assert.IsTrue(Directory.Exists(dirs[10]));
                Assert.IsFalse(Directory.Exists(dirs[9]));
            }
            finally
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, true);
                }
            }
        }

        static string JournalOf(RunResult r)
        {
            return r.Outputs.Select(o => o.Replace('\\', '/')).First(o => o.EndsWith("/journal.json"));
        }

        RunResult MakeFolder(string name)
        {
            return Ok("CreateAsset", Spec(@"{'Assets': [{'Kind': 'Folder', 'Path': '" + Folder + "/" + name + @"'}]}"));
        }

        [Test]
        public void FortyRunsAreAllStillThere()
        {
            var journals = new List<string>();
            for (int i = 0; i < 40; i++)
            {
                journals.Add(JournalOf(MakeFolder("F" + i)));
            }
            Assert.AreEqual(0, journals.Count(j => !File.Exists(Absolute(j))), "journals of this session were pruned");
        }

        [Test]
        public void TheRefusalNamesTheRunThatStillStands()
        {
            string first = Path.GetFileName(Path.GetDirectoryName(JournalOf(MakeFolder("First"))));
            MakeFolder("Second");
            Ok("UndoRun", "-run=last -apply");
            RunResult again = Run("UndoRun", "-run=last -apply");
            string lines = string.Join("\n", again.Lines.ToArray());
            Assert.AreEqual(2, again.ExitCode, lines);
            Assert.IsTrue(again.Lines.Any(l => l.Contains("still stands is CreateAsset " + first)), lines);
            Assert.IsTrue(AssetDatabase.IsValidFolder(Folder + "/First"), "the refused undo changed the project");

            // An undo of the undo is a redo, its changes are in place, so it is the one named.
            string undo = (string)RunJournal.AllNewestFirst()[0]["Id"];
            string redo = Path.GetFileName(Path.GetDirectoryName(JournalOf(Ok("UndoRun", "-run=" + undo + " -apply"))));
            RunResult after = Run("UndoRun", "-run=last -apply");
            Assert.IsTrue(after.Lines.Any(l => l.Contains("still stands is UndoRun " + redo)), string.Join("\n", after.Lines.ToArray()));
        }
    }
}
