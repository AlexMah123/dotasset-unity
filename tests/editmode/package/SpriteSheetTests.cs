using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // A sprite's id is what a prefab references. Texture.Sprites keeps it by name. In a raw sprite list it stays with
    // the position, so a raw list that would hand a sprite another one's id is refused.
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
                'Texture': {'TextureType': 'Sprite', 'SpriteMode': 'Multiple',
                  'Sprites': {'Grid': {'CellSize': [32, 32]}, 'Name': 'walk_{0}', 'Pivot': [0.5, 0]}}}]}") + " -apply");

            List<Sprite> sprites = AssetDatabase.LoadAllAssetsAtPath(Sheet).OfType<Sprite>().OrderBy(x => x.name).ToList();
            CollectionAssert.AreEqual(new[] { "walk_0", "walk_1", "walk_2" }, sprites.Select(x => x.name).ToArray());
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
        public void TheExportPrintsALargeIdAsText()
        {
            Ok("EditImporter", FirstSlicing() + " -apply");
            List<JToken> listed = Export("ImporterExport", Sheet, "-full").SelectTokens("..m_Sprites[*]").ToList();
            JObject walk2 = Frame("walk_2", 64);
            walk2["m_InternalID"] = 3397986706979762117;
            walk2["m_SpriteID"] = "0123456789abcdef0123456789abcdef";
            Ok("EditImporter", Slicing(Kept(listed, "walk_0"), Kept(listed, "walk_1"), walk2) + " -apply");

            listed = Export("ImporterExport", Sheet, "-full").SelectTokens("..m_Sprites[*]").ToList();
            JToken id = listed.Single(s => (string)s["m_Name"] == "walk_2")["m_InternalID"];
            Assert.AreEqual(JTokenType.String, id.Type);
            Assert.AreEqual("3397986706979762117", (string)id);
            Assert.AreEqual(3397986706979762117, Frames()["walk_2"].Key);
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

        [Test]
        public void AGridIsSliced()
        {
            string sheet = NewSheet("Walk", 64, 64);
            Ok("EditImporter", Sprites(sheet, WalkGrid) + " -apply");

            // From the top left, row by row, in pixels from the bottom left.
            Assert.AreEqual("walk_0 0,32 32x32 | walk_1 32,32 32x32 | walk_2 0,0 32x32 | walk_3 32,0 32x32", Listed(sheet));
            Assert.AreEqual(new Vector2(16, 0), Imported(sheet, "walk_1").pivot);
            Dictionary<string, string> ids = Ids(sheet);
            Assert.AreEqual(4, ids.Values.Distinct().Count());
            foreach (string id in ids.Values)
            {
                StringAssert.IsMatch("^-?[1-9][0-9]* [0-9a-f]{32}$", id);
            }
        }

        [TestCase("{'Grid': {'Count': [2, 1], 'Offset': [4, 2], 'Padding': [2, 0]}}", "Walk_0 4,0 29x30 | Walk_1 35,0 29x30")]
        [TestCase("{'Grid': {'CellSize': [16, 8], 'Offset': [4, 2], 'Padding': [2, 1]}, 'Name': 'c{0}'}",
            "c0 4,22 16x8 | c1 22,22 16x8 | c2 40,22 16x8 | c3 4,13 16x8 | c4 22,13 16x8 | c5 40,13 16x8 | c6 4,4 16x8 | c7 22,4 16x8 | c8 40,4 16x8")]
        [TestCase("{'Grid': {'CellSize': [40, 32]}}", "Walk_0 0,0 40x32")]
        public void AGridHoldsWholeCells(string sprites, string expected)
        {
            string sheet = NewSheet("Walk", 64, 32);
            Ok("EditImporter", Sprites(sheet, sprites) + " -apply");
            Assert.AreEqual(expected, Listed(sheet));
            Sprite first = Imported(sheet, expected.Substring(0, expected.IndexOf(' ')));
            Assert.AreEqual(first.rect.size / 2, first.pivot);
        }

        [Test]
        public void SlicingAgainKeepsThePrefabsFrame()
        {
            string sheet = NewSheet("Walk", 64, 64);
            Ok("EditImporter", Sprites(sheet, WalkGrid) + " -apply");
            Dictionary<string, string> ids = Ids(sheet);
            UseSprite(sheet, "walk_1");
            byte[] prefab = File.ReadAllBytes(Absolute(User));

            // One row more, below the others.
            NewSheet("Walk", 64, 96);
            Ok("EditImporter", Sprites(sheet, WalkGrid) + " -apply");

            Assert.AreEqual("walk_0 0,64 32x32 | walk_1 32,64 32x32 | walk_2 0,32 32x32 | walk_3 32,32 32x32 | walk_4 0,0 32x32 | walk_5 32,0 32x32",
                Listed(sheet));
            AssertUsed(sheet, "walk_1", new Rect(32, 64, 32, 32), ids["walk_1"]);
            Dictionary<string, string> after = Ids(sheet);
            Assert.AreEqual(6, after.Values.Distinct().Count());
            CollectionAssert.IsSubsetOf(ids, after);
            CollectionAssert.AreEqual(prefab, File.ReadAllBytes(Absolute(User)));
        }

        [Test]
        public void AnotherOrderWithASpriteInFrontKeepsTheReferences()
        {
            string sheet = NewSheet("Walk", 64, 64);
            Ok("EditImporter", Sprites(sheet, WalkGrid) + " -apply");
            Dictionary<string, string> ids = Ids(sheet);
            UseSprite(sheet, "walk_1");

            Ok("EditImporter", Sprites(sheet, @"[{'Name': 'new', 'Rect': [0, 0, 8, 8]}, {'Name': 'walk_3'}, {'Name': 'walk_1'},
                {'Name': 'walk_0'}, {'Name': 'walk_2'}]") + " -apply");

            Assert.AreEqual("new 0,0 8x8 | walk_3 32,0 32x32 | walk_1 32,32 32x32 | walk_0 0,32 32x32 | walk_2 0,0 32x32", Listed(sheet));
            CollectionAssert.IsSubsetOf(ids, Ids(sheet));
            AssertUsed(sheet, "walk_1", new Rect(32, 32, 32, 32), ids["walk_1"]);
        }

        // The order alone is a change too, and the plan says so.
        [Test]
        public void AnotherOrderAloneIsPlannedAndSaved()
        {
            string sheet = NewSheet("Walk", 64, 32);
            Ok("EditImporter", Sprites(sheet, WalkGrid) + " -apply");
            Dictionary<string, string> ids = Ids(sheet);
            string spec = Sprites(sheet, "[{'Name': 'walk_1'}, {'Name': 'walk_0'}]");
            JObject plan = Ok("EditImporter", spec).Plan.Single(p => p["Property"] != null);
            Assert.AreEqual("Texture.Sprites", (string)plan["Property"]);
            Ok("EditImporter", spec + " -apply");
            Assert.AreEqual("walk_1 32,0 32x32 | walk_0 0,0 32x32", Listed(sheet));
            CollectionAssert.AreEquivalent(ids, Ids(sheet));
        }

        [Test]
        public void ARenamedSpriteKeepsItsReferences()
        {
            string sheet = NewSheet("Walk", 64, 64);
            Ok("EditImporter", Sprites(sheet, WalkGrid) + " -apply");
            string id = Ids(sheet)["walk_1"];
            UseSprite(sheet, "walk_1");
            string spec = Sprites(sheet, "[{'Name': 'walk_0'}, {'Name': 'run', 'OldName': 'walk_1'}, {'Name': 'walk_2'}, {'Name': 'walk_3'}]");
            RunResult r = Ok("EditImporter", spec + " -apply");
            StringAssert.DoesNotContain("is gone", string.Join("\n", r.Lines.ToArray()));
            AssertUsed(sheet, "run", new Rect(32, 32, 32, 32), id);
            // The old name is dead in the .meta too, and the same spec again is no error.
            StringAssert.DoesNotContain("walk_1", Text(sheet + ".meta"));
            LeftAlone(sheet, spec);

            // The old name comes back as another sprite.
            Ok("EditImporter", Sprites(sheet, "[{'Name': 'walk_1', 'Rect': [0, 0, 8, 8]}, {'Name': 'run'}]") + " -apply");
            Assert.AreNotEqual(id, Ids(sheet)["walk_1"]);
            AssertUsed(sheet, "run", new Rect(32, 32, 32, 32), id);
        }

        [Test]
        public void AnUndoPutsTheSheetBack()
        {
            string sheet = NewSheet("Walk", 64, 64);
            Ok("EditImporter", Sprites(sheet, WalkGrid) + " -apply");
            string id = Ids(sheet)["walk_1"];
            UseSprite(sheet, "walk_1");
            byte[] meta = File.ReadAllBytes(Absolute(sheet + ".meta"));

            RunResult r = Ok("EditImporter", Sprites(sheet, "[{'Name': 'x', 'Rect': [0, 0, 8, 8]}, {'Name': 'run', 'OldName': 'walk_1', 'Rect': [0, 0, 16, 16]}]") + " -apply");
            AssertUsed(sheet, "run", new Rect(0, 0, 16, 16), id);
            string journal = r.Outputs.Select(o => o.Replace('\\', '/')).First(o => o.EndsWith("/journal.json"));
            Ok("UndoRun", "-run=" + Path.GetFileName(Path.GetDirectoryName(journal)) + " -apply");

            CollectionAssert.AreEqual(meta, File.ReadAllBytes(Absolute(sheet + ".meta")));
            AssertUsed(sheet, "walk_1", new Rect(32, 32, 32, 32), id);
        }

        [Test]
        public void ADryRunPlansEachSpriteAndWritesNothing()
        {
            string sheet = NewSheet("Walk", 64, 32);
            Ok("EditImporter", Sprites(sheet, WalkGrid) + " -apply");
            byte[] meta = File.ReadAllBytes(Absolute(sheet + ".meta"));
            RunResult r = Ok("EditImporter", Sprites(sheet, "[{'Name': 'walk_0', 'Rect': [0, 0, 16, 32]}, {'Name': 'jump', 'Rect': [32, 0, 8, 8], 'Border': [1, 2, 3, 4]}]"));

            Dictionary<string, JObject> plan = r.Plan.Where(p => p["Property"] != null).ToDictionary(p => (string)p["Property"]);
            CollectionAssert.AreEquivalent(new[] { "Texture.Sprites.walk_0", "Texture.Sprites.walk_1", "Texture.Sprites.jump" }, plan.Keys);
            Assert.AreEqual("[0,0,32,32]", Compact(plan["Texture.Sprites.walk_0"]["Before"]["Rect"]));
            Assert.AreEqual("[0,0,16,32]", Compact(plan["Texture.Sprites.walk_0"]["After"]["Rect"]));
            Assert.AreEqual(JTokenType.Null, plan["Texture.Sprites.walk_1"]["After"].Type);
            Assert.AreEqual(JTokenType.Null, plan["Texture.Sprites.jump"]["Before"].Type);
            Assert.AreEqual("{'Name':'jump','Rect':[32,0,8,8],'Pivot':[0.5,0.5],'Border':[1,2,3,4]}",
                Compact(plan["Texture.Sprites.jump"]["After"]).Replace('"', '\''));
            StringAssert.Contains("walk_1 is gone, references to it break", string.Join("\n", r.Lines.ToArray()));
            CollectionAssert.AreEqual(meta, File.ReadAllBytes(Absolute(sheet + ".meta")));
            Assert.AreEqual("walk_0 0,0 32x32 | walk_1 32,0 32x32", Listed(sheet));
        }

        [TestCase("[{'Name': 'a', 'Rect': [0, 0, 8, 8]}, {'Name': 'a', 'Rect': [8, 0, 8, 8]}]", "'a' is in the list twice")]
        [TestCase("[{'Name': 'a', 'Rect': [40, 0, 32, 32]}]", "outside the image, 64 x 32")]
        [TestCase("[{'Name': 'a', 'Rect': [0, -1, 32, 32]}]", "outside the image, 64 x 32")]
        [TestCase("[{'Name': 'a', 'Rect': [0, 0, 0, 32]}]", "has no size")]
        [TestCase("[{'Name': 'a', 'Rect': [0, 0, 32]}]", "Rect")]
        [TestCase("[{'Name': 'a'}]", "is new and needs a Rect")]
        [TestCase("[{'Rect': [0, 0, 8, 8]}]", "needs a Name")]
        [TestCase("[{'Name': 'a', 'OldName': 'nope', 'Rect': [0, 0, 8, 8]}]", "no sprite 'nope'")]
        [TestCase("[{'Name': 'walk_0', 'OldName': 'walk_1'}]", "'walk_0' is in the sheet already")]
        [TestCase("[{'Name': 'a', 'OldName': 'walk_1'}, {'Name': 'walk_1'}]", "'walk_1' is used twice")]
        [TestCase("[{'Name': 'a', 'OldName': 'walk_1'}, {'Name': 'b', 'OldName': 'walk_1'}]", "'walk_1' is used twice")]
        [TestCase("{'Grid': {'CellSize': [65, 32]}}", "no whole cell")]
        [TestCase("{'Grid': {'CellSize': [0, 32]}}", "CellSize")]
        [TestCase("{'Grid': {'CellSize': [32, 32], 'Padding': [-40, 0]}}", "Padding")]
        [TestCase("{'Grid': {'CellSize': [32, 32], 'Count': [2, 1]}}", "either CellSize or Count")]
        [TestCase("{'Grid': {}}", "either CellSize or Count")]
        [TestCase("{'Grid': {'CellSize': [32, 32]}, 'Name': 'walk'}", "{0}")]
        public void ABadListFailsTheTarget(string sprites, string message)
        {
            string sheet = NewSheet("Walk", 64, 32);
            Ok("EditImporter", Sprites(sheet, WalkGrid) + " -apply");
            FailsUntouched(sheet, Sprites(sheet, sprites), message);
        }

        [TestCase("'nope'")]
        [TestCase("['walk_0']")]
        [TestCase("{'Cells': 2}")]
        [TestCase("{'Grid': [32, 32]}")]
        [TestCase("{'Name': 'walk_{0}'}")]
        [TestCase("{'Grid': {'Size': [32, 32]}}")]
        [TestCase("[{'Name': 'a', 'Id': 3}]")]
        public void AnotherShapeIsRefused(string sprites)
        {
            string sheet = NewSheet("Walk", 64, 32);
            RunResult r = Run("EditImporter", Sprites(sheet, sprites) + " -apply");
            Assert.AreEqual(2, r.ExitCode, string.Join("\n", r.Lines.ToArray()));
            StringAssert.Contains("Texture.Sprites", string.Join("\n", r.Lines.ToArray()));
        }

        [Test]
        public void ASingleSpriteHasNoList()
        {
            string sheet = NewSheet("Walk", 64, 32);
            FailsUntouched(sheet, Spec("{'Targets': [{'AssetPath': '" + sheet + "', 'Texture': {'TextureType': 'Sprite', 'SpriteMode': 'Single', 'Sprites': "
                + WalkGrid + "}}]}"), "Multiple");
        }

        [Test]
        public void TheExportFeedsBackUnchanged()
        {
            string sheet = NewSheet("Walk", 64, 32);
            Assert.IsNull(Export("ImporterExport", sheet)["Summary"]["Sprites"]);
            string grid = Sprites(sheet, WalkGrid);
            Ok("EditImporter", grid + " -apply");
            LeftAlone(sheet, grid);

            var summary = (JObject)Export("ImporterExport", sheet)["Summary"];
            Assert.AreEqual("{'Name':'walk_1','Rect':[32,0,32,32],'Pivot':[0.5,0],'Border':[0,0,0,0]}", Compact(summary["Sprites"][1]).Replace('"', '\''));
            LeftAlone(sheet, Spec(new JObject { ["Targets"] = new JArray(new JObject { ["AssetPath"] = sheet, ["Texture"] = summary }) }.ToString()));
        }

        // Only the given fields change, and a new sprite takes nothing from its neighbour.
        [Test]
        public void AnExistingSpriteKeepsItsOutline()
        {
            string sheet = NewSheet("Walk", 64, 32);
            Ok("EditImporter", Sprites(sheet, WalkGrid) + " -apply");
            AssetImporter importer = AssetImporter.GetAtPath(sheet);
            var so = new SerializedObject(importer);
            SerializedProperty outline = Element(so, "walk_1").FindPropertyRelative("m_Outline");
            outline.arraySize = 1;
            outline.GetArrayElementAtIndex(0).arraySize = 3;
            outline.GetArrayElementAtIndex(0).GetArrayElementAtIndex(1).vector2Value = new Vector2(7, 9);
            Element(so, "walk_1").FindPropertyRelative("m_Alignment").intValue = 7;
            so.ApplyModifiedPropertiesWithoutUndo();
            importer.SaveAndReimport();

            Ok("EditImporter", Sprites(sheet, "[{'Name': 'walk_1', 'Border': [1, 1, 1, 1]}, {'Name': 'a', 'Rect': [0, 0, 8, 8]}, {'Name': 'walk_0'}, {'Name': 'b', 'Rect': [0, 0, 8, 8]}]") + " -apply");

            so = new SerializedObject(AssetImporter.GetAtPath(sheet));
            Assert.AreEqual(new Vector2(7, 9), Element(so, "walk_1").FindPropertyRelative("m_Outline").GetArrayElementAtIndex(0).GetArrayElementAtIndex(1).vector2Value);
            Assert.AreEqual(7, Element(so, "walk_1").FindPropertyRelative("m_Alignment").intValue);
            foreach (string name in new[] { "a", "b", "walk_0" })
            {
                Assert.AreEqual(0, Element(so, name).FindPropertyRelative("m_Outline").arraySize, name);
            }
            Assert.AreEqual("[0,0,0,0]", Compact(Export("ImporterExport", sheet)["Summary"]["Sprites"][3]["Border"]));
        }

        // Rects count in source pixels, also when the import is smaller, and the default name takes the file's.
        [Test]
        public void ASmallImportOfAFileWithASpace()
        {
            string sheet = NewSheet("Walk cycle", 64, 64);
            string spec = Sprites(sheet, "{'Grid': {'CellSize': [32, 32]}}", 32);
            Ok("EditImporter", spec + " -apply");
            Assert.AreEqual(32, AssetDatabase.LoadAssetAtPath<Texture2D>(sheet).width);
            Assert.AreEqual("Walk cycle_0 0,32 32x32 | Walk cycle_1 32,32 32x32 | Walk cycle_2 0,0 32x32 | Walk cycle_3 32,0 32x32", Listed(sheet));
            LeftAlone(sheet, spec);
            string id = Ids(sheet)["Walk cycle_1"];
            UseSprite(sheet, "Walk cycle_1");
            Ok("EditImporter", Sprites(sheet, "[{'Name': 'Walk cycle_3'}, {'Name': 'Walk cycle_1'}]", 32) + " -apply");
            // The imported sprite counts in the smaller texture's pixels.
            AssertUsed(sheet, "Walk cycle_1", new Rect(16, 16, 16, 16), id);
        }

        // Sheets sliced by the Sprite Editor or an older Unity also list id -> name at the top of the .meta.
        [Test]
        public void TheIdTableOfAnOlderSheetFollowsARename()
        {
            string sheet = NewSheet("Walk", 64, 32);
            Ok("EditImporter", Sprites(sheet, WalkGrid) + " -apply");
            Dictionary<string, string> ids = Ids(sheet);
            var so = new SerializedObject(AssetImporter.GetAtPath(sheet));
            SerializedProperty table = so.FindProperty("m_InternalIDToNameTable");
            table.arraySize = ids.Count;
            for (int i = 0; i < ids.Count; i++)
            {
                SerializedProperty row = table.GetArrayElementAtIndex(i);
                row.FindPropertyRelative("first.first").intValue = 213;
                row.FindPropertyRelative("first.second").longValue = long.Parse(ids["walk_" + i].Split(' ')[0]);
                row.FindPropertyRelative("second").stringValue = "walk_" + i;
            }
            so.ApplyModifiedPropertiesWithoutUndo();
            AssetImporter.GetAtPath(sheet).SaveAndReimport();
            StringAssert.Contains("second: walk_1", Text(sheet + ".meta"));
            UseSprite(sheet, "walk_1");

            Ok("EditImporter", Sprites(sheet, "[{'Name': 'run', 'OldName': 'walk_1'}]") + " -apply");

            AssertUsed(sheet, "run", new Rect(32, 0, 32, 32), ids["walk_1"]);
            string meta = Text(sheet + ".meta");
            StringAssert.Contains("second: run", meta);
            StringAssert.DoesNotContain("walk_", meta);
        }

        // A .meta that holds no ids (0) still has sprites in use, by the id Unity imported them with.
        [Test]
        public void ASheetWithoutStoredIdsKeepsItsReferences()
        {
            string sheet = NewSheet("Walk", 64, 32);
            Ok("EditImporter", Sprites(sheet, WalkGrid) + " -apply");
            string id = Ids(sheet)["walk_1"].Split(' ')[0];
            UseSprite(sheet, "walk_1");
            // In memory only, saved it would get its ids back from the name table.
            var so = new SerializedObject(AssetImporter.GetAtPath(sheet));
            Element(so, "walk_1").FindPropertyRelative("m_InternalID").longValue = 0;
            so.ApplyModifiedPropertiesWithoutUndo();
            JToken spec = JToken.Parse("[{'Name': 'run', 'OldName': 'walk_1'}]");

            Assert.IsNull(SpriteSheet.Apply((TextureImporter)AssetImporter.GetAtPath(sheet), spec, new List<JObject>(), new List<string>()));
            AssetImporter.GetAtPath(sheet).SaveAndReimport();

            Assert.AreEqual(id, Ids(sheet)["run"].Split(' ')[0]);
            AssertUsed(sheet, "run", new Rect(32, 0, 32, 32), Ids(sheet)["run"]);
        }

        // A raw list written before the guard gave two sprites one id. The first keeps it, the plan shows the other's.
        [Test]
        public void ASharedIdIsTakenApart()
        {
            string sheet = NewSheet("Walk", 64, 32);
            Ok("EditImporter", Sprites(sheet, WalkGrid) + " -apply");
            Dictionary<string, string> ids = Ids(sheet);
            var so = new SerializedObject(AssetImporter.GetAtPath(sheet));
            Element(so, "walk_1").FindPropertyRelative("m_InternalID").longValue = long.Parse(ids["walk_0"].Split(' ')[0]);
            so.ApplyModifiedPropertiesWithoutUndo();
            AssetImporter.GetAtPath(sheet).SaveAndReimport();

            RunResult r = Ok("EditImporter", Sprites(sheet, WalkGrid) + " -apply");
            Assert.IsNotEmpty(r.Outputs);
            Dictionary<string, string> after = Ids(sheet);
            Assert.AreEqual(ids["walk_0"], after["walk_0"]);
            Assert.AreNotEqual(after["walk_0"].Split(' ')[0], after["walk_1"].Split(' ')[0]);
        }

        // As in the export, many JSON readers round it as a number.
        [Test]
        public void ThePlanPrintsALargeIdAsText()
        {
            string sheet = NewSheet("Walk", 64, 32);
            Ok("EditImporter", Sprites(sheet, WalkGrid) + " -apply");
            var so = new SerializedObject(AssetImporter.GetAtPath(sheet));
            foreach (string sprite in new[] { "walk_0", "walk_1" })
            {
                Element(so, sprite).FindPropertyRelative("m_InternalID").longValue = 3397986706979762117;
            }
            so.ApplyModifiedPropertiesWithoutUndo();
            AssetImporter.GetAtPath(sheet).SaveAndReimport();

            JObject change = Ok("EditImporter", Sprites(sheet, WalkGrid)).Plan.Single(p => ((string)p["Property"] ?? string.Empty).EndsWith(".m_InternalID"));
            Assert.AreEqual(JTokenType.String, change["Before"].Type, change.ToString());
            Assert.AreEqual("3397986706979762117", (string)change["Before"]);
        }

        const string WalkGrid = "{'Grid': {'CellSize': [32, 32], 'Offset': [0, 0], 'Padding': [0, 0]}, 'Name': 'walk_{0}', 'Pivot': [0.5, 0]}";
        const string User = Folder + "/User.prefab";
        const string Item = Folder + "/Item.asset";

        // Writes the image and imports it, over the old one when there is one.
        static string NewSheet(string name, int width, int height)
        {
            string path = Folder + "/" + name + ".png";
            var texture = new Texture2D(width, height);
            File.WriteAllBytes(Absolute(path), texture.EncodeToPNG());
            Object.DestroyImmediate(texture);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            return path;
        }

        string Sprites(string sheet, string sprites, int maxSize = 2048)
        {
            return Spec("{'Targets': [{'AssetPath': '" + sheet + "', 'Texture': {'Sprites': " + sprites
                + ", 'MaxSize': " + maxSize + ", 'TextureType': 'Sprite', 'SpriteMode': 'Multiple'}}]}");
        }

        // A prefab and a ScriptableObject that show the sprite, saved.
        static void UseSprite(string sheet, string name)
        {
            var root = new GameObject("User", typeof(SpriteRenderer));
            root.GetComponent<SpriteRenderer>().sprite = Imported(sheet, name);
            PrefabUtility.SaveAsPrefabAsset(root, User);
            Object.DestroyImmediate(root);
            var item = ScriptableObject.CreateInstance<ItemDefinition>();
            item.icon = Imported(sheet, name);
            AssetDatabase.CreateAsset(item, Item);
            AssetDatabase.SaveAssetIfDirty(item);
        }

        // The ids in the .meta, the id in both files on disk, and the sprite both show once loaded from there again.
        static void AssertUsed(string sheet, string name, Rect rect, string id)
        {
            Assert.AreEqual(id, Ids(sheet)[name]);
            string reference = "{fileID: " + id.Split(' ')[0] + ", guid: " + AssetDatabase.AssetPathToGUID(sheet) + ", type: 3}";
            foreach (string user in new[] { User, Item })
            {
                StringAssert.Contains(reference, Text(user));
                AssetDatabase.ImportAsset(user, ImportAssetOptions.ForceUpdate);
            }
            foreach (Sprite shown in new[]
            {
                AssetDatabase.LoadAssetAtPath<GameObject>(User).GetComponent<SpriteRenderer>().sprite,
                AssetDatabase.LoadAssetAtPath<ItemDefinition>(Item).icon,
            })
            {
                Assert.IsTrue(shown != null, "the reference is broken");
                Assert.AreEqual(name, shown.name);
                Assert.AreEqual(rect, shown.rect);
            }
        }

        static Sprite Imported(string sheet, string name)
        {
            return AssetDatabase.LoadAllAssetsAtPath(sheet).OfType<Sprite>().Single(s => s.name == name);
        }

        static SerializedProperty Element(SerializedObject so, string name)
        {
            SerializedProperty sprites = so.FindProperty("m_SpriteSheet.m_Sprites");
            return Enumerable.Range(0, sprites.arraySize).Select(i => sprites.GetArrayElementAtIndex(i))
                .Single(p => p.FindPropertyRelative("m_Name").stringValue == name);
        }

        // Name -> "internalID spriteID", from the .meta on disk.
        static Dictionary<string, string> Ids(string sheet)
        {
            string text = Text(sheet + ".meta");
            text = text.Substring(text.IndexOf("  spriteSheet:"));
            return System.Text.RegularExpressions.Regex.Matches(text, @"\n      name: (.+?)\r?\n[\s\S]*?\n      spriteID: (\w*)\r?\n      internalID: (-?\d+)")
                .Cast<System.Text.RegularExpressions.Match>()
                .ToDictionary(m => m.Groups[1].Value, m => m.Groups[3].Value + " " + m.Groups[2].Value);
        }

        // "name x,y WxH | ..." in list order, from the importer.
        static string Listed(string sheet)
        {
            SerializedProperty sprites = new SerializedObject(AssetImporter.GetAtPath(sheet)).FindProperty("m_SpriteSheet.m_Sprites");
            return string.Join(" | ", Enumerable.Range(0, sprites.arraySize).Select(i => sprites.GetArrayElementAtIndex(i)).Select(p =>
            {
                Rect r = p.FindPropertyRelative("m_Rect").rectValue;
                return p.FindPropertyRelative("m_Name").stringValue + " " + r.x + "," + r.y + " " + r.width + "x" + r.height;
            }).ToArray());
        }

        static string Compact(JToken token)
        {
            return token.ToString(Newtonsoft.Json.Formatting.None).Replace(".0,", ",").Replace(".0]", "]");
        }

        void LeftAlone(string sheet, string spec)
        {
            byte[] meta = File.ReadAllBytes(Absolute(sheet + ".meta"));
            RunResult r = Ok("EditImporter", spec + " -apply");
            StringAssert.Contains("already has these settings", string.Join("\n", r.Lines.ToArray()));
            CollectionAssert.AreEqual(meta, File.ReadAllBytes(Absolute(sheet + ".meta")));
        }

        static void FailsUntouched(string sheet, string spec, string message)
        {
            byte[] meta = File.ReadAllBytes(Absolute(sheet + ".meta"));
            foreach (string args in new[] { spec, spec + " -apply" })
            {
                RunResult r = Run("EditImporter", args);
                string lines = string.Join("\n", r.Lines.ToArray());
                Assert.AreEqual(1, r.ExitCode, lines);
                CollectionAssert.Contains(r.FailedTargets, sheet, lines);
                StringAssert.Contains(message, lines);
            }
            CollectionAssert.AreEqual(meta, File.ReadAllBytes(Absolute(sheet + ".meta")));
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
                StringAssert.Contains("Texture.Sprites", lines);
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
