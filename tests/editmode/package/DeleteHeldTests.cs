using System.IO;
using NUnit.Framework;
using UnityEditor;

namespace DotAsset.Tests
{
    // Unity deletes the asset, logs a warning about the .meta another program holds and returns true. The run said that
    // everything was deleted.
    public sealed class DeleteHeldTests : RunFixture
    {
        const string Sub = Folder + "/Sub";
        const string Inner = Sub + "/Inner.mat";

        [SetUp]
        public void AFolder()
        {
            AssetDatabase.CreateFolder(Folder, "Sub");
            AssetDatabase.CopyAsset(Red, Inner);
            // Nobody lets go of the file here.
            DotAssetPaths.Tries = 2;
        }

        [TearDown]
        public void Leave()
        {
            DotAssetPaths.Tries = 40;
        }

        static string Lines(RunResult r)
        {
            return string.Join("\n", r.Lines.ToArray());
        }

        [Test]
        public void ADeleteThatLeavesTheMetaFails([Values(Inner, Sub)] string target, [Values("-permanent ", "")] string how)
        {
            string guid = AssetDatabase.AssetPathToGUID(Inner);
            RunResult r;
            AssetDatabase.ReleaseCachedFileHandles();
            using (new FileStream(Absolute(Inner) + ".meta", FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                r = Run("DeleteAsset", how + "-apply -scandir=" + Folder, target);
            }
            Assert.AreEqual(1, r.ExitCode, Lines(r));
            CollectionAssert.AreEqual(new[] { target }, r.FailedTargets, Lines(r));
            // Migrate is atomic: the asset is back, with its GUID.
            Assert.IsTrue(File.Exists(Absolute(Inner)), Lines(r));
            StringAssert.DoesNotContain("could not roll back", Lines(r));
            Assert.AreEqual(guid, AssetDatabase.AssetPathToGUID(Inner));

            // Let go, the same run works.
            Ok("DeleteAsset", how + "-apply -scandir=" + Folder, target);
            Assert.IsFalse(File.Exists(Absolute(Inner)) || File.Exists(Absolute(Inner) + ".meta"));
        }
    }
}
