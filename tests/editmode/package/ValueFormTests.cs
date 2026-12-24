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

        // FL-2

        static AnimationCurve Bumps()
        {
            var curve = new AnimationCurve(new Keyframe(0, 0), new Keyframe(1, 2), new Keyframe(2, 1, 0.5f, 0.25f), new Keyframe(3, 4),
                new Keyframe(4, 0, 1, 2, 0.25f, 0.75f) { weightedMode = WeightedMode.Both });
            foreach (int i in new[] { 0, 3 })
            {
                AnimationUtility.SetKeyLeftTangentMode(curve, i, AnimationUtility.TangentMode.ClampedAuto);
                AnimationUtility.SetKeyRightTangentMode(curve, i, AnimationUtility.TangentMode.ClampedAuto);
                AnimationUtility.SetKeyBroken(curve, i, false);
            }
            AnimationUtility.SetKeyBroken(curve, 1, true);
            AnimationUtility.SetKeyLeftTangentMode(curve, 1, AnimationUtility.TangentMode.Linear);
            AnimationUtility.SetKeyRightTangentMode(curve, 1, AnimationUtility.TangentMode.Constant);
            return curve;
        }

        [Test]
        public void ACurveComesBack()
        {
            NewForms(f => f.curve = Bumps());
            StringAssert.Contains("tangentMode: 136", Text(Forms));
            ComesBack("curve", "{'Keys': []}");
        }

        // A script can move a key and leave its auto tangent as it was. The export says what is saved.
        [Test]
        public void ATangentItsModeWouldNotGiveComesBack()
        {
            NewForms(f =>
            {
                f.curve = Bumps();
                Keyframe k = f.curve[3];
                k.inTangent = k.outTangent = 7;
                f.curve.MoveKey(3, k);
            });
            StringAssert.Contains("inSlope: 7", Text(Forms));
            ComesBack("curve", "{'Keys': []}");
        }

        [Test]
        public void OneChangedValueLeavesTheRestOfTheCurve()
        {
            NewForms(f =>
            {
                f.curve = Bumps();
                // As the curve window leaves them: the weights of a key that does not use them.
                Keyframe k = f.curve[2];
                k.inWeight = k.outWeight = 0.375f;
                f.curve.MoveKey(2, k);
            });
            string before = Text(Forms);
            StringAssert.Contains("inWeight: 0.375", before);
            JToken curve = Read("curve");
            Assert.AreEqual(4, (double)curve["Keys"][3]["Value"]);
            curve["Keys"][3]["Value"] = 5;
            Write("curve", curve.ToString());
            Assert.AreEqual(before.Replace("value: 4\n", "value: 5\n"), Text(Forms));
        }

        [Test]
        public void ACurveKeyHasTheNamesOfAClipKey()
        {
            NewForms(f => f.curve = Bumps());
            JToken keys = Read("curve")["Keys"];
            CollectionAssert.AreEqual(new[] { "Time", "Value", "InTangent", "OutTangent", "InMode", "OutMode" }, ((JObject)keys[0]).Properties().Select(p => p.Name));
            CollectionAssert.AreEqual(new[] { "Time", "Value", "InTangent", "OutTangent", "InMode", "OutMode", "Broken" }, ((JObject)keys[1]).Properties().Select(p => p.Name));
            CollectionAssert.AreEqual(new[] { "Time", "Value", "InTangent", "OutTangent" }, ((JObject)keys[2]).Properties().Select(p => p.Name));
            CollectionAssert.AreEqual(new[] { "Time", "Value", "InTangent", "OutTangent", "WeightedMode", "InWeight", "OutWeight" }, ((JObject)keys[4]).Properties().Select(p => p.Name));
            Assert.AreEqual("Linear", (string)keys[1]["InMode"]);
            Assert.AreEqual("Constant", (string)keys[1]["OutMode"]);
        }

        [Test]
        public void AKeyWithoutTangentsIsFlatUnlessItHasAMode()
        {
            NewForms(f => { });
            Write("curve", "{'Keys': [{'Time': 0, 'Value': 0}, {'Time': 1, 'Value': 2}]}");
            Assert.IsTrue(Saved.curve.keys.All(k => k.inTangent == 0 && k.outTangent == 0));

            Write("curve", "{'Keys': [{'Time': 1, 'Value': 2, 'InMode': 'Linear'}, {'Time': 0, 'Value': 0, 'OutMode': 'Linear'}, {'Time': 2, 'Value': 9}]}");
            Keyframe[] keys = Saved.curve.keys;
            Assert.AreEqual(2f, keys[0].outTangent, 1e-5f);
            Assert.AreEqual(2f, keys[1].inTangent, 1e-5f);
            Assert.AreEqual(0f, keys[1].outTangent);
            Assert.AreEqual(0f, keys[2].inTangent);
        }

        // The plan and the check after a write compare the modes too.
        [Test]
        public void AModeAloneIsAChange()
        {
            NewForms(f => f.curve = new AnimationCurve(new Keyframe(0, 1), new Keyframe(1, 1)));
            const string clamped = "{'Keys': [{'Time': 0, 'Value': 1, 'InMode': 'ClampedAuto', 'OutMode': 'ClampedAuto'}, {'Time': 1, 'Value': 1}]}";
            RunResult dry = Set("curve", clamped, "");
            Assert.IsTrue(Planned(dry, "Property", "curve"), Lines(dry));
            Write("curve", clamped);
            StringAssert.Contains("tangentMode: 136", Text(Forms));
            StringAssert.Contains("already there", Lines(Set("curve", clamped)));
        }

        [Test]
        public void TheOldTangentNamesWorkWithAWarning()
        {
            NewForms(f => { });
            RunResult r = Set("curve", "{'Keys': [{'Time': 0, 'Value': 1, 'In': 3, 'Out': 2}, {'Time': 1, 'Value': 1, 'In': 4}]}");
            Assert.AreEqual(0, r.ExitCode, Lines(r));
            Assert.AreEqual(3f, Saved.curve[0].inTangent);
            Assert.AreEqual(2f, Saved.curve[0].outTangent);
            Assert.AreEqual(4f, Saved.curve[1].inTangent);
            string warning = r.Lines.Single(l => l.StartsWith("W "));
            StringAssert.Contains("curve", warning);
            StringAssert.Contains("InTangent", warning);
            StringAssert.Contains("OutTangent", warning);
            Assert.AreEqual(1, r.Warnings);

            r = Set("curve", "{'Keys': [{'Time': 0, 'Value': 1, 'InTangent': 5, 'OutTangent': 2}]}");
            Assert.AreEqual(5f, Saved.curve[0].inTangent);
            Assert.AreEqual(0, r.Warnings, Lines(r));

            Refused("curve", "{'Keys': [{'Time': 0, 'Value': 1, 'In': 3, 'InTangent': 2}]}", "InTangent");
        }

        [Test]
        public void UnknownKeysAreRefusedWithTheAllowedOnes()
        {
            NewForms(f => f.curve = Bumps());
            Refused("curve", "{'Keys': [{'Time': 0, 'Value': 1, 'Nonsense': 3}]}", "Nonsense", "Allowed: Time, Value, InTangent, OutTangent");
            Refused("curve", "{'Keys': [{'Time': 0, 'Value': 1}], 'PostWarp': 'Loop'}", "PostWarp", "Allowed: Keys, PreWrap, PostWrap");
            Refused("curve", "{'Keys': [{'Time': 0, 'Value': 1, 'InMode': 'Smooth'}]}", "InMode", "ClampedAuto");
            Refused("curve", "{'Keys': [{'Time': 0, 'Value': 1, 'InWeight': 0.5}]}", "WeightedMode");
            Refused("gradient", "{'Mod': 'Fixed', 'Colors': [[0, 1, 0, 0]], 'Alphas': [[0, 1]]}", "Mod", "Allowed: Mode, ");
            Refused("bounds", "{'Center': [1, 2, 3], 'Extents': [1, 1, 1], 'Size': [2, 2, 2]}", "Size", "Allowed: Center, Extents");
            Refused("boundsInt", "{'Position': [1, 2, 3], 'Size': [1, 1, 1], 'Center': [1, 1, 1]}", "Center", "Allowed: Position, Size");
        }

        // FL-3

        static Gradient Dusk(ColorSpace space)
        {
            var gradient = new Gradient { mode = GradientMode.Fixed, colorSpace = space };
            gradient.SetKeys(new[] { new GradientColorKey(Color.red, 0.1f), new GradientColorKey(new Color(0.2f, 0.4f, 0.6f), 0.7f) },
                new[] { new GradientAlphaKey(1, 0), new GradientAlphaKey(0.3f, 0.35f), new GradientAlphaKey(0, 1) });
            return gradient;
        }

        [TestCase(ColorSpace.Uninitialized, -1)]
        [TestCase(ColorSpace.Gamma, 0)]
        [TestCase(ColorSpace.Linear, 1)]
        public void AGradientComesBack(ColorSpace space, int saved)
        {
            NewForms(f => f.gradient = Dusk(space));
            StringAssert.Contains("m_ColorSpace: " + saved + "\n", Text(Forms));
            Assert.AreEqual(space.ToString(), (string)Read("gradient")["ColorSpace"]);
            string other = space == ColorSpace.Linear ? "Gamma" : "Linear";
            ComesBack("gradient", "{'Mode': 'Blend', 'ColorSpace': '" + other + "', 'Colors': [[0, 1, 0, 0], [1, 0, 0, 0]], 'Alphas': [[0, 1], [0.5, 1], [1, 1]]}");
        }

        [Test]
        public void AColorSpaceLeftOutStays()
        {
            NewForms(f => f.gradient = Dusk(ColorSpace.Linear));
            Write("gradient", "{'Colors': [[0, 1, 0, 0]], 'Alphas': [[0, 0.5]]}");
            StringAssert.Contains("m_ColorSpace: 1\n", Text(Forms));
            Refused("gradient", "{'ColorSpace': 'sRGB', 'Colors': [[0, 1, 0, 0]], 'Alphas': [[0, 0.5]]}", "ColorSpace", "Linear");
        }
    }
}
