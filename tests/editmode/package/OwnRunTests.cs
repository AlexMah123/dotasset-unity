using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace DotAsset.Tests
{
    // The examples of Documentation~/Own-Runs.md. They compile in DotAsset.OwnRuns, an assembly like a user's own, which
    // cannot see internals. tests/test_dotasset.py holds the page and these files to the same text.
    public sealed class OwnRunTests
    {
        const string Folder = "Assets/DotAssetOwnRunTest";
        const string Grunt = Folder + "/Grunt.asset";

        [SetUp]
        public void CreateStats()
        {
            AssetDatabase.CreateFolder("Assets", "DotAssetOwnRunTest");
            AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<EnemyStats>(), Grunt);
            AssetDatabase.SaveAssetIfDirty(AssetDatabase.LoadAssetAtPath<EnemyStats>(Grunt));
        }

        [TearDown]
        public void DeleteStats()
        {
            AssetDatabase.DeleteAsset(Folder);
        }

        [Test]
        public void TheRegistryFindsThemInAnAssemblyWithoutAccessToInternals()
        {
            string[] friends = typeof(DotAssetCommand).Assembly.GetCustomAttributes<InternalsVisibleToAttribute>()
                .Select(a => a.AssemblyName).ToArray();
            foreach (string run in new[] { "EnemyStatsExport", "EditEnemyStats" })
            {
                DotAssetCommand cmd = CommandRegistry.Find(run);
                Assert.IsNotNull(cmd, run);
                string assembly = cmd.GetType().Assembly.GetName().Name;
                Assert.AreEqual("DotAsset.OwnRuns", assembly);
                CollectionAssert.DoesNotContain(friends, assembly);
            }
            Assert.AreEqual(CommandGroup.Export, CommandRegistry.Find("EnemyStatsExport").Group);
            Assert.AreEqual(CommandGroup.Edit, CommandRegistry.Find("EditEnemyStats").Group);
        }

        [Test]
        public void TheExportWritesACsvAndChangesNoAsset()
        {
            byte[] before = Bytes();
            RunResult r = Run("EnemyStatsExport", "", 0);
            string csv = File.ReadAllText(r.Outputs.Single());
            StringAssert.Contains("\"" + Grunt + "\",100", csv);
            CollectionAssert.AreEqual(before, Bytes());
        }

        [Test]
        public void TheEditPlansWritesAndIsUndone()
        {
            byte[] before = Bytes();
            RunResult dry = Run("EditEnemyStats", "-multiply=1.5", 0);
            Assert.IsTrue(dry.DryRun);
            Assert.AreEqual(150f, (float)dry.Plan.Single(p => (string)p["Target"] == Grunt)["After"]);
            CollectionAssert.AreEqual(before, Bytes(), "the dry run wrote");
            Assert.AreEqual(100f, Health());

            Run("EditEnemyStats", "-multiply=1.5 -apply", 0);
            Assert.AreEqual(150f, Health());
            CollectionAssert.AreNotEqual(before, Bytes());

            Run("UndoRun", "-run=last -apply", 0);
            CollectionAssert.AreEqual(before, Bytes());
            Assert.AreEqual(100f, Health());
        }

        [Test]
        public void AFileUnityCannotWriteFailsTheTargetAndKeepsTheOldValue()
        {
            byte[] before = Bytes();
            using (new FileStream(DotAssetPaths.Absolute(Grunt), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                RunResult r = Run("EditEnemyStats", "-multiply=2 -apply", 1);
                CollectionAssert.Contains(r.FailedTargets, Grunt);
            }
            CollectionAssert.AreEqual(before, Bytes());
            Assert.AreEqual(100f, Health());
            Assert.IsFalse(EditorUtility.IsDirty(AssetDatabase.LoadAssetAtPath<EnemyStats>(Grunt)));
        }

        [Test]
        public void ABadOrUnknownArgumentIsRefused()
        {
            Run("EditEnemyStats", "-apply", 2);
            Run("EditEnemyStats", "-multiply=much -apply", 2);
            Run("EditEnemyStats", "-multiply=2 -aply", 2);
            Assert.AreEqual(100f, Health());
        }

        // The table of stable names on the page: every class and member in it is public.
        [Test]
        public void EveryStableNameIsPublic()
        {
            string package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(DotAssetCommand).Assembly).resolvedPath;
            string page = File.ReadAllText(Path.Combine(package, "Documentation~", "Own-Runs.md"));
            var rows = Regex.Matches(page, @"^\| `(\w+)` \| (`.*) \|\r?$", RegexOptions.Multiline).Cast<Match>().ToList();
            Assert.AreEqual(8, rows.Count, "rows of the stable table");
            var missing = new List<string>();
            foreach (Match row in rows)
            {
                Type type = typeof(DotAssetCommand).Assembly.GetType("DotAsset." + row.Groups[1].Value);
                if (type == null || !type.IsPublic)
                {
                    missing.Add(row.Groups[1].Value);
                    continue;
                }
                foreach (Match name in Regex.Matches(row.Groups[2].Value, @"`(\w+)`"))
                {
                    if (type.GetMember(name.Groups[1].Value, BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static).Length == 0)
                    {
                        missing.Add(type.Name + "." + name.Groups[1].Value);
                    }
                }
            }
            Assert.IsEmpty(missing, string.Join(", ", missing.ToArray()));
        }

        static RunResult Run(string run, string args, int code)
        {
            // A run logs its errors to the Console too. Set per run, a setting made in SetUp does not reach the test.
            LogAssert.ignoreFailingMessages = true;
            RunResult r = RunDispatcher.Run(run, new string[0], args, false);
            Assert.AreEqual(code, r.ExitCode, run + " " + args + "\n" + string.Join("\n", r.Lines.ToArray()));
            return r;
        }

        static byte[] Bytes()
        {
            return File.ReadAllBytes(DotAssetPaths.Absolute(Grunt));
        }

        static float Health()
        {
            return AssetDatabase.LoadAssetAtPath<EnemyStats>(Grunt).health;
        }
    }
}
