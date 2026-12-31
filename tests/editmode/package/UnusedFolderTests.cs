using NUnit.Framework;

namespace DotAsset.Tests
{
    // AuditUnusedAsset takes its folders in -scandir. A folder given after the run name is refused with that name.
    public sealed class UnusedFolderTests : RunFixture
    {
        [Test]
        public void AFolderAfterTheRunNameIsRefusedByNamingScandir()
        {
            RunResult r = Run("AuditUnusedAsset", "", Folder);
            string lines = string.Join("\n", r.Lines.ToArray());
            Assert.AreEqual(2, r.ExitCode, lines);
            StringAssert.Contains("-scandir=Assets/Art", lines);
        }
    }
}
