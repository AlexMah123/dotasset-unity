using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;

namespace DotAsset.Tests
{
    // The dry run of EditAnimatorController names what each op is about, and the old and new value of what it changes.
    public sealed class AnimatorPlanTests : RunFixture
    {
        static string[] Ops()
        {
            FieldInfo names = typeof(EditAnimatorControllerCommand).GetField("OpNames", BindingFlags.NonPublic | BindingFlags.Static);
            return (string[])names.GetValue(null);
        }

        // Per op: what to set up first, the op, and the plan it has to give.
        static string[] Case(string op, out string setup)
        {
            setup = null;
            switch (op)
            {
                case "AddParameter":
                    return new[] { "{'Op': 'AddParameter', 'Name': 'Power', 'Type': 'Int', 'Default': 3}",
                        "op: added parameter Power (Int)", "Power Default: 0 -> 3" };
                case "SetParameter":
                    return new[] { "{'Op': 'SetParameter', 'Name': 'Open', 'Default': true}", "Open Default: false -> true" };
                case "RenameParameter":
                    return new[] { "{'Op': 'RenameParameter', 'Name': 'Open', 'NewName': 'IsOpen'}",
                        "op: renamed parameter Open to IsOpen, 1 use(s) updated" };
                case "RemoveParameter":
                    setup = "{'Op': 'AddParameter', 'Name': 'Power', 'Type': 'Int'}";
                    return new[] { "{'Op': 'RemoveParameter', 'Name': 'Power'}", "op: removed parameter Power" };
                case "AddLayer":
                    return new[] { "{'Op': 'AddLayer', 'Name': 'Upper', 'Weight': 0.5}", "op: added layer Upper", "Upper Weight: 0.0 -> 0.5" };
                case "SetLayer":
                    return new[] { "{'Op': 'SetLayer', 'Layer': 'Base Layer', 'NewName': 'Body', 'Blending': 'Additive'}",
                        "op: renamed layer Base Layer to Body", "Base Layer Blending: \"Override\" -> \"Additive\"" };
                case "RemoveLayer":
                    setup = "{'Op': 'AddLayer', 'Name': 'Upper'}";
                    return new[] { "{'Op': 'RemoveLayer', 'Layer': 'Upper'}", "op: removed layer Upper" };
                case "AddStateMachine":
                    return new[] { "{'Op': 'AddStateMachine', 'Path': 'Air'}", "op: added sub-state machine Base Layer/Air" };
                case "AddState":
                    return new[] { "{'Op': 'AddState', 'Path': 'Ajar', 'Speed': 2, 'Default': true}",
                        "op: added state Base Layer/Ajar", "Base Layer/Ajar Speed: 1.0 -> 2.0",
                        "Base Layer DefaultState: \"Closed\" -> \"Ajar\"" };
                case "SetState":
                    return new[] { "{'Op': 'SetState', 'State': 'Closed', 'Speed': 2}", "Base Layer/Closed Speed: 1.0 -> 2.0" };
                case "RemoveState":
                    return new[] { "{'Op': 'RemoveState', 'State': 'Closed'}",
                        "op: removed state Base Layer/Closed, 1 transition(s) with it", "Base Layer DefaultState: \"Closed\" -> \"Opened\"" };
                case "SetDefaultState":
                    return new[] { "{'Op': 'SetDefaultState', 'State': 'Opened'}", "Base Layer DefaultState: \"Closed\" -> \"Opened\"" };
                case "AddTransition":
                    return new[] { "{'Op': 'AddTransition', 'From': 'Opened', 'To': 'Closed', 'Duration': 0.5}",
                        "op: added transition Base Layer/Opened -> Closed", "Base Layer/Opened -> Closed Duration: 0.1 -> 0.5" };
                case "SetTransition":
                    return new[] { "{'Op': 'SetTransition', 'From': 'Closed', 'To': 'Opened', 'Duration': 0.75}",
                        "Base Layer/Closed -> Opened Duration: 0.1 -> 0.75" };
                case "RemoveTransition":
                    return new[] { "{'Op': 'RemoveTransition', 'From': 'Closed', 'To': 'Opened'}",
                        "op: removed transition Base Layer/Closed -> Opened" };
                default:
                    return null;
            }
        }

