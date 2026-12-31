using NUnit.Framework;

namespace DotAsset.Tests
{
    // An AssetList is split at commas only. Two paths joined by ';' read as one path nothing is at, and the error has
    // to name the comma.
    public sealed class ListSeparatorTests : RunFixture
    {
        [TestCase("DeleteAsset", ";")]
        [TestCase("DeleteAsset", " ")]
        [TestCase("DeleteAsset", "|")]
        [TestCase("MaterialExport", "|")]
        [TestCase("MaterialExport", ";")]
        [TestCase("ResaveAsset", ";")]
        public void APathThatIsSeveralNamesTheComma(string run, string separator)
        {
            RunResult r = Run(run, "", Red + separator + Crate);
            string lines = string.Join("\n", r.Lines.ToArray());
            Assert.AreNotEqual(0, r.ExitCode, lines);
            StringAssert.Contains("separated by a comma", lines);
        }

        [TestCase("DeleteAsset")]
        [TestCase("MaterialExport")]
        public void OnePathNothingIsAtSaysNothingAboutCommas(string run)
        {
            RunResult r = Run(run, "", Folder + "/Not There.mat");
            string lines = string.Join("\n", r.Lines.ToArray());
            Assert.AreNotEqual(0, r.ExitCode, lines);
            StringAssert.DoesNotContain("comma", lines);
        }
    }
}
