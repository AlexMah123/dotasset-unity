using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // A sprite's id is what a prefab references, and in a raw sprite list it stays with its position. A list that
    // would hand a sprite another one's id is refused.
    public sealed class SpriteSheetTests : RunFixture
    {
        const string Sheet = Folder + "/Sheet.png";

        [SetUp]
        public void CreateSheet()
        {
            var texture = new Texture2D(96, 32);
            File.WriteAllBytes(DotAssetPaths.Absolute(Sheet), texture.EncodeToPNG());
            Object.DestroyImmediate(texture);
            AssetDatabase.ImportAsset(Sheet);
        }

        [Test]
        public void TheFirstSlicingPasses()
        {
            Ok("EditImporter", FirstSlicing() + " -apply");
            CollectionAssert.AreEquivalent(new[] { "walk_0", "walk_1" }, Frames().Keys);
        }

        // The spec of "Slice a sprite sheet" in Documentation~/Import.md, run as written but for the asset path. Change both together.
        [Test]
        public void TheManualsExampleSlices()
        {
            Ok("EditImporter", Spec(@"{'Targets': [{'AssetPath': '" + Sheet + @"',
                'Texture': {'TextureType': 'Sprite', 'SpriteMode': 'Multiple'},
                'Properties': {'m_SpriteSheet.m_Sprites': [
                  {'m_Name': 'walk_0', 'm_Rect': [0, 0, 32, 32], 'm_Alignment': 9, 'm_Pivot': [0.5, 0]},
                  {'m_Name': 'walk_1', 'm_Rect': [32, 0, 32, 32], 'm_Alignment': 9, 'm_Pivot': [0.5, 0]}]}}]}") + " -apply");

            List<Sprite> sprites = AssetDatabase.LoadAllAssetsAtPath(Sheet).OfType<Sprite>().OrderBy(x => x.name).ToList();
            CollectionAssert.AreEqual(new[] { "walk_0", "walk_1" }, sprites.Select(x => x.name).ToArray());
            Assert.AreEqual(new Rect(32, 0, 32, 32), sprites[1].rect);
            // The custom pivot, bottom center, in pixels.
            Assert.AreEqual(new Vector2(16, 0), sprites[1].pivot);
        }

        [Test]
        public void AnAppendedSpriteNeedsItsOwnId()
        {
            Ok("EditImporter", FirstSlicing() + " -apply");
            Refused(Slicing(Frame("walk_0", 0), Frame("walk_1", 32), Frame("walk_2", 64)), "sprite 'walk_2' would take over the id of 'walk_1'");
        }

        [Test]
        public void AReorderedRawListIsRefused()
        {
            Ok("EditImporter", FirstSlicing() + " -apply");
            Refused(Slicing(Frame("walk_1", 32), Frame("walk_0", 0)), "sprite 'walk_1' would take over the id of 'walk_0'");
        }

        [Test]
        public void ARawListWithIdsPasses()
        {
            Ok("EditImporter", FirstSlicing() + " -apply");
            Dictionary<string, KeyValuePair<long, float>> before = Frames();
            // The refusal sends the reader to this export for the ids, so they are taken from it here.
            List<JToken> listed = Export("ImporterExport", Sheet, "-full").SelectTokens("..m_Sprites[*]").ToList();
            Assert.AreEqual(2, listed.Count, "ImporterExport -full does not list the sprites");
            JObject walk0 = Kept(listed, "walk_0");
            JObject walk1 = Kept(listed, "walk_1");
            JObject walk2 = Frame("walk_2", 64);
            walk2["m_InternalID"] = 1234567;
            walk2["m_SpriteID"] = "0123456789abcdef0123456789abcdef";

            Ok("EditImporter", Slicing(walk1, walk2, walk0) + " -apply");

            Dictionary<string, KeyValuePair<long, float>> after = Frames();
            Assert.AreEqual(before["walk_0"], after["walk_0"]);
            Assert.AreEqual(before["walk_1"], after["walk_1"]);
            Assert.AreEqual(new KeyValuePair<long, float>(1234567, 64), after["walk_2"]);
        }

        [Test]
        public void ARenameAndAMovedRectAtTheSamePositionPass()
        {
            Ok("EditImporter", FirstSlicing() + " -apply");
            long id = Frames()["walk_1"].Key;
            Ok("EditImporter", Slicing(Frame("walk_0", 0), Frame("run_1", 64)) + " -apply");
            Assert.AreEqual(new KeyValuePair<long, float>(id, 64), Frames()["run_1"]);
        }

        [Test]
        public void RemovingTheLastSpritePasses()
        {
            Ok("EditImporter", FirstSlicing() + " -apply");
            KeyValuePair<long, float> walk0 = Frames()["walk_0"];
            Ok("EditImporter", Slicing(Frame("walk_0", 0)) + " -apply");
            Assert.AreEqual(walk0, Frames()["walk_0"]);
        }

        // The dry run and the apply both fail the sheet, and the .meta keeps its bytes.
        void Refused(string spec, string message)
        {
            byte[] meta = File.ReadAllBytes(Absolute(Sheet + ".meta"));
            foreach (string args in new[] { spec, spec + " -apply" })
            {
                RunResult r = Run("EditImporter", args);
                string lines = string.Join("\n", r.Lines.ToArray());
                Assert.AreEqual(1, r.ExitCode, args + "\n" + lines);
                CollectionAssert.Contains(r.FailedTargets, Sheet, lines);
                StringAssert.Contains(message, lines);
                StringAssert.Contains("Give m_InternalID and m_SpriteID for every sprite", lines);
            }
            CollectionAssert.AreEqual(meta, File.ReadAllBytes(Absolute(Sheet + ".meta")));
        }

        string FirstSlicing()
        {
            return Slicing(Frame("walk_0", 0), Frame("walk_1", 32));
        }

        string Slicing(params JObject[] frames)
        {
            var target = new JObject
            {
                ["AssetPath"] = Sheet,
                ["Texture"] = new JObject { ["TextureType"] = "Sprite", ["SpriteMode"] = "Multiple" },
                ["Properties"] = new JObject { ["m_SpriteSheet.m_Sprites"] = new JArray(frames.Cast<object>().ToArray()) },
            };
            return Spec(new JObject { ["Targets"] = new JArray(target) }.ToString());
        }

        static JObject Frame(string name, int x)
        {
            return new JObject { ["m_Name"] = name, ["m_Rect"] = new JArray(x, 0, 32, 32) };
        }

        static JObject Kept(List<JToken> listed, string name)
        {
            JToken sprite = listed.Single(s => (string)s["m_Name"] == name);
            JObject frame = Frame(name, name == "walk_0" ? 0 : 32);
            frame["m_InternalID"] = sprite["m_InternalID"];
            frame["m_SpriteID"] = sprite["m_SpriteID"];
            return frame;
        }

        // Name -> the id prefabs reference and the frame's x, from the imported sprites.
        static Dictionary<string, KeyValuePair<long, float>> Frames()
        {
            var frames = new Dictionary<string, KeyValuePair<long, float>>();
            foreach (Sprite sprite in AssetDatabase.LoadAllAssetsAtPath(Sheet).OfType<Sprite>())
            {
                string guid;
                long id;
                Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(sprite, out guid, out id));
                frames.Add(sprite.name, new KeyValuePair<long, float>(id, sprite.rect.x));
            }
            return frames;
        }
    }
}