        RunResult Dry(string ops)
        {
            return Ok("EditAnimatorController", Spec("{'Targets': [{'AssetPath': '" + Door + "', 'Ops': [" + ops + "]}]}"));
        }

        static string[] Lines(RunResult r)
        {
            return r.Plan.Select(p => p["Action"] != null
                ? p["Action"] + ": " + p["Detail"]
                : p["Object"] + " " + p["Property"] + ": " + p["Before"].ToString(Formatting.None) + " -> " + p["After"].ToString(Formatting.None)).ToArray();
        }

        [TestCaseSource("Ops")]
        public void ADryRunSaysWhatTheOpChanges(string op)
        {
            string setup;
            string[] expected = Case(op, out setup);
            Assert.IsNotNull(expected, "no plan case for the op " + op);
            if (setup != null)
            {
                Ok("EditAnimatorController", Spec("{'Targets': [{'AssetPath': '" + Door + "', 'Ops': [" + setup + "]}]}") + " -apply");
            }
            byte[] file = File.ReadAllBytes(Absolute(Door));
            RunResult r = Dry(expected[0]);
            CollectionAssert.AreEqual(expected.Skip(1).ToArray(), Lines(r), string.Join("\n", Lines(r)));
            Assert.IsTrue(r.Plan.All(p => (string)(p["Target"] ?? p["Path"]) == Door));
            CollectionAssert.AreEqual(file, File.ReadAllBytes(Absolute(Door)));
            Assert.IsFalse(EditorUtility.IsDirty(AssetDatabase.LoadAssetAtPath<AnimatorController>(Door)));
        }

        [Test]
        public void ABlendTreeIsPlannedAsItsBlock()
        {
            const string tree = "{'Op': 'SetState', 'State': 'Closed', 'Motion': {'BlendTree': 'Swing', 'Parameter': 'Open', 'Children': [{'Threshold': 0.5}]}}";
            RunResult r = Dry(tree);
            Assert.AreEqual(1, r.Plan.Count, string.Join("\n", Lines(r)));
            Assert.AreEqual("Base Layer/Closed", (string)r.Plan[0]["Object"]);
            Assert.AreEqual("Motion", (string)r.Plan[0]["Property"]);
            Assert.AreEqual(JTokenType.Null, r.Plan[0]["Before"].Type);
            Assert.AreEqual("Swing", (string)r.Plan[0]["After"]["BlendTree"]);
            Assert.AreEqual(0.5, (double)r.Plan[0]["After"]["Children"][0]["Threshold"]);

            // The same tree built again reads the same, and still rewrites the file.
            Ok("EditAnimatorController", Spec("{'Targets': [{'AssetPath': '" + Door + "', 'Ops': [" + tree + "]}]}") + " -apply");
            CollectionAssert.AreEqual(new[] { "op: rebuilt the blend tree of Base Layer/Closed" }, Lines(Dry(tree)));
        }

        // Closed -> Opened goes too, although the op names only Opened.
        [Test]
        public void RemovingAStatePlansTheTransitionsIntoIt()
        {
            CollectionAssert.AreEqual(new[] { "op: removed state Base Layer/Opened, 1 transition(s) with it" },
                Lines(Dry("{'Op': 'RemoveState', 'State': 'Opened'}")));
        }

        [Test]
        public void ValuesAlreadyThereAreNotPlanned()
        {
            RunResult r = Dry("{'Op': 'SetState', 'State': 'Closed', 'Speed': 1}, {'Op': 'SetParameter', 'Name': 'Open', 'Default': false}, "
                + "{'Op': 'SetDefaultState', 'State': 'Closed'}");
            Assert.IsEmpty(r.Plan, string.Join("\n", Lines(r)));
        }

        // Raw "Properties" are planned under their serialized paths, as EditAsset does.
        [Test]
        public void RawStatePropertiesArePlanned()
        {
            RunResult r = Dry("{'Op': 'SetState', 'State': 'Closed', 'Properties': {'m_Tag': 'Shut'}}");
            CollectionAssert.AreEqual(new[] { "Base Layer/Closed m_Tag: \"\" -> \"Shut\"" }, Lines(r));
        }
    }
}
