using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DotAsset.Tests
{
    // A project's own audit, which AuditAll runs with the built-in ones. It does nothing unless a test sets Mode.
    public sealed class AuditProbeCommand : DotAssetCommand
    {
        internal static string Mode;
        internal static string[] Keys;
        internal static string[] Assets;

        public override string Summary
        {
            get { return "Test run: an audit of a project"; }
        }

        public override IEnumerable<string> Arguments
        {
            get { return new[] { "scandir", "maxsize", "own", "report", "skip" }; }
        }

        public override bool TakesAssetList
        {
            get { return false; }
        }

        public override ExitCode Execute(RunContext ctx)
        {
            Keys = ctx.Args.Keys.ToArray();
            Assets = ctx.Assets.ToArray();
            if (Mode == "warn")
            {
                ctx.Log.Warn("the probe found something");
                Debug.LogError("Unity says something");
                return ExitCode.IssuesFound;
            }
            if (Mode == "throw" || Mode == "dirty")
            {
                if (Mode == "dirty")
                {
                    var red = AssetDatabase.LoadAssetAtPath<Material>("Assets/DotAssetRunTest/Red.mat");
                    red.name = "Changed";
                    EditorUtility.SetDirty(red);
                }
                throw new InvalidOperationException("the probe broke");
            }
            return ExitCode.Success;
        }
    }

    public sealed class AuditAllTests : RunFixture
    {
        const string Stray = Folder + "/Stray.mat";
        const string Normal = Folder + "/Rock_n.png";
        const string Broken = Folder + "/Broken.prefab";

        [TearDown]
        public void ResetProbe()
        {
            AuditProbeCommand.Mode = null;
        }

        // One fault each for AuditMaterial, AuditTexture, AuditMissingReference and AuditMesh, and unused assets.
        void Seed()
        {
            string green = Folder + "/Green.mat";
            Ok("CreateAsset", Spec(@"{'Assets': [{'Kind': 'Material', 'Path': '" + Stray + @"', 'Properties': {}},
                {'Kind': 'Material', 'Path': '" + green + @"', 'Properties': {}},
                {'Kind': 'Prefab', 'Path': '" + Broken + @"', 'Root': 'Broken',
                 'Components': ['MeshFilter', {'Type': 'MeshRenderer', 'Properties': {'m_Materials': ['" + green + @"']}}]}]}"));
            Ok("EditMaterial", Spec(@"{'Targets': [{'AssetPath': '" + Stray + @"', 'EnableKeywords': ['_DOTASSET_STRAY']}]}") + " -apply");
            AssetDatabase.DeleteAsset(green);
            WritePng(Normal);
        }

        static string[] Audits()
        {
            return CommandRegistry.All.Values.Where(c => c.Group == CommandGroup.Audit && c.Name != "AuditAll")
                .Select(c => c.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        }

        static string Lines(RunResult r)
        {
            return string.Join("\n", r.Lines.ToArray());
        }

        static JObject Read(string path)
        {
            return JObject.Parse(File.ReadAllText(Absolute(path)));
        }

        // The summary report is the first output.
        static JObject All(RunResult r)
        {
            Assert.IsNotEmpty(r.Outputs, Lines(r));
            JObject report = Read(r.Outputs[0]);
            Assert.AreEqual("AuditAll", (string)report["ReportType"], Lines(r));
            return report;
        }

        static JObject Entry(JObject report, string run)
        {
            JObject entry = report["Audits"].Cast<JObject>().SingleOrDefault(a => (string)a["Run"] == run);
            Assert.IsNotNull(entry, run + " is not in\n" + report);
            return entry;
        }

        // A report without what two runs may differ in.
        static string Comparable(JObject report)
        {
            var copy = (JObject)report.DeepClone();
            copy.Remove("CreatedUtc");
            copy.Remove("FixSpec");
            return copy.ToString();
        }

        [Test]
        public void ItGivesTheReportsAndTotalsOfTheSingleCalls()
        {
            Seed();
            var single = new Dictionary<string, JObject>();
            var codes = new Dictionary<string, int>();
            foreach (string run in Audits().Where(a => a != "AuditProbe"))
            {
                RunResult one = Run(run, run == "AuditMaterial" ? "-dropkeywords" : "", Folder);
                codes[run] = one.ExitCode;
                single[run] = Read(one.Outputs.Last());
            }

            RunResult r = Run("AuditAll", "-dropkeywords", Folder);
            Assert.AreEqual(3, r.ExitCode, Lines(r));
            JObject all = All(r);
            Assert.AreEqual(DotAssetVersion.Version, (string)all["ExporterVersion"]);
            Assert.AreEqual(DotAssetVersion.Format, (int)all["FormatVersion"]);
            Assert.IsNotNull(all["UnityVersion"]);
            Assert.IsNotNull(all["CreatedUtc"]);
            CollectionAssert.AreEqual(Audits(), all["Audits"].Select(a => (string)a["Run"]).ToArray(), all.ToString());
            Assert.AreEqual(single.Values.Sum(s => (int)s["IssueCount"]), (int)all["IssueCount"], all.ToString());
            foreach (var kv in single)
            {
                JObject entry = Entry(all, kv.Key);
                Assert.AreEqual(codes[kv.Key], (int)entry["ExitCode"], kv.Key);
                Assert.AreEqual((int)kv.Value["Checked"], (int)entry["Checked"], kv.Key);
                Assert.AreEqual((int)kv.Value["IssueCount"], (int)entry["IssueCount"], kv.Key);
                Assert.AreEqual(((JObject)kv.Value["Counts"]).Count > 0 ? kv.Value["Counts"].ToString() : null, entry["Counts"] == null ? null : entry["Counts"].ToString(), kv.Key);
                Assert.AreEqual((string)kv.Value["FixRun"], (string)entry["FixRun"], kv.Key);
                string report = (string)entry["Report"];
                CollectionAssert.Contains(r.Outputs, DotAssetPaths.Normalize(Absolute(report)), kv.Key);
                Assert.AreEqual(Comparable(kv.Value), Comparable(Read(report)), kv.Key);
                if (entry["FixSpec"] != null)
                {
                    Assert.AreEqual(File.ReadAllText(Absolute((string)kv.Value["FixSpec"])), File.ReadAllText(Absolute((string)entry["FixSpec"])), kv.Key);
                }
                StringAssert.Contains("I " + kv.Key + ": checked " + (int)entry["Checked"] + ", " + (int)entry["IssueCount"] + " issue(s)", Lines(r));
            }
            StringAssert.Contains("I AuditMaterial: checked 2, 1 issue(s): M5 1", Lines(r));
            Assert.AreEqual("EditMaterial", (string)Entry(all, "AuditMaterial")["FixRun"]);
            Assert.AreEqual(1, r.Lines.Count(l => l.StartsWith("I AuditTexture:", StringComparison.Ordinal)), "one line per audit\n" + Lines(r));
            Assert.AreEqual(0, r.Errors, Lines(r));
        }

        [Test]
        public void NothingFoundIsExitZero()
        {
            string clean = Folder + "/Clean";
            Ok("CreateAsset", Spec(@"{'Assets': [{'Kind': 'Folder', 'Path': '" + clean + @"'}]}"));
            RunResult r = Ok("AuditAll", "", clean);
            Assert.AreEqual(0, (int)All(r)["IssueCount"], Lines(r));
        }

        [Test]
        public void SkipLeavesAuditsOut()
        {
            RunResult r = Run("AuditAll", "-skip=AuditAudio,auditmesh", Folder);
            CollectionAssert.AreEqual(Audits().Where(a => a != "AuditAudio" && a != "AuditMesh").ToArray(),
                All(r)["Audits"].Select(a => (string)a["Run"]).ToArray(), Lines(r));
        }

        [Test]
        public void AnUnknownNameInSkipIsRefused()
        {
            foreach (string name in new[] { "AuditNope", "AuditAll", "MaterialExport" })
            {
                RunResult r = Run("AuditAll", "-skip=AuditAudio," + name, Folder);
                Assert.AreEqual(2, r.ExitCode, Lines(r));
                StringAssert.Contains("-skip: unknown " + name + ".", Lines(r));
                StringAssert.Contains("AuditTexture", Lines(r));
                Assert.IsEmpty(r.Outputs, Lines(r));
            }
        }

        [Test]
        public void AnAuditThatThrowsDoesNotStopTheOthers()
        {
            Seed();
            AuditProbeCommand.Mode = "throw";
            RunResult r = Run("AuditAll", "", Folder);
            Assert.AreEqual(1, r.ExitCode, Lines(r));
            JObject all = All(r);
            CollectionAssert.AreEqual(Audits(), all["Audits"].Select(a => (string)a["Run"]).ToArray());
            JObject probe = Entry(all, "AuditProbe");
            Assert.AreEqual(1, (int)probe["ExitCode"]);
            Assert.AreEqual("unhandled InvalidOperationException: the probe broke", (string)probe["Error"]);
            Assert.IsNull(probe["Checked"], probe.ToString());
            Assert.IsNull(probe["Report"], probe.ToString());
            // It comes after AuditProbe.
            Assert.AreEqual(3, (int)Entry(all, "AuditTexture")["ExitCode"], all.ToString());
            StringAssert.Contains("E AuditProbe: unhandled InvalidOperationException: the probe broke", Lines(r));
            StringAssert.Contains("AuditProbe:", r.Error);
        }

        [Test]
        public void ARefusedAuditStandsInTheReportAndFailsTheRun()
        {
            RunResult r = Run("AuditAll", "-maxsize=100", Folder);
            Assert.AreEqual(1, r.ExitCode, Lines(r));
            JObject texture = Entry(All(r), "AuditTexture");
            Assert.AreEqual(2, (int)texture["ExitCode"], texture.ToString());
            StringAssert.StartsWith("-maxsize must be a power of two", (string)texture["Error"]);
            Assert.AreEqual(0, (int)Entry(All(r), "AuditMaterial")["ExitCode"]);
        }

        [Test]
        public void WarningsAndErrorsOfAnAuditNameIt()
        {
            AuditProbeCommand.Mode = "warn";
            RunResult r = Run("AuditAll", "", Folder);
            Assert.AreEqual(3, r.ExitCode, Lines(r));
            StringAssert.Contains("W AuditProbe: the probe found something", Lines(r));
            StringAssert.Contains("E [Unity] AuditProbe: Unity says something", Lines(r));
            StringAssert.Contains("I AuditProbe: issues found", Lines(r));
            Assert.AreEqual(1, r.Warnings, Lines(r));
            Assert.AreEqual(1, r.Errors, Lines(r));
        }

        // As after a run of its own, what a failed one left unsaved is dropped, here before the next one reads it.
        [Test]
        public void WhatAFailedAuditLeftUnsavedIsDroppedAndNamed()
        {
            AuditProbeCommand.Mode = "dirty";
            RunResult r = Run("AuditAll", "", Folder);
            StringAssert.Contains("W AuditProbe: the failed run left unsaved changes in " + Red, Lines(r));
            Assert.IsFalse(EditorUtility.IsDirty(AssetDatabase.LoadAssetAtPath<Material>(Red)));
        }

        [Test]
        public void EachAuditGetsOnlyTheArgumentsItReads()
        {
            // -report and -skip are AuditAll's own, also for an audit that reads arguments of these names.
            RunResult r = Run("AuditAll", "-maxsize=256 -deep -buildonly -skip=AuditAudio -report=Library/DotAssetAllTest/own.json -scandir=" + Folder);
            Assert.IsTrue(r.ExitCode == 0 || r.ExitCode == 3, Lines(r));
            CollectionAssert.AreEquivalent(new[] { "maxsize", "scandir" }, AuditProbeCommand.Keys);
            JObject all = All(r);
            Assert.IsTrue((bool)Read((string)Entry(all, "AuditUnusedAsset")["Report"])["BuildOnly"], Lines(r));
            // -scandir reached the audits: only the fixture's files are checked.
            Assert.AreEqual(1, (int)Entry(all, "AuditMaterial")["Checked"], all.ToString());

            Directory.Delete(Absolute("Library/DotAssetAllTest"), true);
            Run("AuditAll", "", Folder);
            CollectionAssert.IsEmpty(AuditProbeCommand.Assets, "it takes no AssetList");
        }

        [Test]
        public void RulesBelongToSingleAudits()
        {
            RunResult r = Run("AuditAll", "-rules=T1", Folder);
            Assert.AreEqual(2, r.ExitCode, Lines(r));
            StringAssert.Contains("unknown argument -rules. AuditAll accepts: ", Lines(r));
        }

        // A new argument of a built-in audit must be added to AuditAll too.
        [Test]
        public void ItAcceptsEveryArgumentOfTheBuiltInAudits()
        {
            var read = CommandRegistry.All.Values
                .Where(c => c.Group == CommandGroup.Audit && c.Name != "AuditAll" && c.GetType().Assembly == typeof(DotAssetCommand).Assembly)
                .SelectMany(c => c.Arguments).Distinct().Where(a => a != "rules").ToList();
            CollectionAssert.AreEquivalent(read.Concat(new[] { "skip" }).ToArray(), CommandRegistry.Find("AuditAll").Arguments.ToArray());
        }

        [Test]
        public void ItReplacesItsOwnReportAndStaysOutOfTheProject()
        {
            string report = "Library/DotAssetAllTest/all.json";
            try
            {
                Run("AuditAll", "-report=" + report, Folder);
                RunResult r = Run("AuditAll", "-report=" + report, Folder);
                Assert.IsTrue(r.ExitCode == 0 || r.ExitCode == 3, Lines(r));
                Assert.AreEqual(DotAssetPaths.Normalize(Absolute(report)), r.Outputs[0]);
                RunResult inside = Run("AuditAll", "-report=" + Folder + "/all.json", Folder);
                Assert.AreEqual(2, inside.ExitCode, Lines(inside));
                Assert.IsEmpty(inside.Outputs);
            }
            finally
            {
                if (Directory.Exists(Absolute("Library/DotAssetAllTest")))
                {
                    Directory.Delete(Absolute("Library/DotAssetAllTest"), true);
                }
            }
        }

        static Dictionary<string, string> Files()
        {
            return Directory.GetFiles(Absolute(Folder), "*", SearchOption.AllDirectories)
                .ToDictionary(f => f, f => File.GetLastWriteTimeUtc(f).Ticks + " " + Convert.ToBase64String(File.ReadAllBytes(f)));
        }

        [Test]
        public void NothingInTheProjectChanges()
        {
            Seed();
            Dictionary<string, string> before = Files();
            RunResult r = Run("AuditAll", "-deep -dropkeywords", Folder);
            Assert.AreEqual(3, r.ExitCode, Lines(r));
            CollectionAssert.AreEquivalent(before, Files());
            foreach (string path in new[] { Red, Stray, Broken, Crate })
            {
                Assert.IsFalse(AssetDatabase.LoadAllAssetsAtPath(path).Any(o => o != null && EditorUtility.IsDirty(o)), path);
            }
        }
    }
}
