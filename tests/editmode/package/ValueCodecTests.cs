using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // ValueCodec on an in-memory ScriptableObject: what a write accepts and refuses, and that an export reads back
    // as a spec that changes nothing.
    public sealed class ValueCodecTests
    {
        CodecFixture fixture;
        SerializedObject so;

        [SetUp]
        public void SetUp()
        {
            fixture = ScriptableObject.CreateInstance<CodecFixture>();
            so = new SerializedObject(fixture);
        }

        [TearDown]
        public void TearDown()
        {
            so.Dispose();
            Object.DestroyImmediate(fixture);
        }

        bool Write(string path, JToken value, out List<string> errors)
        {
            var wc = new WriteContext();
            bool ok = ValueCodec.Write(so.FindProperty(path), value, wc);
            so.ApplyModifiedPropertiesWithoutUndo();
            errors = wc.Errors;
            return ok;
        }

        void Write(string path, JToken value)
        {
            List<string> errors;
            Assert.IsTrue(Write(path, value, out errors), path + ": " + string.Join(", ", errors.ToArray()));
        }

        void Refused(string path, JToken value)
        {
            List<string> errors;
            Assert.IsFalse(Write(path, value, out errors), path + " took " + value);
            Assert.AreEqual(1, errors.Count);
            StringAssert.StartsWith(path, errors[0]);
        }

        JToken Read(string path, ReadOptions opt = null)
        {
            so.Update();
            return ValueCodec.Read(so.FindProperty(path), opt ?? new ReadOptions());
        }

        [Test]
        public void WritesEachKind()
        {
            Write("count", 42);
            Write("big", JToken.Parse("9007199254740993"));
            Write("flag", "1");
            Write("ratio", 0.25);
            Write("label", "hi");
            Write("kind", "Third");
            Write("offset", new JArray(1, 2, 3));
            Write("tint", "#FF000080");
            Write("turn", new JArray(0, 90, 0));
            Write("numbers", new JArray(4, 5, 6));
            Write("pair", new JObject { ["b"] = "x" });
            Assert.AreEqual(42, fixture.count);
            Assert.AreEqual(9007199254740993L, fixture.big);
            Assert.IsTrue(fixture.flag);
            Assert.AreEqual(0.25f, fixture.ratio);
            Assert.AreEqual("hi", fixture.label);
            Assert.AreEqual(CodecKind.Third, fixture.kind);
            Assert.AreEqual(new Vector3(1, 2, 3), fixture.offset);
            Assert.AreEqual(1f, fixture.tint.r);
            Assert.AreEqual(128f / 255f, fixture.tint.a, 1e-6f);
            Assert.AreEqual(90f, fixture.turn.eulerAngles.y, 1e-3f);
            CollectionAssert.AreEqual(new[] { 4, 5, 6 }, fixture.numbers);
            Assert.AreEqual("x", fixture.pair.b);
        }

        [Test]
        public void PatchesOnlyTheFieldsGiven()
        {
            Write("pair", new JObject { ["a"] = 3, ["b"] = "x" });
            Write("pair", new JObject { ["b"] = "y" });
            Assert.AreEqual(3, fixture.pair.a);
            Assert.AreEqual("y", fixture.pair.b);
        }

        // A mask, an enum and an integer vector take whole numbers their field can hold, as an integer field does.
        [Test]
        public void RefusesANumberTheFieldWouldCut()
        {
            Refused("layers", 1.5);
            Refused("layers", JToken.Parse("4294967296"));
            Refused("kind", 1.5);
            Refused("kind", JToken.Parse("4294967296"));
            Refused("kind", "4294967296");
            Refused("cell", new JArray(1.5, 0));
            Refused("cell", new JArray(JToken.Parse("3000000000"), 0));
            Assert.AreEqual(0, fixture.layers.value);
            Assert.AreEqual(CodecKind.First, fixture.kind);
            Assert.AreEqual(Vector2Int.zero, fixture.cell);
            Write("layers", -1);
            Assert.AreEqual(-1, fixture.layers.value);
            Write("layers", JToken.Parse("4294967295"));
            Assert.AreEqual(-1, fixture.layers.value);
        }

#if UNITY_6000_0_OR_NEWER
        [Test]
        public void ARenderingLayerMaskIsAWholeNumber()
        {
            Write("lights", 5);
            foreach (string value in new[] { "1.5", "'1.5'", "-1", "4294967296", "1e10", "'abc'" })
            {
                Refused("lights", JToken.Parse(value));
                Assert.AreEqual(5u, fixture.lights.value);
            }
            Write("lights", "7");
            Assert.AreEqual(7u, fixture.lights.value);
            Write("lights", JToken.Parse("4294967295"));
            Assert.AreEqual(uint.MaxValue, fixture.lights.value);
            Assert.AreEqual(4294967295L, (long)Read("lights"));
        }
#endif

        [Test]
        public void RefusesWrongValues()
        {
            Refused("count", "abc");
            Refused("count", 1.5);
            Refused("count", JToken.Parse("3000000000"));
            Refused("small", 256);
            Refused("small", -1);
            Refused("flag", "maybe");
            Refused("ratio", "abc");
            Refused("label", new JArray());
            Refused("kind", "Fourth");
            Refused("offset", new JArray(1, 2));
            Refused("tint", "red");
            Assert.AreEqual(0, fixture.count);
            Assert.AreEqual(0, fixture.small);
            Assert.AreEqual(CodecKind.First, fixture.kind);
        }

        [TestCase("9007199254740993", 9007199254740993)]
        [TestCase("-9007199254740995", -9007199254740995)]
        [TestCase("9223372036854775807", long.MaxValue)]
        [TestCase("-9223372036854775808", long.MinValue)]
        [TestCase(" 42 ", 42)]
        [TestCase("1e3", 1000)]
        [TestCase("-0", 0)]
        public void AWholeNumberAsTextKeepsItsDigits(string text, long value)
        {
            // FL-1: text went through a double, which rounds past 2^53
            Write("big", text);
            Assert.AreEqual(value, fixture.big);
        }

        [Test]
        public void RefusesTextThatIsNoLong()
        {
            Refused("big", "9223372036854775808");
            Refused("big", "9007199254740993.5");
            Refused("big", "1e400");
            Refused("big", "many");
            Assert.AreEqual(0, fixture.big);
        }

        [Test]
        public void ReadsNumbersPastADoubleAsText()
        {
            foreach (long value in new[] { 9007199254740993, -9007199254740993, long.MaxValue, long.MinValue })
            {
                fixture.big = value;
                Assert.AreEqual(JTokenType.String, Read("big").Type);
                Assert.AreEqual(value.ToString(System.Globalization.CultureInfo.InvariantCulture), (string)Read("big"));
            }
            foreach (long value in new[] { 9007199254740992, -9007199254740992, 0 })
            {
                fixture.big = value;
                Assert.AreEqual(JTokenType.Integer, Read("big").Type);
                Assert.AreEqual(value, (long)Read("big"));
            }
        }

        [Test]
        public void RefusesSizesFloatsAndCharsOutOfRange()
        {
            // N7: a size is a whole number an int holds, a float stays finite, a char fits in 16 bits
            fixture.numbers = new List<int> { 1, 2, 3 };
            so.Update();
            Refused("numbers.Array.size", 2.5);
            Refused("numbers.Array.size", 1e10);
            Refused("ratio", 1e300);
            Refused("letter", 70000);
            Refused("letter", -1);
            Refused("letter", 1.5);
            Assert.AreEqual(3, fixture.numbers.Count);
            Assert.AreEqual(0f, fixture.ratio);
            Assert.AreEqual('\0', fixture.letter);
            Write("letter", "A");
            Write("letter", 66);
            Assert.AreEqual('B', fixture.letter);
        }

        static bool Curve(string json, out string error)
        {
            AnimationCurve curve;
            return ValueCodec.TryCurve(JToken.Parse(json.Replace('\'', '"')), out curve, out error);
        }

        [Test]
        public void RefusesCurveAndGradientKeysThatDoNotParse()
        {
            // F2: a key that is there but does not parse is an error, as a bad WeightedMode already was
            string error;
            Assert.IsTrue(Curve("{'Keys': [{'Time': 0, 'Value': 1, 'In': 0.5}], 'PreWrap': 'Loop'}", out error), error);
            Assert.IsFalse(Curve("{'Keys': [{'Time': 0, 'Value': 1}], 'PreWrap': 'Loopp'}", out error), "PreWrap Loopp");
            Assert.IsFalse(Curve("{'Keys': [{'Time': 0, 'Value': 1}], 'PostWrap': 'Pingpong!'}", out error), "PostWrap");
            Assert.IsFalse(Curve("{'Keys': [{'Time': 0, 'Value': 1, 'In': 'abc'}]}", out error), "In abc");
            Assert.IsFalse(Curve("{'Keys': [{'Time': 0, 'Value': 1, 'WeightedMode': 'Both', 'InWeight': 'x'}]}", out error), "InWeight x");
            var keys = new JObject { ["Colors"] = JArray.Parse("[[0, 1, 0, 0]]"), ["Alphas"] = JArray.Parse("[[0, 1]]") };
            var blend = (JObject)keys.DeepClone();
            blend["Mode"] = "Fixed";
            Write("shade", blend);
            Assert.AreEqual(GradientMode.Fixed, fixture.shade.mode);
            var typo = (JObject)keys.DeepClone();
            typo["Mode"] = "Blendd";
            Refused("shade", typo);
        }

        [Test]
        public void EnumsTakeNamesOnly()
        {
            // N8: Enum.TryParse also takes "7" and "In, Out", which name no member
            string error;
            Assert.IsFalse(Curve("{'Keys': [{'Time': 0, 'Value': 1, 'WeightedMode': '7'}]}", out error), "WeightedMode 7");
            Assert.IsFalse(Curve("{'Keys': [{'Time': 0, 'Value': 1, 'WeightedMode': 'In, Out'}]}", out error), "WeightedMode In, Out");
            Assert.IsFalse(Curve("{'Keys': [{'Time': 0, 'Value': 1}], 'PreWrap': '2'}", out error), "PreWrap 2");
            Assert.IsTrue(Curve("{'Keys': [{'Time': 0, 'Value': 1, 'WeightedMode': 'both'}]}", out error), "names ignore case, as before");
        }

        [Test]
        public void RefusesAStringCutOnExport()
        {
            fixture.label = new string('x', 50);
            JToken cut = Read("label", new ReadOptions { MaxString = 10 });
            StringAssert.Contains("truncated", (string)cut);
            Refused("label", cut);
            Assert.AreEqual(50, fixture.label.Length);
        }

        [Test]
        public void ReadsEnumsByNameAndCutsLongArrays()
        {
            fixture.kind = CodecKind.Second;
            fixture.numbers = new List<int> { 1, 2, 3 };
            Assert.AreEqual("Second", (string)Read("kind"));
            var cut = (JArray)Read("numbers", new ReadOptions { MaxArray = 2 });
            Assert.AreEqual(3, cut.Count);
            Assert.AreEqual(3, (int)cut[2]["$truncated"]);
        }

        [Test]
        public void AnExportReadsBackWithoutChange()
        {
            fixture.count = -7;
            fixture.small = 200;
            fixture.big = long.MinValue;
            fixture.flag = true;
            fixture.ratio = 0.1f;
            fixture.label = "a \"quoted\" label";
            fixture.kind = CodecKind.Second;
            fixture.offset = new Vector3(0.3f, -1e-7f, 12345.678f);
            fixture.tint = new Color(0.2f, 0.4f, 0.6f, 0.8f);
            fixture.turn = Quaternion.Euler(10, 20, 30);
            fixture.numbers = new List<int> { 1, 2, 3 };
            fixture.pair = new CodecPair { a = 5, b = "z" };
            fixture.curve = new AnimationCurve(new Keyframe(0, 0, 0.5f, 1), new Keyframe(1, 2));
            string[] fields = { "count", "small", "big", "flag", "ratio", "label", "kind", "offset", "tint", "turn", "numbers", "pair", "curve" };
            so.Update();
            var exported = new Dictionary<string, JToken>();
            foreach (string f in fields)
            {
                exported[f] = Read(f, ReadOptions.Unbounded);
            }

            var copy = ScriptableObject.CreateInstance<CodecFixture>();
            var copySo = new SerializedObject(copy);
            try
            {
                foreach (string f in fields)
                {
                    var wc = new WriteContext();
                    Assert.IsTrue(ValueCodec.Write(copySo.FindProperty(f), exported[f], wc), f + ": " + string.Join(", ", wc.Errors.ToArray()));
                }
                copySo.ApplyModifiedPropertiesWithoutUndo();
                copySo.Update();
                foreach (string f in fields)
                {
                    JToken again = ValueCodec.Read(copySo.FindProperty(f), ReadOptions.Unbounded);
                    Assert.IsTrue(JToken.DeepEquals(exported[f], again), f + ": " + exported[f] + " became " + again);
                }
                Assert.AreEqual(fixture.ratio, copy.ratio);
                Assert.AreEqual(fixture.offset, copy.offset);
                Assert.AreEqual(fixture.big, copy.big);
                Assert.AreEqual(fixture.curve.keys[0].outTangent, copy.curve.keys[0].outTangent);
            }
            finally
            {
                copySo.Dispose();
                Object.DestroyImmediate(copy);
            }
        }
    }
}
