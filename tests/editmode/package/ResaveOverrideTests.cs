using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // ResaveAsset -dependson=<script> after a field rename: it names the files whose overrides stay under the old name.
    public sealed class ResaveOverrideTests : RunFixture
    {
        const string Thing = Folder + "/Thing.prefab";
        const string Fast = Folder + "/Fast.prefab";
        const string Nest = Folder + "/Nest.prefab";
        const string Level = Folder + "/Level.unity";
        const string Other = Folder + "/Other.unity";

        // Saved before the C# rename: Thing, its variant Fast, Nest and Level that hold an instance and override it. Other
        // overrides only what the class still has.
        void SavedBeforeTheRename()
        {
            Ok("CreateAsset", Spec(@"{'Assets': [
                {'Kind': 'Prefab', 'Path': '" + Thing + @"', 'Root': 'Thing', 'Components': [{'Type': 'RunTestRenamed', 'Properties': {'pace': 3}}]},
                {'Kind': 'PrefabVariant', 'Path': '" + Fast + @"', 'Base': '" + Thing + @"',
                 'Ops': [{'Op': 'Set', 'Path': 'Fast', 'Component': 'RunTestRenamed', 'Properties': {'pace': 4}}]},
                {'Kind': 'Prefab', 'Path': '" + Nest + @"', 'Root': 'Nest',
                 'Ops': [{'Op': 'AddPrefabInstance', 'Prefab': '" + Thing + @"', 'Parent': 'Nest', 'Name': 'Held'},
                         {'Op': 'Set', 'Path': 'Nest/Held', 'Component': 'RunTestRenamed', 'Properties': {'pace': 5}}]},
                {'Kind': 'Scene', 'Path': '" + Level + @"',
                 'Ops': [{'Op': 'AddPrefabInstance', 'Prefab': '" + Fast + @"', 'Name': 'Fast'},
                         {'Op': 'Set', 'Path': 'Fast', 'Component': 'RunTestRenamed', 'Properties': {'pace': 6}}]},
                {'Kind': 'Scene', 'Path': '" + Other + @"',
                 'Ops': [{'Op': 'AddPrefabInstance', 'Prefab': '" + Fast + @"', 'Name': 'Fast'},
                         {'Op': 'Set', 'Path': 'Fast', 'Component': 'RunTestRenamed', 'Properties': {'m_Enabled': false, 'steps': [7, 8]}}]}]}"));
            Rewrite(Thing, "  pace: 3", "  speed: 3");
            foreach (string path in new[] { Fast, Nest, Level })
            {
                Rewrite(path, "propertyPath: pace", "propertyPath: speed");
            }
        }

        static string[] Warnings(RunResult r)
        {
            return r.Lines.Where(l => l.Contains("which has no such field")).ToArray();
        }

        [TestCase("")]
        [TestCase(" -apply")]
        public void NamesEveryFileWithAnOverrideUnderTheOldName(string apply)
        {
            SavedBeforeTheRename();
            string script = ScriptPath<RunTestRenamed>();
            RunResult r = Ok("ResaveAsset", "-dependson=" + script + " -scandir=" + Folder + apply);
            string lines = string.Join("\n", r.Lines.ToArray());
            string[] warnings = Warnings(r);
            foreach (string path in new[] { Fast, Nest, Level })
            {
                Assert.AreEqual(1, warnings.Count(w => w.Contains(path + " overrides speed (now pace) on RunTestRenamed")
                    && w.Contains("RenameField -script=" + script)), path + " is not named once\n" + lines);
            }
            Assert.AreEqual(3, warnings.Length, "Other.unity and Thing.prefab have nothing to lose\n" + lines);
        }

        // The base prefab is outside the scan, the scene's override is found all the same.
        [Test]
        public void FollowsABaseOutsideTheScan()
        {
            SavedBeforeTheRename();
            AssetDatabase.CreateFolder(Folder, "Levels");
            string moved = Folder + "/Levels/Level.unity";
            Assert.IsEmpty(AssetDatabase.MoveAsset(Level, moved));
            string[] warnings = Warnings(Ok("ResaveAsset", "-dependson=" + ScriptPath<RunTestRenamed>() + " -scandir=" + Folder + "/Levels"));
            Assert.AreEqual(1, warnings.Length, string.Join("\n", warnings));
            StringAssert.Contains(moved, warnings[0]);
        }

        // What the warning tells to do keeps every value, and then there is nothing left to warn of.
        [Test]
        public void RenameFieldCarriesTheNamedOverridesOver()
        {
            SavedBeforeTheRename();
            string script = ScriptPath<RunTestRenamed>();
            string resave = "-dependson=" + script + " -scandir=" + Folder;
            Ok("ResaveAsset", resave + " -apply");
            Ok("RenameField", "-script=" + script + " -from=speed -to=pace -scandir=" + Folder + " -apply");
            Assert.IsEmpty(Warnings(Ok("ResaveAsset", resave)));
            Assert.AreEqual(3f, AssetDatabase.LoadAssetAtPath<GameObject>(Thing).GetComponent<RunTestRenamed>().pace);
            Assert.AreEqual(4f, AssetDatabase.LoadAssetAtPath<GameObject>(Fast).GetComponent<RunTestRenamed>().pace);
            Assert.AreEqual(5f, AssetDatabase.LoadAssetAtPath<GameObject>(Nest).GetComponentInChildren<RunTestRenamed>().pace);
            StringAssert.Contains("propertyPath: pace\n      value: 6", Text(Level).Replace("\r\n", "\n"));
        }
    }
}
