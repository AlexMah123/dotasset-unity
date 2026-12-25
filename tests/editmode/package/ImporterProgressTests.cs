using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace DotAsset.Tests
{
    // A headless run logs "progress done/total", which an agent reads as how far it is.
    public sealed class ImporterProgressTests : RunFixture
    {
        [Test]
        public void ProgressCountsFilesAgainstAllFiles()
        {
            string[] paths = { Folder + "/A.png", Folder + "/B.png", Folder + "/C.png", Folder + "/D.png" };
            foreach (string path in paths)
            {
                WritePng(path);
            }
            // The first has nothing to change and the second is missing, both were looked at all the same.
            RunResult r = Run("EditImporter", Spec("{'Targets': [{'AssetPaths': ['" + Folder + "/Gone.png', '" + string.Join("', '", paths)
                + "'], 'Texture': {'Mipmaps': false}}, {'AssetPath': '" + paths[0] + "', 'Texture': {'ReadWrite': true}}]}"));
            var lines = r.Lines.Select(l => Regex.Match(l, @"progress (\d+)/(\d+)")).Where(m => m.Success).ToList();
            string shown = string.Join(", ", lines.Select(m => m.Value).ToArray()) + "\n" + string.Join("\n", r.Lines.ToArray());
            Assert.IsNotEmpty(lines, shown);
            int last = 0;
            foreach (Match line in lines)
            {
                int done = int.Parse(line.Groups[1].Value);
                int total = int.Parse(line.Groups[2].Value);
                Assert.LessOrEqual(done, total, shown);
                Assert.GreaterOrEqual(done, last, shown);
                last = done;
            }
        }
    }
}
