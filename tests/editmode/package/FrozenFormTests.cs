using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // What a caller writes into a spec: every form of a value, a reference, a hierarchy path and a property path, with
    // what an export reads back after it. Against tests/frozen/forms.json. The values count here, not only the shape.
    public sealed class FrozenFormTests : RunFixture
    {
        const string Forms = Folder + "/Forms.prefab";

        [SetUp]
        public void CreateForms()
        {
            var root = new GameObject("Forms", typeof(RunTestForms), typeof(BoxCollider), typeof(BoxCollider));
            foreach (string name in new[] { "Twin", "Twin", "Odd/[Name]\\" })
            {
                new GameObject(name, typeof(SphereCollider)).transform.SetParent(root.transform);
            }
            PrefabUtility.SaveAsPrefabAsset(root, Forms);
            Object.DestroyImmediate(root);
        }

        static JToken Parse(string json)
        {
            using (var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None })
            {
                return JToken.ReadFrom(reader);
            }
        }

        // The field's value as PrefabExport prints it.
        static string Read(string field, string args = "-full")
        {
            JToken component = Component(Export("PrefabExport", Forms, args), "Forms", "RunTestForms");
            JToken value = component["Properties"][field];
            return value == null ? "at its default" : Plain(value).ToString(Formatting.None);
        }

        // Without what is not promised: the order of keys and the last digits of a computed float.
        static JToken Plain(JToken token)
        {
            var obj = token as JObject;
            if (obj != null)
            {
                return new JObject(obj.Properties().OrderBy(p => p.Name, System.StringComparer.Ordinal).Select(p => new JProperty(p.Name, Plain(p.Value))));
            }
            if (token is JArray)
            {
                return new JArray(token.Select(Plain));
            }
            return token.Type == JTokenType.Float ? new JValue(System.Math.Round((double)token, 5) + 0.0) : token;
        }

        // Sets keys on the component. What the field reads after it, or the run's error.
        string Write(string field, string set)
        {
            RunResult r = Run("EditPrefab", Spec("{'Targets': [{'AssetPath': '" + Forms + "', 'Ops': [{'Op': 'Set', 'Path': 'Forms', 'Component': 'RunTestForms', "
                + set + "}]}]}") + " -apply");
            return r.ExitCode == 0 ? Read(field) : "refused";
        }

        // Each case is a field and a value for it.
        void Check(string group, params string[] cases)
        {
            string guid = AssetDatabase.AssetPathToGUID(Red);
            var found = new Dictionary<string, string>();
            for (int i = 0; i < cases.Length; i += 2)
            {
                string value = cases[i + 1];
                // The number beside it makes sure that the prefab is saved, the case is about the form alone.
                found[cases[i] + " " + value.Replace('\'', '"')] = Write(cases[i], "'Properties': {'beside': " + i + ", '" + cases[i] + "': " + value.Replace("<guid>", guid) + "}");
            }
            Check(group, found);
        }

        static void Check(string group, Dictionary<string, string> found)
        {
            Frozen.Check("forms", new Dictionary<string, Dictionary<string, string>> { { group, found } });
        }

        [Test]
        public void Values()
        {
            Check("Values",
                "whole", "3", "whole", "true",
                "big", "18446744073709551615", "big", "'9007199254740993'", "big", "9007199254740992",
                "number", "0.1", "number", "'NaN'", "number", "'Infinity'", "number", "'-Infinity'",
                "precise", "0.1",
                "flag", "true", "flag", "'false'", "flag", "1",
                "text", "'a'", "text", "null",
                "letter", "'A'", "letter", "66",
                "anchor", "'LowerRight'", "anchor", "'Lower Left'", "anchor", "4",
                "flags", "'Fire|Air'", "flags", "'Fire, Water'", "flags", "'Water'", "flags", "5",
                "mask", "5", "mask", "['Default', 'Water']", "mask", "'Water'", "mask", "'Everything'", "mask", "'Nothing'",
                "tint", "[1, 0.5, 0, 1]", "tint", "'#FF0000'", "tint", "'#00FF0000'",
                "two", "[1, 2]", "three", "[1, 2, 3]", "four", "[1, 2, 3, 4]", "rect", "[1, 2, 3, 4]",
                "turn", "[0, 1, 0, 0]", "turn", "[0, 180, 0]",
                "bounds", "{'Center': [1, 2, 3], 'Extents': [1, 1, 1]}",
                "twoInt", "[1, 2]", "threeInt", "[1, 2, 3]", "rectInt", "[1, 2, 3, 4]",
                "boundsInt", "{'Position': [1, 2, 3], 'Size': [1, 1, 1]}",
                "hash", "'0123456789abcdef0123456789abcdef'",
                "curve", "{'Keys': [{'Time': 0, 'Value': 1, 'In': 0, 'Out': 2}], 'PreWrap': 'Loop', 'PostWrap': 'PingPong'}",
                "curve", "{'Keys': [{'Time': 0, 'Value': 1, 'InTangent': 0, 'OutTangent': 2}]}",
                "curve", "{'Keys': [{'Time': 0, 'Value': 1, 'InMode': 'ClampedAuto', 'OutMode': 'ClampedAuto'}, {'Time': 1, 'Value': 3, 'InMode': 'Linear', 'OutMode': 'Constant', 'Broken': true}]}",
                "curve", "{'Keys': [{'Time': 0, 'Value': 1, 'WeightedMode': 'Both', 'InWeight': 0.25, 'OutWeight': 0.5}]}",
                "gradient", "{'Mode': 'Fixed', 'Colors': [[0, 1, 0, 0], [1, 0, 0, 1]], 'Alphas': [[0, 1], [1, 0]]}",
                "gradient", "{'ColorSpace': 'Linear', 'Colors': [[0, 1, 0, 0], [1, 0, 0, 1]], 'Alphas': [[0, 1], [1, 0]]}",
                "data", "{'b': 'x'}", "data", "{'inner': {'a': 2}}",
                "list", "[1, 2, 3]",
                "effect", "{'$type': 'DotAsset.Tests.Runtime DotAsset.Tests.RunTestBurn', 'x': 1}",
                "effect", "{'x': 2}", "effect", "{'$type': 'RunTestFreeze', 'label': 'cold'}", "effect", "null");
        }

        [Test]
        public void References()
        {
            Check("References",
                "any", "'" + Red + "'", "any", "null",
                "any", "{'Asset': '" + Red + "'}", "any", "{'Guid': '<guid>'}",
                "mesh", "{'Asset': 'Library/unity default resources', 'Sub': 'Cube', 'Type': 'Mesh'}",
                "any", "{'Asset': '" + Crate + "', 'Object': 'Crate/Mesh'}",
                "any", "{'Asset': '" + Crate + "', 'Object': 'Crate/Mesh', 'Component': 'Transform'}",
                "body", "'" + Crate + "'",
                "any", "{'Object': 'Forms'}",
                "body", "{'Object': 'Forms', 'Component': 'BoxCollider'}",
                "body", "{'Object': 'Forms', 'Component': 'BoxCollider', 'Index': 1}",
                "body", "{'Object': 'Forms', 'Component': 'UnityEngine.BoxCollider'}",
                "body", "{'Object': 'Forms/Twin[0]', 'Component': 'Collider'}",
                "any", "{'Object': 'Forms', 'Component': '" + ScriptPath<RunTestForms>() + "'}",
                "place", "{'Object': 'Forms/Twin[1]'}");
        }

        [Test]
        public void HierarchyPaths()
        {
            var found = new Dictionary<string, string>();
            string[] paths = Export("PrefabExport", Forms)["Hierarchy"].Select(n => (string)n["Path"]).ToArray();
            found["exported"] = string.Join(" ", paths);
            // Each exported path picks its own object in a spec.
            foreach (string path in paths)
            {
                found["written " + path] = Write("any", "'Properties': {'any': {'Object': " + JsonConvert.ToString(path) + "}}");
            }
            Check("Hierarchy paths", found);
        }

        [Test]
        public void PropertyPaths()
        {
            var found = new Dictionary<string, string>();
            foreach (var c in new[]
            {
                new[] { "list", "'Properties': {'list': [1, 2, 3]}" },
                new[] { "list", "'Properties': {'list[1]': 7}" },
                new[] { "list", "'Properties': {'list.Array.data[2]': 8}" },
                new[] { "data", "'Properties': {'data.inner.a': 4}" },
                new[] { "list", "'ArrayOps': [{'Property': 'list', 'Append': 9}]" },
                new[] { "list", "'ArrayOps': [{'Property': 'list', 'Insert': 0, 'Value': 5}]" },
                new[] { "list", "'ArrayOps': [{'Property': 'list', 'Remove': 1}]" },
                new[] { "m_Enabled", "'Properties': {'enabled': false}" },
            })
            {
                found[c[1].Replace('\'', '"')] = Write(c[0], c[1]);
            }
            Check("Property paths", found);
        }

        // Forms an export prints and no spec takes.
        [Test]
        public void ExportOnly()
        {
            var found = new Dictionary<string, string>();
            Write("list", "'Properties': {'list': [1, 2, 3], 'text': 'abcdef'}");
            found["-maxarray=1"] = Read("list", "-maxarray=1");
            found["-maxstring=2"] = Read("text", "-maxstring=2");
            string green = Folder + "/Green.mat";
            AssetDatabase.CopyAsset(Red, green);
            Write("material", "'Properties': {'material': '" + green + "'}");
            AssetDatabase.DeleteAsset(green);
            found["a deleted asset"] = Read("material");
            // A plan reads only so deep.
            Write("data", "'Properties': {'data.inner.a': 4}");
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(Forms);
            var data = new SerializedObject(prefab.GetComponent("RunTestForms")).FindProperty("data");
            found["deeper than a read goes"] = ValueCodec.Read(data, new ReadOptions { MaxDepth = 0 }).ToString(Formatting.None);
            var stray = new GameObject("Stray");
            found["an object outside the export"] = ObjectRefs.Write(stray.transform, null).ToString(Formatting.None);
            Object.DestroyImmediate(stray);
            Check("Export only", found);
        }

        // What a script finds in Lines and in Error.
        [Test]
        public void LogLines()
        {
            const string gone = Folder + "/Gone.prefab";
            RunResult r = Run("EditPrefab", Spec("{'Targets': [{'AssetPath': '" + gone + "', 'Ops': []}]}") + " -apply");
            var found = new Dictionary<string, string>();
            string failed = r.Lines.Single(l => l.Contains(" failed for "));
            found["failure line"] = failed.Substring(0, failed.IndexOf("Reason: ") + "Reason: ".Length).Replace(gone, "<target>");
            found["Error of a failed run"] = r.Error.Substring(0, r.Error.IndexOf(gone) + gone.Length).Replace(gone, "<target>") + ". <reason>";
            RunResult export = Ok("MaterialExport", "", Red);
            found["output line"] = export.Lines.Single(l => l.Contains("output: ")).Substring(0, "I output: ".Length) + "<path>";
            var log = new RunLog("FrozenFormTests", false);
            log.Info("info");
            log.Warn("warning");
            log.Error("error");
            found["levels"] = string.Join(", ", log.Lines.ToArray());
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            Check("Log lines", found);
        }
    }
}
