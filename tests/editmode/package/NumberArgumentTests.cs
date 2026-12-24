using System.Globalization;
using System.IO;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEngine.TestTools;

namespace DotAsset.Tests
{
    // FL-9: a number argument of an own run that is no number ends the run and names the argument.
    public sealed class NumberArgumentTests
    {
        const string Folder = "Assets/DotAssetNumberTest";
        const string Probe = Folder + "/probe.txt";
        CultureInfo culture;

        [SetUp]
        public void SetUp()
        {
            culture = Thread.CurrentThread.CurrentCulture;
            AssetDatabase.CreateFolder("Assets", "DotAssetNumberTest");
            File.WriteAllText(DotAssetPaths.Absolute(Probe), "before");
            AssetDatabase.ImportAsset(Probe);
        }

        [TearDown]
        public void TearDown()
        {
            Thread.CurrentThread.CurrentCulture = culture;
            AssetDatabase.DeleteAsset(Folder);
        }

        [TestCase("-number=1,5", "-number=1,5")]
        [TestCase("-number=much", "-number=much")]
        [TestCase("-number=", "-number=")]
        [TestCase("-whole=1.5", "-whole=1.5")]
        [TestCase("-whole=1e3", "-whole=1e3")]
        public void NoNumberBeforeAWriteIsRefused(string arg, string named)
        {
            foreach (string apply in new[] { "", " -apply" })
            {
                RunResult r = Run(arg + apply);
                Assert.AreEqual(2, r.ExitCode, string.Join("\n", r.Lines.ToArray()));
                StringAssert.Contains(named, r.Error);
                Assert.AreEqual("before", File.ReadAllText(DotAssetPaths.Absolute(Probe)));
            }
        }

        [TestCase("-number=1,5")]
        [TestCase("-whole=1,5")]
        public void NoNumberAfterAWriteFailsAndKeepsTheJournal(string arg)
        {
            RunResult r = Run(arg + " -late -apply");
            string lines = string.Join("\n", r.Lines.ToArray());
            Assert.AreEqual(1, r.ExitCode, lines);
            StringAssert.Contains(arg, r.Error);
            StringAssert.Contains("undo with: UndoRun", lines);
            Assert.AreEqual(0, RunDispatcher.Run("UndoRun", new string[0], "-run=last -apply", false).ExitCode);
            Assert.AreEqual("before", File.ReadAllText(DotAssetPaths.Absolute(Probe)));
        }

        [Test]
        public void ADryRunThatWouldWriteLaterIsRefused()
        {
            Assert.AreEqual(2, Run("-number=1,5 -late").ExitCode);
        }

        [TestCase("-number=1.5 -whole=-3", "read -3 1.5")]
        [TestCase("", "read 7 2.5")]
        [TestCase("-number -whole", "read 7 2.5")]
        public void NumbersAndMissingValuesStillRead(string args, string read)
        {
            Thread.CurrentThread.CurrentCulture = new CultureInfo("de-DE");
            RunResult r = Run(args);
            Assert.AreEqual(0, r.ExitCode, string.Join("\n", r.Lines.ToArray()));
            CollectionAssert.Contains(r.Lines, "I " + read);
        }

        static RunResult Run(string args)
        {
            LogAssert.ignoreFailingMessages = true;
            return RunDispatcher.Run("EditNumberProbe", new[] { Probe }, args, false);
        }
    }
}
