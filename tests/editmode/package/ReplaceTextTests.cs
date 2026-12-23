using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using NUnit.Framework;

namespace DotAsset.Tests
{
    // A virus scanner or a sync client has a file open for a moment, the write waits for it.
    public sealed class ReplaceTextTests
    {
        string dir;
        string file;

        [SetUp]
        public void SetUp()
        {
            dir = Path.Combine(Path.GetTempPath(), "DotAssetReplace" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            file = Path.Combine(dir, "journal.json");
            File.WriteAllText(file, "old");
        }

        [TearDown]
        public void TearDown()
        {
            File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(dir, true);
        }

        // Readable, but without FileShare.Delete it cannot be replaced.
        FileStream Hold()
        {
            return new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        }

        [Test]
        public void AHeldFileIsWrittenOnceItIsReleased()
        {
            FileStream held = Hold();
            var release = new Thread(() =>
            {
                Thread.Sleep(300);
                held.Dispose();
            });
            release.Start();
            try
            {
                DotAssetPaths.ReplaceText(file, "new");
            }
            finally
            {
                release.Join();
            }
            Assert.AreEqual("new", File.ReadAllText(file));
            Assert.IsFalse(File.Exists(file + ".tmp"), "a .tmp file is left");
        }

        [Test]
        public void AFileHeldForGoodStillFails()
        {
            IOException error;
            using (Hold())
            {
                error = Assert.Throws<IOException>(() => DotAssetPaths.ReplaceText(file, "new"));
            }
            StringAssert.StartsWith("could not write " + file + ", another program holds it: ", error.Message);
            Assert.AreEqual("old", File.ReadAllText(file));
            Assert.IsFalse(File.Exists(file + ".tmp"), "a .tmp file is left");
        }

        [Test]
        public void AReadOnlyFileFailsAtOnce()
        {
            File.SetAttributes(file, FileAttributes.ReadOnly);
            var clock = Stopwatch.StartNew();
            Exception error = Assert.Catch(() => DotAssetPaths.ReplaceText(file, "new"));
            Assert.Less(clock.ElapsedMilliseconds, 1000, "a read-only file was retried");
            StringAssert.DoesNotContain("another program", error.Message);
            Assert.AreEqual("old", File.ReadAllText(file));
        }

        // safe-2: no program holds a file that is not there.
        [Test]
        public void AMissingFileFailsAtOnceAndUnchanged()
        {
            var clock = Stopwatch.StartNew();
            var noFile = Assert.Throws<FileNotFoundException>(() => DotAssetPaths.RetryWhileHeld(() => { throw new FileNotFoundException("gone"); }, file));
            var noFolder = Assert.Throws<DirectoryNotFoundException>(() => DotAssetPaths.RetryWhileHeld(() => { throw new DirectoryNotFoundException("no folder"); }, file));
            Assert.Less(clock.ElapsedMilliseconds, 1000, "a missing file was retried");
            Assert.AreEqual("gone", noFile.Message);
            Assert.AreEqual("no folder", noFolder.Message);
        }
    }
}
