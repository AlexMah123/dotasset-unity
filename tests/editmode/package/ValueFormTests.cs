using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // Large numbers, curves and gradients in a prefab: what PrefabExport prints, EditPrefab writes back as it was.
    // The saved YAML decides, a value both sides leave out would not show in the export.
    public sealed class ValueFormTests : RunFixture
    {
        const string Forms = Folder + "/Forms.prefab";

        static void NewForms(System.Action<RunTestForms> fill)
        {
            var root = new GameObject("Forms", typeof(RunTestForms));
            fill(root.GetComponent<RunTestForms>());
            PrefabUtility.SaveAsPrefabAsset(root, Forms);
            Object.DestroyImmediate(root);
        }

        static RunTestForms Saved
        {
            get { return AssetDatabase.LoadAssetAtPath<GameObject>(Forms).GetComponent<RunTestForms>(); }
        }

        static JToken Read(string field)
        {
            return Component(Export("PrefabExport", Forms, "-full"), "Forms", "RunTestForms")["Properties"][field];
        }

        RunResult Set(string field, string value, string args = " -apply")
        {
            return Run("EditPrefab", Spec("{'Targets': [{'AssetPath': '" + Forms + "', 'Ops': [{'Op': 'Set', 'Path': 'Forms', 'Component': 'RunTestForms', 'Properties': {'"
                + field + "': " + value + "}}]}]}") + args);
        }

        static string Lines(RunResult r)
        {
            return string.Join("\n", r.Lines.ToArray());
        }

        void Write(string field, string value)
        {
            RunResult r = Set(field, value);
            Assert.AreEqual(0, r.ExitCode, Lines(r));
        }

        // The run fails, saves nothing and names each part of the reason.
        void Refused(string field, string value, params string[] reason)
        {
            string before = Text(Forms);
            RunResult r = Set(field, value);
            Assert.AreEqual(1, r.ExitCode, field + " took " + value + "\n" + Lines(r));
            foreach (string part in reason)
            {
                StringAssert.Contains(part, r.Error);
            }
            Assert.AreEqual(before, Text(Forms));
        }

        // Exports the field, writes another value over it, writes the exported one back: the file is as it was.
        void ComesBack(string field, string other)
        {
            string before = Text(Forms);
            string exported = Read(field).ToString(Formatting.None);
            Write(field, other);
            Assert.AreNotEqual(before, Text(Forms), "the other value was not saved");
            Write(field, exported);
            Assert.AreEqual(before, Text(Forms), exported);
            StringAssert.Contains("already there", Lines(Set(field, exported)));
        }

        // FL-1

        [Test]
        public void ALargeNumberComesBack()
        {
            NewForms(f => f.big = 9007199254740995);
            ComesBack("big", "1");
            Assert.AreEqual(JTokenType.String, Read("big").Type, "JavaScript and many other readers round it as a number");
        }
    }
}
