using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // RenameField's YAML passes on fixture text: which keys and prefab overrides it renames, and which it leaves.
    public sealed class RenameFieldTests
    {
        const string Script = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        const string Other = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        const string Prefab = "cccccccccccccccccccccccccccccccc";
        const string Variant = "dddddddddddddddddddddddddddddddd";
        const string Scene = "eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee";
        const string Head = "%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n";

        static string Component(long id, string script, string fields)
        {
            return "--- !u!114 &" + id + "\nMonoBehaviour:\n  m_ObjectHideFlags: 0\n  m_Enabled: 1\n"
                + "  m_Script: {fileID: 11500000, guid: " + script + ", type: 3}\n  m_Name: \n  m_EditorClassIdentifier: \n" + fields;
        }

        static string Instance(long id, string source, params string[] overrides)
        {
            string text = "--- !u!1001 &" + id + "\nPrefabInstance:\n  m_ObjectHideFlags: 0\n  serializedVersion: 2\n  m_Modification:\n"
                + "    serializedVersion: 3\n    m_TransformParent: {fileID: 0}\n    m_Modifications:\n";
            foreach (string o in overrides)
            {
                text += o;
            }
            return text + "    m_RemovedComponents: []\n  m_SourcePrefab: {fileID: 100100000, guid: " + source + ", type: 3}\n";
        }

        static string Override(long target, string guid, string path)
        {
            return "    - target: {fileID: " + target + ", guid: " + guid + ", type: 3}\n      propertyPath: " + path
                + "\n      value: 7\n      objectReference: {fileID: 0}\n";
        }

        static Regex Ref
        {
            get { return RenameFieldCommand.ScriptRef(new[] { Script }); }
        }

        static string Rewrite(string text, RenameFieldCommand.Targets targets, out int hits)
        {
            string conflict;
            string result = RenameFieldCommand.Rewrite(text, "hp", "health", Ref, targets, out hits, out conflict);
            Assert.IsNull(conflict);
            return result;
        }

        [Test]
        public void RenamesTopLevelKeyOfTheScriptOnly()
        {
            string text = Head + Component(11400000, Script, "  hp: 5\n  stats:\n    hp: 1\n  hpMax: 9\n")
                + Component(11400002, Other, "  hp: 3\n");
            int hits;
            string result = Rewrite(text, new RenameFieldCommand.Targets(), out hits);
            Assert.AreEqual(1, hits);
            Assert.AreEqual(text.Replace("  hp: 5\n", "  health: 5\n"), result);
        }

        [Test]
        public void KeepsLineEndingsAndTheTextBeforeTheFirstDocument()
        {
            string text = (Head + Component(11400000, Script, "  hp: 5\n")).Replace("\n", "\r\n");
            int hits;
            string result = Rewrite(text, new RenameFieldCommand.Targets(), out hits);
            Assert.AreEqual(1, hits);
            Assert.AreEqual(text.Replace("  hp: 5\r\n", "  health: 5\r\n"), result);
        }

        [Test]
        public void RefusesAnObjectThatAlreadyHasTheNewKey()
        {
            string text = Head + Component(11400000, Script, "  hp: 5\n  health: 6\n");
            int hits;
            string conflict;
            string result = RenameFieldCommand.Rewrite(text, "hp", "health", Ref, new RenameFieldCommand.Targets(), out hits, out conflict);
            Assert.IsNull(result);
            Assert.AreEqual(0, hits);
            StringAssert.Contains("&11400000", conflict);
        }

        [Test]
        public void TextWithoutDocumentsIsLeftAlone()
        {
            int hits;
            Assert.AreEqual("hp: 5\n", Rewrite("hp: 5\n", new RenameFieldCommand.Targets(), out hits));
            Assert.AreEqual(0, hits);
        }

        [Test]
        public void RenamesOverridesThatTargetTheScriptsObjects()
        {
            var targets = new RenameFieldCommand.Targets();
            targets.Scan(Prefab, Head + Component(1234, Script, "  hp: 5\n") + Component(1235, Other, "  hp: 5\n"), Ref);
            targets.Follow();
            string text = Head + Instance(5000, Prefab,
                Override(1234, Prefab, "hp"),
                Override(1234, Prefab, "hp.x"),
                Override(1234, Prefab, "hpMax"),
                Override(1235, Prefab, "hp"));
            int hits;
            string result = Rewrite(text, targets, out hits);
            Assert.AreEqual(2, hits);
            StringAssert.Contains("{fileID: 1234, guid: " + Prefab + ", type: 3}\n      propertyPath: health\n", result);
            StringAssert.Contains("propertyPath: health.x\n", result);
            StringAssert.Contains("propertyPath: hpMax\n", result);
            StringAssert.Contains("{fileID: 1235, guid: " + Prefab + ", type: 3}\n      propertyPath: hp\n", result);
        }

        [Test]
        public void FollowsVariantsAndNestedPrefabsInAnyOrder()
        {
            // The variant holds the prefab as instance &5000, so the component is (1234 ^ 5000) there. The scene
            // overrides it through its instance of the variant. The scene is scanned first.
            long inVariant = (1234L ^ 5000L) & long.MaxValue;
            var targets = new RenameFieldCommand.Targets();
            targets.Scan(Scene, Head + Instance(7000, Variant, Override(inVariant, Variant, "hp")), Ref);
            targets.Scan(Variant, Head + Instance(5000, Prefab), Ref);
            targets.Scan(Prefab, Head + Component(1234, Script, "  hp: 5\n"), Ref);
            targets.Follow();
            Assert.IsTrue(targets.Contains(Variant, inVariant));
            Assert.IsTrue(targets.Contains(Scene, (inVariant ^ 7000L) & long.MaxValue));
            int hits;
            string result = Rewrite(Head + Instance(7000, Variant, Override(inVariant, Variant, "hp")), targets, out hits);
            Assert.AreEqual(1, hits);
            StringAssert.Contains("propertyPath: health\n", result);
        }

        [Test]
        public void FollowsStrippedObjects()
        {
            // A stripped document stands for the source object it names, under its own fileID.
            var targets = new RenameFieldCommand.Targets();
            targets.Scan(Prefab, Head + Component(1234, Script, "  hp: 5\n"), Ref);
            targets.Scan(Variant, Head + "--- !u!114 &888 stripped\nMonoBehaviour:\n  m_CorrespondingSourceObject: {fileID: 1234, guid: "
                + Prefab + ", type: 3}\n  m_PrefabInstance: {fileID: 5000}\n", Ref);
            targets.Follow();
            Assert.IsTrue(targets.Contains(Variant, 888));
            Assert.IsFalse(targets.Contains(Variant, 1234));
        }

        [Test]
        public void LeavesAStrippedComponentsKeysAlone()
        {
            string text = Head + "--- !u!114 &888 stripped\nMonoBehaviour:\n  m_Script: {fileID: 11500000, guid: " + Script + ", type: 3}\n  hp: 5\n";
            int hits;
            Assert.AreEqual(text, Rewrite(text, new RenameFieldCommand.Targets(), out hits));
            Assert.AreEqual(0, hits);
        }

        // Unity quotes a path that ends in a bracket, and wrapped a long target line until 2022.
        [Test]
        public void RenamesQuotedPathsAndWrappedTargets()
        {
            var targets = new RenameFieldCommand.Targets();
            targets.Scan(Prefab, Head + Component(1234, Script, "  hp: 5\n"), Ref);
            targets.Follow();
            foreach (string end in new[] { "\n", "\r\n" })
            {
                string text = (Head + Instance(5000, Prefab,
                    Override(1234, Prefab, "'hp.Array.data[0]'"),
                    Override(1234, Prefab, "'hpMax.Array.data[0]'"),
                    Override(1234, Prefab, "hp.y").Replace(", type: 3}", ",\n        type: 3}"))).Replace("\n", end);
                int hits;
                string result = Rewrite(text, targets, out hits);
                Assert.AreEqual(2, hits);
                Assert.AreEqual(text.Replace("'hp.Array", "'health.Array").Replace(" hp.y", " health.y"), result);
            }
        }
    }

    // RenameField on assets Unity wrote.
    public sealed class RenameFieldRunTests : RunFixture
    {
        const string Thing = Folder + "/Thing.prefab";
        const string Fast = Folder + "/Fast.prefab";
        const string Key = "<Max>k__BackingField";

        void ThingAndItsVariant()
        {
            Ok("CreateAsset", Spec(@"{'Assets': [
                {'Kind': 'Prefab', 'Path': '" + Thing + @"', 'Root': 'Thing', 'Components': [{'Type': 'RunTestRenamed', 'Properties': {'" + Key + @"': 33}}]},
                {'Kind': 'PrefabVariant', 'Path': '" + Fast + @"', 'Base': '" + Thing + @"',
                 'Ops': [{'Op': 'Set', 'Path': 'Fast', 'Component': 'RunTestRenamed', 'Properties': {'" + Key + @"': 44, 'steps': [7, 8]}}]}]}"));
        }

        static RunTestRenamed Load(string path)
        {
            return AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponent<RunTestRenamed>();
        }

        static string Args(string from, string to)
        {
            return "-script=" + ScriptPath<RunTestRenamed>() + " -from=" + from + " -to=" + to + " -scandir=" + Folder;
        }

        // A prefab, a variant, a prefab that nests it, a scene that holds that one, and a prefab of a subclass.
        [Test]
        public void ReachesVariantsNestedPrefabsScenesAndSubclasses()
        {
            string field = Folder + "/Field.prefab", variant = Folder + "/FieldVariant.prefab", holder = Folder + "/FieldHolder.prefab";
            string scene = Folder + "/FieldScene.unity", child = Folder + "/FieldChild.prefab";
            Ok("CreateAsset", Spec(@"{'Assets': [
                {'Kind': 'Prefab', 'Path': '" + field + @"', 'Root': 'Field', 'Components': [{'Type': 'RunTestField', 'Properties': {'health': 7}}]},
                {'Kind': 'Prefab', 'Path': '" + child + @"', 'Root': 'FieldChild', 'Components': [{'Type': 'RunTestFieldChild', 'Properties': {'health': 5}}]},
                {'Kind': 'PrefabVariant', 'Path': '" + variant + @"', 'Base': '" + field + @"',
                 'Ops': [{'Op': 'Set', 'Path': 'FieldVariant', 'Component': 'RunTestField', 'Properties': {'health': 9}}]},
                {'Kind': 'Prefab', 'Path': '" + holder + @"', 'Root': 'Holder',
                 'Ops': [{'Op': 'AddPrefabInstance', 'Parent': 'Holder', 'Prefab': '" + field + @"', 'Name': 'Field'},
                         {'Op': 'Set', 'Path': 'Holder/Field', 'Component': 'RunTestField', 'Properties': {'health': 11}}]},
                {'Kind': 'Scene', 'Path': '" + scene + @"',
                 'Ops': [{'Op': 'AddPrefabInstance', 'Prefab': '" + holder + @"', 'Name': 'Holder'},
                         {'Op': 'Set', 'Path': 'Holder/Field', 'Component': 'RunTestField', 'Properties': {'health': 13}}]}]}"));
            string[] files = { field, variant, holder, scene, child };
            string[] saved = files.Select(Text).ToArray();
            foreach (string own in new[] { field, child })
            {
                Rewrite(own, "  health: ", "  hp: ");
            }
            foreach (string over in new[] { variant, holder, scene })
            {
                Rewrite(over, "propertyPath: health", "propertyPath: hp");
            }
            string[] old = files.Select(Text).ToArray();

            string args = "-script=" + AssetDatabase.AssetPathToGUID(ScriptPath<RunTestField>()) + " -from=hp -to=health -scandir=" + Folder;
            RunResult dry = Ok("RenameField", args);
            CollectionAssert.AreEquivalent(files, dry.Plan.Where(p => (string)p["Action"] == "rewrite").Select(p => (string)p["Path"]).ToArray());
            CollectionAssert.AreEqual(old, files.Select(Text).ToArray(), "the dry run wrote");
            Ok("RenameField", args + " -apply");
            for (int i = 0; i < files.Length; i++)
            {
                Assert.AreEqual(saved[i], Text(files[i]), files[i] + " is not as it was saved with the new name");
            }
            Assert.AreEqual(new[] { 7, 9, 11, 5 }, new[] { field, variant, holder, child }
                .Select(p => AssetDatabase.LoadAssetAtPath<GameObject>(p).GetComponentInChildren<RunTestField>().health).ToArray());
            JToken nested = Export("SceneExport", scene)["Hierarchy"].First(n => n["PrefabInstance"] != null);
            Assert.IsTrue(nested["PrefabInstance"]["Overrides"].Any(o => (string)o["Property"] == "health" && (string)o["Value"] == "13"), nested.ToString());
        }

        [Test]
        public void TakesTheSerializedNameOfAnAutoProperty()
        {
            ThingAndItsVariant();
            // How this Unity spells them, unquoted.
            Rewrite(Thing, "  " + Key + ": 33", "  max: 33");
            Rewrite(Fast, "propertyPath: " + Key, "propertyPath: max");
            RunResult r = Ok("RenameField", Args("max", Key) + " -apply");
            StringAssert.Contains("renamed 2 key(s) in 2 file(s), max to " + Key, string.Join("\n", r.Lines.ToArray()));
            StringAssert.Contains("  " + Key + ": 33", Text(Thing));
            StringAssert.Contains("propertyPath: " + Key, Text(Fast));
            Assert.AreEqual(33f, Load(Thing).Max);
            Assert.AreEqual(44f, Load(Fast).Max);
        }

        [Test]
        public void RenamesFromAnAutoProperty()
        {
            ThingAndItsVariant();
            Rewrite(Thing, "  pace: 1", "  <Pace>k__BackingField: 9");
            Ok("RenameField", Args("<Pace>k__BackingField", "pace") + " -apply");
            Assert.AreEqual(9f, Load(Fast).pace);
        }

        [TestCase("max", "Max", "-to")]
        [TestCase("Max", "pace", "-from")]
        public void APlainNameOfAnAutoPropertyNamesTheFormToUse(string from, string to, string argument)
        {
            RunResult r = Run("RenameField", Args(from, to));
            string lines = string.Join("\n", r.Lines.ToArray());
            Assert.AreEqual(2, r.ExitCode, lines);
            StringAssert.Contains(argument + "=" + Key, lines);
        }

        // The field Max became the auto-property Max: the old name is the plain one.
        [Test]
        public void AFieldThatBecameAnAutoPropertyOfTheSameName()
        {
            ThingAndItsVariant();
            Rewrite(Thing, "  " + Key + ": 33", "  Max: 33");
            Ok("RenameField", Args("Max", Key) + " -apply");
            Assert.AreEqual(33f, Load(Thing).Max);
        }

        [Test]
        public void RenamesTheOverridesOfArrayElements()
        {
            ThingAndItsVariant();
            Rewrite(Thing, "  steps:", "  marks:");
            Rewrite(Fast, "steps.Array", "marks.Array");
            Ok("RenameField", Args("marks", "steps") + " -apply");
            StringAssert.DoesNotContain("marks", Text(Fast));
            Assert.AreEqual(new[] { 7f, 8f }, Load(Fast).steps);
        }

        // A resave with [FormerlySerializedAs] wrote the variant's override again under the new name, which then changed.
        [Test]
        public void AnOverrideAlreadyUnderTheNewNameKeepsItsValue()
        {
            Ok("CreateAsset", Spec(@"{'Assets': [
                {'Kind': 'Prefab', 'Path': '" + Thing + @"', 'Root': 'Thing', 'Components': [{'Type': 'RunTestRenamed', 'Properties': {'pace': 3}}]},
                {'Kind': 'PrefabVariant', 'Path': '" + Fast + @"', 'Base': '" + Thing + @"',
                 'Ops': [{'Op': 'Set', 'Path': 'Fast', 'Component': 'RunTestRenamed', 'Properties': {'pace': 7}}]}]}"));
            string text = Text(Fast);
            string entry = Regex.Match(text, @"    - target: [^\n]*\n(?:        type: 3\}\r?\n)?      propertyPath: pace\r?\n      value: 7\r?\n      objectReference: [^\n]*\n").Value;
            Assert.IsNotEmpty(entry, text);
            string stale = entry.Replace("propertyPath: pace", "propertyPath: speed").Replace("value: 7", "value: 4");
            foreach (string both in new[] { stale + entry, entry + stale })
            {
                Rewrite(Fast, Text(Fast), text.Replace(entry, both));
                Assert.AreEqual(7f, Load(Fast).pace, "before");
                Ok("RenameField", Args("speed", "pace") + " -apply");
                Assert.AreEqual(1, Regex.Matches(Text(Fast), "propertyPath: pace").Count, Text(Fast));
                Assert.AreEqual(7f, Load(Fast).pace);
            }
        }

        // RenameFieldTests.cs holds the old name as a string. RunTestRenamed.cs names speed only in its attribute.
        [TestCase("")]
        [TestCase(" -apply")]
        public void WarnsOfScriptsThatHoldTheOldNameAsAString(string apply)
        {
            const string tests = "Packages/com.alexmah.dotasset.tests";
            string line = Ok("RenameField", "-script=" + ScriptPath<RunTestField>() + " -from=hp -to=health -scandir=" + Folder + "," + tests + apply)
                .Lines.SingleOrDefault(l => l.Contains(tests + "/RenameFieldTests.cs"));
            Assert.IsNotNull(line, "RenameFieldTests.cs is not named");
            StringAssert.Contains("mentions \"hp\" as a string", line);
            RunResult r = Ok("RenameField", Args("speed", "pace") + "," + tests + apply);
            Assert.IsFalse(r.Lines.Any(l => l.Contains("RunTestRenamed.cs mentions")), string.Join("\n", r.Lines.ToArray()));
        }
    }
}
