using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace DotAsset.Tests
{
    // AuditUnusedAsset takes assets and folders after its name, as the other audits do: they are what is listed, the
    // roots come from the whole project.
    public sealed class UnusedFolderTests : RunFixture
    {
        const string Sub = Folder + "/Sub";
        const string Used = Sub + "/Used.mat";
        const string Unused = Sub + "/Unused.mat";
        const string Outside = Folder + "/Outside.mat";

        // Used.mat is used by a prefab outside Sub that the scene holds.
        void Seed()
        {
            Ok("CreateAsset", Spec(@"{'Assets': [{'Kind': 'Folder', 'Path': '" + Sub + @"'},
                {'Kind': 'Material', 'Path': '" + Used + @"', 'Properties': {}},
                {'Kind': 'Material', 'Path': '" + Unused + @"', 'Properties': {}},
                {'Kind': 'Material', 'Path': '" + Outside + @"', 'Properties': {}}]}"));
            Ok("EditPrefab", Spec(@"{'Targets': [{'AssetPath': '" + Crate + @"', 'Ops': [{'Op': 'Set', 'Path': 'Crate/Mesh',
                'Component': 'MeshRenderer', 'Properties': {'m_Materials': ['" + Used + @"']}}]}]}") + " -apply");
        }

        static string[] Listed(JObject report)
        {
            return report["Issues"].Select(i => (string)i["Asset"]).ToArray();
        }

        [Test]
        public void AFolderAfterTheRunNameIsWhatIsListed()
        {
            Seed();
            JObject report = Report("AuditUnusedAsset", 3, "", Sub);
            CollectionAssert.AreEqual(new[] { Unused }, Listed(report), report.ToString());
            Assert.AreEqual(2, (int)report["Checked"], report.ToString());
            CollectionAssert.AreEqual(Listed(Report("AuditUnusedAsset", 3, "-scandir=" + Sub)), Listed(report));
            // The named ones win over -scandir, as in the other audits.
            CollectionAssert.AreEqual(new[] { Unused }, Listed(Report("AuditUnusedAsset", 3, "-scandir=" + Folder, Sub)));
        }

        [Test]
        public void ASingleAssetSaysWhetherItIsUnused()
        {
            Seed();
            JObject report = Report("AuditUnusedAsset", 3, "", Unused);
            CollectionAssert.AreEqual(new[] { Unused }, Listed(report), report.ToString());
            Assert.AreEqual(1, (int)report["Checked"], report.ToString());
            report = Report("AuditUnusedAsset", 0, "", Used);
            Assert.AreEqual(1, (int)report["Checked"], report.ToString());
        }

        // Code is used by name, so "0 issues" alone would read as "it is used".
        [Test]
        public void ANamedScriptIsSaidToBeNeverListed()
        {
            RunResult r = Run("AuditUnusedAsset", "", ScriptPath<RunTestEvents>());
            string lines = string.Join("\n", r.Lines.ToArray());
            Assert.AreEqual(0, r.ExitCode, lines);
            StringAssert.Contains("W " + ScriptPath<RunTestEvents>() + " is never listed", lines);
        }

        [Test]
        public void APathThatIsNotThereFailsTheRun()
        {
            RunResult r = Run("AuditUnusedAsset", "", Folder + "/Nope.mat");
            Assert.AreEqual(1, r.ExitCode, string.Join("\n", r.Lines.ToArray()));
        }

        // A run that still refuses a list and takes -scandir names it.
        [Test]
        public void ARunThatTakesNoListButScandirNamesIt()
        {
            RunResult r = Run("EditScandirProbe", "", Folder);
            string lines = string.Join("\n", r.Lines.ToArray());
            Assert.AreEqual(2, r.ExitCode, lines);
            StringAssert.Contains("-scandir=Assets/Art", lines);
        }
    }

    // A run of a project that takes its folders in -scandir alone.
    public sealed class EditScandirProbeCommand : DotAssetCommand
    {
        public override string Summary
        {
            get { return "Test run: takes no AssetList"; }
        }

        public override System.Collections.Generic.IEnumerable<string> Arguments
        {
            get { return new[] { "scandir" }; }
        }

        public override bool TakesAssetList
        {
            get { return false; }
        }

        public override ExitCode Execute(RunContext ctx)
        {
            return ExitCode.Success;
        }
    }
}
