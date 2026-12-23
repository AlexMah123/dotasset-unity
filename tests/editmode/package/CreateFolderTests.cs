using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // CreateAsset into folders made on disk that Unity has not imported: they are used as they are, never doubled
    // as "X 1", and stay the user's own when the run is undone.
    public sealed class CreateFolderTests : RunFixture
    {
        const string OnDisk = Folder + "/OnDisk";
        const string Nested = OnDisk + "/Materials";
        const string Mat = Nested + "/M.mat";

        [Test]
        public void AFolderOnDiskThatIsNotImportedIsUsed()
        {
            CreateInFolderOnDisk();
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<Material>(Mat));
            CollectionAssert.AreEquivalent(new[] { "OnDisk" }, Directories(Folder));
            CollectionAssert.AreEquivalent(new[] { "Materials" }, Directories(OnDisk));
        }

        [Test]
        public void UndoLeavesTheFolderThatWasOnDisk()
        {
            RunResult created = CreateInFolderOnDisk();
            string journal = JournalOf(created);
            string[] paths = JObject.Parse(File.ReadAllText(journal))["Entries"].Select(e => (string)e["Path"]).ToArray();
            CollectionAssert.Contains(paths, Mat);
            CollectionAssert.DoesNotContain(paths, OnDisk, "the folder was there before the run");
            CollectionAssert.DoesNotContain(paths, Nested, "the folder was there before the run");

            Ok("UndoRun", Undo(journal));
            Assert.IsFalse(File.Exists(Absolute(Mat)), "the material was not removed");
            Assert.IsTrue(Directory.Exists(Absolute(Nested)), "the undo removed a folder the run did not make");
        }

        [Test]
        public void UndoKeepsAFileAddedToTheFolderAfterTheRun()
        {
            RunResult created = CreateInFolderOnDisk();
            string later = Nested + "/Later.txt";
            File.WriteAllText(Absolute(later), "later");
            AssetDatabase.ImportAsset(later);

            Ok("UndoRun", Undo(JournalOf(created)));
            Assert.IsFalse(File.Exists(Absolute(Mat)), "the material was not removed");
            Assert.AreEqual("later", Text(later));
        }

        // A file where the folder should be, not imported either: Unity names the new folder "Taken 1".
        [Test]
        public void AFolderUnityRenamesFailsTheEntry()
        {
            File.WriteAllText(Absolute(Folder + "/Taken"), "a file");
            RunResult r = Run("CreateAsset", Spec(@"{'Assets': [{'Kind': 'Folder', 'Path': '" + Folder + @"/Taken'}]}"));
            Assert.AreEqual(1, r.ExitCode, string.Join("\n", r.Lines.ToArray()));
            StringAssert.Contains("instead of '" + Folder + "/Taken'", string.Join("\n", r.Lines.ToArray()));
            CollectionAssert.IsEmpty(Directories(Folder));
        }

        RunResult CreateInFolderOnDisk()
        {
            Directory.CreateDirectory(Absolute(Nested));
            return Ok("CreateAsset", Spec(@"{'Assets': [{'Kind': 'Material', 'Path': '" + Mat + @"', 'Properties': {}}]}"));
        }

        static string[] Directories(string folder)
        {
            return Directory.GetDirectories(Absolute(folder)).Select(Path.GetFileName).ToArray();
        }

        static string JournalOf(RunResult r)
        {
            string journal = r.Outputs.FirstOrDefault(o => o.Replace('\\', '/').EndsWith("/journal.json"));
            Assert.IsNotNull(journal, "the run printed no journal\n" + string.Join("\n", r.Lines.ToArray()));
            return Absolute(journal);
        }

        static string Undo(string journal)
        {
            return "-run=" + Path.GetFileName(Path.GetDirectoryName(journal)) + " -apply";
        }
    }
}
