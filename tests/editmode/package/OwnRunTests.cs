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
        const string Crate = Folder + "/Crate.prefab";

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
            foreach (string run in new[] { "EnemyStatsExport", "EditEnemyStats", "EditRigidbodyMass" })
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

        // The third example: a prefab with a Rigidbody of its own and one in a nested prefab.
        [Test]
        public void ThePrefabEditPlansWritesAndIsUndone()
        {
            CreateCrate();
            byte[] before = File.ReadAllBytes(DotAssetPaths.Absolute(Crate));
            RunResult dry = RunOn(Crate, "EditRigidbodyMass", "-multiply=3", 0);
            Assert.AreEqual(2, dry.Plan.Count, "planned changes");
            CollectionAssert.AreEqual(before, File.ReadAllBytes(DotAssetPaths.Absolute(Crate)), "the dry run wrote");
            CollectionAssert.AreEqual(new[] { 2f, 5f }, Masses());

            RunOn(Crate, "EditRigidbodyMass", "-multiply=3 -apply", 0);
            // An override read back from the text can be a rounding step off: 14.999999 on Unity 2022.3.
            Assert.That(Masses(), Is.EqualTo(new[] { 6f, 15f }).Within(0.001f));

            Run("UndoRun", "-run=last -apply", 0);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(DotAssetPaths.Absolute(Crate)));
            CollectionAssert.AreEqual(new[] { 2f, 5f }, Masses());
        }

        [Test]
        public void ThePrefabEditRefusesNoAssetAndFailsWhatIsNoPrefab()
        {
            Run("EditRigidbodyMass", "-multiply=2 -apply", 2);
            RunResult r = RunOn(Grunt, "EditRigidbodyMass", "-multiply=2 -apply", 1);
            CollectionAssert.Contains(r.FailedTargets, Grunt);
        }

        static void CreateCrate()
        {
            string wheelPath = Folder + "/Wheel.prefab";
            var wheel = new GameObject("Wheel");
            wheel.AddComponent<Rigidbody>().mass = 5f;
            GameObject wheelAsset = PrefabUtility.SaveAsPrefabAsset(wheel, wheelPath);
            UnityEngine.Object.DestroyImmediate(wheel);
            var crate = new GameObject("Crate");
            crate.AddComponent<Rigidbody>().mass = 2f;
            ((GameObject)PrefabUtility.InstantiatePrefab(wheelAsset)).transform.SetParent(crate.transform);
            PrefabUtility.SaveAsPrefabAsset(crate, Crate);
            UnityEngine.Object.DestroyImmediate(crate);
        }

        static float[] Masses()
        {
            return AssetDatabase.LoadAssetAtPath<GameObject>(Crate).GetComponentsInChildren<Rigidbody>(true)
                .Select(b => b.mass).ToArray();
        }

        // The table of stable names on the page: every class and member in it is public, with the signature it has.
        [Test]
        public void EveryStableNameIsPublic()
        {
            string package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(DotAssetCommand).Assembly).resolvedPath;
            string page = File.ReadAllText(Path.Combine(package, "Documentation~", "Own-Runs.md"));
            var rows = Regex.Matches(page, @"^\| `(\w+)` \| (`.*) \|\r?$", RegexOptions.Multiline).Cast<Match>().ToList();
            Assert.AreEqual(10, rows.Count, "rows of the stable table");
            var wrong = new List<string>();
            foreach (Match row in rows)
            {
                Type type = typeof(DotAssetCommand).Assembly.GetType("DotAsset." + row.Groups[1].Value);
                if (type == null || !type.IsPublic)
                {
                    wrong.Add(row.Groups[1].Value);
                    continue;
                }
                var real = type.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                    .Select(Signature).Where(s => s != null).ToList();
                foreach (Match shown in Regex.Matches(row.Groups[2].Value, "`([^`]+)`"))
                {
                    if (!real.Contains(shown.Groups[1].Value))
                    {
                        wrong.Add(type.Name + ": " + shown.Groups[1].Value + " (it has: " + string.Join(", ", real.ToArray()) + ")");
                    }
                }
            }
            Assert.IsEmpty(wrong, string.Join("\n", wrong.ToArray()));
        }

        // A member as the page writes it, in C#. An enum value is its name alone.
        static string Signature(MemberInfo member)
        {
            var method = member as MethodInfo;
            if (method != null)
            {
                if (method.IsSpecialName)
                {
                    return null;
                }
                return (method.IsStatic ? "static " : "") + TypeName(method.ReturnType) + " " + method.Name
                    + "(" + string.Join(", ", method.GetParameters().Select(Parameter).ToArray()) + ")";
            }
            var property = member as PropertyInfo;
            if (property != null)
            {
                return TypeName(property.PropertyType) + " " + property.Name;
            }
            var field = member as FieldInfo;
            if (field != null)
            {
                return field.DeclaringType.IsEnum ? field.Name : TypeName(field.FieldType) + " " + field.Name;
            }
            return null;
        }

        static string Parameter(ParameterInfo p)
        {
            string prefix = p.IsOut ? "out " : p.IsDefined(typeof(ParamArrayAttribute), false) ? "params " : "";
            Type type = p.ParameterType.IsByRef ? p.ParameterType.GetElementType() : p.ParameterType;
            string value = !p.HasDefaultValue ? ""
                : " = " + (p.DefaultValue == null ? "null" : p.DefaultValue.ToString().ToLowerInvariant());
            return prefix + TypeName(type) + " " + p.Name + value;
        }

        static string TypeName(Type type)
        {
            if (type.IsArray)
            {
                return TypeName(type.GetElementType()) + "[]";
            }
            if (type.IsGenericType)
            {
                return type.Name.Substring(0, type.Name.IndexOf('`')) + "<"
                    + string.Join(", ", type.GetGenericArguments().Select(TypeName).ToArray()) + ">";
            }
            if (type == typeof(void)) { return "void"; }
            if (type == typeof(bool)) { return "bool"; }
            if (type == typeof(int)) { return "int"; }
            if (type == typeof(float)) { return "float"; }
            if (type == typeof(string)) { return "string"; }
            return type.Name;
        }

        static RunResult Run(string run, string args, int code)
        {
            // A run logs its errors to the Console too. Set per run, a setting made in SetUp does not reach the test.
            LogAssert.ignoreFailingMessages = true;
            RunResult r = RunDispatcher.Run(run, new string[0], args, false);
            Assert.AreEqual(code, r.ExitCode, run + " " + args + "\n" + string.Join("\n", r.Lines.ToArray()));
            return r;
        }

        static RunResult RunOn(string asset, string run, string args, int code)
        {
            LogAssert.ignoreFailingMessages = true;
            RunResult r = RunDispatcher.Run(run, new[] { asset }, args, false);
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
