using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // The plan shows 20 items of an array, 200 characters of a string and 4 levels. A change past that is still a
    // change: the dry run names it, -apply saves it, and only a second -apply finds the values already there.
    public sealed class HiddenChangeTests : RunFixture
    {
        const string Rig = Folder + "/Rig.prefab";
        const string Data = Folder + "/Data.asset";

        static readonly string Text300 = new string('a', 300);

        static string Numbers(int last)
        {
            return "[" + string.Join(", ", Enumerable.Range(0, 24).Concat(new[] { last }).Select(i => i.ToString()).ToArray()) + "]";
        }

        static string Lines(RunResult r)
        {
            return string.Join("\n", r.Lines.ToArray()) + "\nplan: " + new JArray(r.Plan.ToArray());
        }

        // A rig with two hands of one name under different parents and two under one parent, in a prefab or a scene.
        static string RigOps(string parent)
        {
            string top = parent ?? "Rig";
            return (parent == null ? "{'Op': 'AddGameObject', 'Name': 'Rig'}, " : "") + @"
                {'Op': 'AddGameObject', 'Parent': '" + top + @"', 'Name': 'Left'},
                {'Op': 'AddGameObject', 'Parent': '" + top + @"', 'Name': 'Right'},
                {'Op': 'AddGameObject', 'Parent': '" + top + @"/Left', 'Name': 'Hand'},
                {'Op': 'AddGameObject', 'Parent': '" + top + @"/Right', 'Name': 'Hand'},
                {'Op': 'AddGameObject', 'Parent': '" + top + @"', 'Name': 'Twin'},
                {'Op': 'AddGameObject', 'Parent': '" + top + @"', 'Name': 'Twin'},
                {'Op': 'AddComponent', 'Path': '" + top + @"', 'Type': 'RunTestHidden', 'Properties': {
                    'data.text': '" + Text300 + @"end', 'data.numbers': " + Numbers(24) + @",
                    'hand': {'Object': 'Rig/Left/Hand'}, 'hands': [{'Object': 'Rig/Twin[0]'}]}}";
        }

        void NewPrefab()
        {
            Ok("CreateAsset", Spec("{'Assets': [{'Kind': 'Prefab', 'Path': '" + Rig + "', 'Root': 'Rig', 'Ops': [" + RigOps("Rig") + "]}]}"));
        }

        void NewScene()
        {
            Ok("EditScene", Spec("{'Targets': [{'AssetPath': '" + Scene + "', 'Ops': [" + RigOps(null) + "]}]}") + " -apply");
        }

        static RunTestHiddenAsset NewData()
        {
            var asset = ScriptableObject.CreateInstance<RunTestHiddenAsset>();
            asset.data.text = Text300 + "end";
            asset.data.numbers = Enumerable.Range(0, 25).ToArray();
            // Five instances, the last one points back at the first.
            var last = new RunTestLink { x = 5 };
            asset.data.chain = new RunTestLink { x = 1, next = new RunTestLink { x = 2, next = new RunTestLink { x = 3, next = new RunTestLink { x = 4, next = last } } } };
            last.next = asset.data.chain;
            asset.data.curve = new AnimationCurve(new Keyframe(0, 0), new Keyframe(0.5f, 3), new Keyframe(1, 1));
            AnimationUtility.SetKeyLeftTangentMode(asset.data.curve, 1, AnimationUtility.TangentMode.ClampedAuto);
            AnimationUtility.SetKeyRightTangentMode(asset.data.curve, 1, AnimationUtility.TangentMode.ClampedAuto);
            AssetDatabase.CreateAsset(asset, Data);
            return asset;
        }

        // What the spec sets in the run's target.
        string SetSpec(string run, string properties)
        {
            switch (run)
            {
                case "EditAsset":
                    return Spec("{'Targets': [{'AssetPath': '" + Data + "', 'Properties': {" + properties + "}}]}");
                case "EditScene":
                    return Spec("{'Targets': [{'AssetPath': '" + Scene + "', 'Ops': [{'Op': 'Set', 'Path': 'Rig', 'Component': 'RunTestHidden', 'Properties': {" + properties + "}}]}]}");
                default:
                    return Spec("{'Targets': [{'AssetPath': '" + Rig + "', 'Ops': [{'Op': 'Set', 'Path': 'Rig', 'Component': 'RunTestHidden', 'Properties': {" + properties + "}}]}]}");
            }
        }

        string NewTarget(string run)
        {
            switch (run)
            {
                case "EditAsset":
                    NewData();
                    return Data;
                case "EditScene":
                    NewScene();
                    return Scene;
                default:
                    NewPrefab();
                    return Rig;
            }
        }

        // Runs the spec dry, with -apply and with -apply again. Returns the one change the dry run planned.
        static JObject SavedOnce(string run, string asset, string spec)
        {
            string before = Text(asset);
            RunResult dry = Ok(run, spec);
            Assert.AreEqual(1, dry.Plan.Count, "changes planned\n" + Lines(dry));
            Assert.AreEqual(before, Text(asset), "the dry run saved");

            RunResult apply = Ok(run, spec + " -apply");
            string saved = Text(asset);
            Assert.AreNotEqual(before, saved, "-apply did not save\n" + Lines(apply));

            var old = new DateTime(2001, 2, 3, 0, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(Absolute(asset), old);
            RunResult again = Ok(run, spec + " -apply");
            Assert.AreEqual(saved, Text(asset), "the second -apply changed the file\n" + Lines(again));
            Assert.AreEqual(old, File.GetLastWriteTimeUtc(Absolute(asset)), "the second -apply saved\n" + Lines(again));
            return dry.Plan[0];
        }

        [TestCase("EditPrefab")]
        [TestCase("EditScene")]
        [TestCase("EditAsset")]
        public void AnItemPastTheTwentieth(string run)
        {
            string asset = NewTarget(run);
            JObject change = SavedOnce(run, asset, SetSpec(run, "'data.numbers': " + Numbers(99)));
            Assert.AreEqual("data.numbers.Array.data[24]", (string)change["Property"]);
            Assert.AreEqual(24, (int)change["Before"]);
            Assert.AreEqual(99, (int)change["After"]);
        }

        [TestCase("EditPrefab")]
        [TestCase("EditScene")]
        [TestCase("EditAsset")]
        public void TheEndOfALongString(string run)
        {
            string asset = NewTarget(run);
            JObject change = SavedOnce(run, asset, SetSpec(run, "'data.text': '" + Text300 + "END'"));
            Assert.AreEqual("data.text", (string)change["Property"]);
            StringAssert.Contains("aend", (string)change["Before"]);
            StringAssert.Contains("aEND", (string)change["After"]);
            // Fed back into a spec it is refused, like every shortened string.
            RunResult back = Run(run, SetSpec(run, "'data.text': '" + (string)change["After"] + "'"));
            Assert.AreEqual(1, back.ExitCode, Lines(back));
        }

        [TestCase("EditPrefab")]
        [TestCase("EditScene")]
        [TestCase("EditAsset")]
        public void AValueDeeperThanFourLevels(string run)
        {
            string asset = NewTarget(run);
            JObject change = SavedOnce(run, asset, SetSpec(run, "'data.deep': {'a': {'b': {'c': {'d': {'e': [0, 7]}}}}}"));
            Assert.AreEqual("data.deep.a.b.c.d.e.Array.data[1]", (string)change["Property"]);
            Assert.AreEqual(0, (int)change["Before"]);
            Assert.AreEqual(7, (int)change["After"]);
        }

        [TestCase("EditPrefab")]
        [TestCase("EditScene")]
        public void AReferenceToAnObjectOfTheSameName(string run)
        {
            string asset = NewTarget(run);
            JObject change = SavedOnce(run, asset, SetSpec(run, "'hand': {'Object': 'Rig/Right/Hand'}"));
            Assert.AreEqual("hand", (string)change["Property"]);
            Assert.AreEqual("Rig/Left/Hand", (string)change["Before"]["Object"], change.ToString());
            Assert.AreEqual("Rig/Right/Hand", (string)change["After"]["Object"], change.ToString());

            change = SavedOnce(run, asset, SetSpec(run, "'hands': [{'Object': 'Rig/Twin[1]'}]"));
            Assert.AreEqual("Rig/Twin[0]", (string)change["Before"][0]["Object"], change.ToString());
            Assert.AreEqual("Rig/Twin[1]", (string)change["After"][0]["Object"], change.ToString());
        }

        [Test]
        public void AFieldDeepInACircleOfInstances()
        {
            NewData();
            JObject change = SavedOnce("EditAsset", Data, SetSpec("EditAsset", "'data.chain': {'next': {'next': {'next': {'next': {'x': 50}}}}}"));
            Assert.AreEqual("data.chain.next.next.next.next.x", (string)change["Property"]);
            Assert.AreEqual(5, (int)change["Before"]);
            Assert.AreEqual(50, (int)change["After"]);
        }

        // Unity's own comparison finds no difference between two [SerializeReference] values when only their class differs,
        // nor between structs and lists that hold them.
        [TestCase("EditPrefab")]
        [TestCase("EditScene")]
        [TestCase("EditAsset")]
        public void AnotherClassWithTheSameValues(string run)
        {
            string asset = NewTarget(run);
            // What the spec sets, where the export then shows the class, and the class.
            foreach (string[] step in new[]
            {
                new[] { "data.effect", "{'$type': 'RunTestBurn'}", "effect", "RunTestBurn" },
                new[] { "data.effect", "{'$type': 'RunTestFreeze'}", "effect", "RunTestFreeze" },
                new[] { "data.effect", "{'$type': 'RunTestBurn', 'x': 3}", "effect", "RunTestBurn" },
                new[] { "data.effect", "{'$type': 'RunTestFreeze', 'x': 3}", "effect", "RunTestFreeze" },
                new[] { "data.effect", "{'$type': 'RunTestBurn'}", "effect", "RunTestBurn" },
                new[] { "data.effect", "null", "effect", null },
                new[] { "data.effects", "[{'$type': 'RunTestBurn'}, {'$type': 'RunTestBurn'}]", "effects[1]", "RunTestBurn" },
                new[] { "data.effects", "[{'$type': 'RunTestBurn'}, {'$type': 'RunTestFreeze'}]", "effects[1]", "RunTestFreeze" },
                new[] { "data.effects[1]", "{'$type': 'RunTestBurn'}", "effects[1]", "RunTestBurn" },
                new[] { "data.effects[1]", "null", "effects[1]", null },
                new[] { "data.slots", "[{'cost': 1}, {'cost': 2, 'effect': {'$type': 'RunTestBurn'}}]", "slots[1].effect", "RunTestBurn" },
                new[] { "data.slots", "[{'cost': 1}, {'cost': 2, 'effect': {'$type': 'RunTestFreeze'}}]", "slots[1].effect", "RunTestFreeze" },
                new[] { "data.slots[0].effect", "{'$type': 'RunTestBurn'}", "slots[0].effect", "RunTestBurn" },
            })
            {
                string set = step[0] + ": " + step[1];
                JObject change = SavedOnce(run, asset, SetSpec(run, "'" + step[0] + "': " + step[1]));
                Assert.IsFalse(JToken.DeepEquals(change["Before"], change["After"]), set + "\n" + change);
                JToken value = ExportedData(run).SelectToken(step[2]);
                Assert.IsNotNull(value, set);
                Assert.AreEqual(step[3], value.Type == JTokenType.Null ? null : ((string)value["$type"]).Split('.').Last(), set);
            }
        }

        static JToken ExportedData(string run)
        {
            JToken holder = run == "EditAsset" ? Export("AssetExport", Data, "-full")["Objects"].Single()
                : Component(run == "EditScene" ? Export("SceneExport", Scene, "-full") : Export("PrefabExport", Rig, "-full"), "Rig", "RunTestHidden");
            return holder["Properties"]["data"];
        }

        // JToken.DeepEquals takes numbers this close for equal.
        [Test]
        public void AVerySmallNumber()
        {
            NewData();
            JObject change = SavedOnce("EditAsset", Data, SetSpec("EditAsset", "'data.tiny': 1e-20"));
            Assert.AreEqual("data.tiny", (string)change["Property"]);
            Assert.AreEqual(1e-20, (double)change["After"], 1e-26);
        }

        // The weights of a curve key that uses none are not in the export, a curve fed back is still the same value.
        [Test]
        public void AnExportedAssetFedBackIsLeftAlone()
        {
            NewData();
            var data = (JObject)Export("AssetExport", Data, "-full")["Objects"].First(o => o["Properties"] != null && o["Properties"]["data"] != null)["Properties"]["data"];
            // Endless in the circle.
            data.Remove("chain");
            string before = Text(Data);
            RunResult r = Ok("EditAsset", SetSpec("EditAsset", "'data': " + data) + " -apply");
            Assert.AreEqual(before, Text(Data), Lines(r));
            StringAssert.Contains("already there", Lines(r));
        }

        // The same reading decides whether Unity kept what was written.
        [TestCase("EditPrefab")]
        [TestCase("EditAsset")]
        public void UnityChangingAHiddenItemFailsTheTarget(string run)
        {
            string asset = NewTarget(run);
            string before = Text(asset);
            RunResult r = Run(run, SetSpec(run, "'data.numbers': " + Numbers(5000)) + " -apply");
            Assert.AreEqual(1, r.ExitCode, Lines(r));
            StringAssert.Contains("Unity changed data.numbers.Array.data[24]", Lines(r));
            StringAssert.Contains("wrote 5000, now 1000", Lines(r));
            Assert.AreEqual(before, Text(asset));
        }

        // A longer array than the asset has: the values to compare with have to grow too.
        [TestCase("EditPrefab")]
        [TestCase("EditAsset")]
        public void AGrownArrayIsSaved(string run)
        {
            string asset = NewTarget(run);
            JObject change = SavedOnce(run, asset, SetSpec(run, "'data.numbers': [" + string.Join(", ", Enumerable.Repeat("3", 40).ToArray()) + "]"));
            Assert.AreEqual("data.numbers", (string)change["Property"]);
            Assert.AreEqual(40, (int)change["After"].Last["$truncated"]);
        }

        // ImporterExport lists these two for a sprite only.
        [TestCase("PixelsPerUnit", "50")]
        [TestCase("SpriteMode", "'Multiple'")]
        public void ASpriteSettingOfATextureThatIsNoSprite(string key, string value)
        {
            string png = Folder + "/Rock.png";
            WritePng(png);
            string spec = Spec("{'Targets': [{'AssetPath': '" + png + "', 'Texture': {'" + key + "': " + value + "}}]}");
            RunResult dry = Ok("EditImporter", spec);
            Assert.IsTrue(Planned(dry, "Property", "Texture." + key), Lines(dry));
            string before = Text(png + ".meta");
            Ok("EditImporter", spec + " -apply");
            string saved = Text(png + ".meta");
            Assert.AreNotEqual(before, saved);
            RunResult again = Ok("EditImporter", spec + " -apply");
            StringAssert.Contains("left alone", Lines(again));
            Assert.AreEqual(saved, Text(png + ".meta"));
        }
    }
}
