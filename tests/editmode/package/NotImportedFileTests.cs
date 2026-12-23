using System.IO;
using NUnit.Framework;
using UnityEditor;

namespace DotAsset.Tests
{
    // A file on disk that Unity has not imported is still a file: CreateAsset skips its path, MoveAsset and
    // DuplicateAsset refuse it as a destination, and its bytes stay.
    public sealed class NotImportedFileTests : RunFixture
    {
        const string Sub = Folder + "/Waiting";
        const string Bytes = "keep me";

        [TestCase("Material", "mat", false)]
        [TestCase("Material", "mat", true)]
        [TestCase("Prefab", "prefab", false)]
        [TestCase("Prefab", "prefab", true)]
        [TestCase("Scene", "unity", false)]
        [TestCase("Scene", "unity", true)]
        public void CreateAssetLeavesTheFile(string kind, string extension, bool folderImported)
        {
            string path = Write("Mine." + extension, folderImported);
            string extra = kind == "Prefab" ? ", 'Root': 'Mine'" : "";

            RunResult r = Run("CreateAsset", Spec("{'Assets': [{'Kind': '" + kind + "', 'Path': '" + path + "'" + extra + "}]}"));

            string lines = Lines(r);
            Assert.AreEqual(Bytes, Text(path), "overwritten, " + lines);
            Assert.AreEqual(0, r.ExitCode, lines);
            StringAssert.Contains("has not imported", lines);
            StringAssert.Contains("already existed 1", lines);
        }

        [TestCase("DuplicateAsset", false, false)]
        [TestCase("DuplicateAsset", false, true)]
        [TestCase("DuplicateAsset", true, false)]
        [TestCase("DuplicateAsset", true, true)]
        [TestCase("MoveAsset", false, false)]
        [TestCase("MoveAsset", false, true)]
        [TestCase("MoveAsset", true, false)]
        [TestCase("MoveAsset", true, true)]
        public void AFileAtTheDestinationFailsTheTarget(string run, bool folderImported, bool apply)
        {
            string path = Write("Mine.mat", folderImported);

            RunResult r = Run(run, "-from=" + Red + " -to=" + path + (apply ? " -apply" : ""));

            Assert.AreEqual(Bytes, Text(path), "overwritten, " + Lines(r));
            Refused(r, path);
            Assert.IsTrue(File.Exists(Absolute(Red)), "the source is gone");
        }

        // A folder onto a folder Unity has not imported, holding a file of the same name as one in the source.
        [TestCase("DuplicateAsset", false)]
        [TestCase("DuplicateAsset", true)]
        [TestCase("MoveAsset", false)]
        [TestCase("MoveAsset", true)]
        public void AFolderAtTheDestinationFailsTheTarget(string run, bool apply)
        {
            string source = Folder + "/Source";
            AssetDatabase.CreateFolder(Folder, "Source");
            AssetDatabase.CopyAsset(Red, source + "/Mine.mat");
            string path = Write("Mine.mat", false);

            RunResult r = Run(run, "-from=" + source + " -to=" + Sub + (apply ? " -apply" : ""));

            Assert.AreEqual(Bytes, Text(path), "overwritten, " + Lines(r));
            Refused(r, Sub);
            Assert.IsTrue(File.Exists(Absolute(source + "/Mine.mat")), "the source is gone");
            Assert.IsFalse(Directory.Exists(Absolute(Sub + " 1")), "a numbered folder was made");
        }

        static string Lines(RunResult r)
        {
            return "exit " + r.ExitCode + "\n" + string.Join("\n", r.Lines.ToArray());
        }

        static void Refused(RunResult r, string destination)
        {
            string lines = Lines(r);
            Assert.AreEqual(1, r.ExitCode, lines);
            StringAssert.Contains(destination + " is on disk but Unity has not imported it", lines);
        }

        // Written behind Unity's back, in a folder it knows or one it does not.
        static string Write(string name, bool folderImported)
        {
            if (folderImported)
            {
                AssetDatabase.CreateFolder(Folder, "Waiting");
            }
            else
            {
                Directory.CreateDirectory(Absolute(Sub));
            }
            File.WriteAllText(Absolute(Sub + "/" + name), Bytes);
            return Sub + "/" + name;
        }
    }
}
