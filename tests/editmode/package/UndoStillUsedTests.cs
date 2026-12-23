using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // An undo of a run that is not the last must not delete what others use by now, nor bring back a reference to an
    // asset deleted since. Refused in the dry run too, -force goes on with warnings.
    public sealed class UndoStillUsedTests : RunFixture
    {
        const string Blue = Folder + "/Blue.mat";
        const string Ghost = "d07a55e7d07a55e7d07a55e7d07a55e7";
        const string Assembly = "Packages/com.alexmah.dotasset.tests/Runtime/DotAsset.Tests.Runtime.asmdef";

        static string JournalFile(RunResult r)
        {
            return r.Outputs.Select(o => o.Replace('\\', '/')).First(o => o.EndsWith("/journal.json"));
        }

        static string Undo(RunResult r)
        {
            return "-run=" + Path.GetFileName(Path.GetDirectoryName(JournalFile(r)));
        }

        static string Lines(RunResult r)
        {
            return string.Join("\n", r.Lines.ToArray());
        }

        static bool Exists(string path)
        {
            return File.Exists(Absolute(path));
        }

        RunResult CreateBlue()
        {
            return Ok("CreateAsset", Spec("{'Assets': [{'Kind': 'Material', 'Path': '" + Blue + "', 'Properties': {}}]}"));
        }

        RunResult Paint(string material)
        {
            return Ok("EditPrefab", Spec("{'Targets': [{'AssetPath': '" + Crate + "', 'Ops': [{'Op': 'Set', 'Path': 'Crate/Mesh', "
                + "'Component': 'MeshRenderer', 'Properties': {'m_Materials': ['" + material + "']}}]}]}") + " -apply");
        }

        // The dry run and the undo itself both refuse with every part in their lines, and write nothing.
        static void AssertRefused(string undo, params string[] parts)
        {
            foreach (string apply in new[] { string.Empty, " -apply" })
            {
                RunResult r = Run("UndoRun", undo + apply);
                Assert.AreEqual(1, r.ExitCode, Lines(r));
                foreach (string part in parts.Concat(new[] { "add -force", "nothing was restored" }))
                {
                    StringAssert.Contains(part, Lines(r));
                }
                Assert.AreEqual(0, r.Plan.Count, "a refused undo is still planned\n" + Lines(r));
            }
        }

        [Test]
        public void ACreatedAssetInUseByNowStays()
        {
            RunResult create = CreateBlue();
            Paint(Blue);
            AssertRefused(Undo(create), Blue + " is used by " + Crate);
            Assert.IsTrue(Exists(Blue), "the refused undo deleted Blue.mat");

            RunResult forced = Ok("UndoRun", Undo(create) + " -force -apply");
            StringAssert.Contains(Blue + " is used by " + Crate, Lines(forced));
            Assert.IsFalse(Exists(Blue));

            // The undo of that undo mends it.
            Ok("UndoRun", Undo(forced) + " -apply");
            Assert.AreEqual(Blue, MaterialOf(Crate));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void AReferenceToAnAssetDeletedSinceStaysAway(bool byRun)
        {
            CreateBlue();
            string red = AssetDatabase.AssetPathToGUID(Red);
            RunResult paint = Paint(Blue);
            RunResult delete = null;
            if (byRun)
            {
                delete = Ok("DeleteAsset", "-scandir=" + Folder + " -permanent -apply", Red);
            }
            else
            {
                Assert.IsTrue(AssetDatabase.DeleteAsset(Red));
            }
            AssertRefused(Undo(paint), Crate, red);
            Assert.AreEqual(Blue, MaterialOf(Crate), "the refused undo changed the prefab");

            if (byRun)
            {
                Ok("UndoRun", Undo(delete) + " -apply");
                Ok("UndoRun", Undo(paint) + " -apply");
                Assert.AreEqual(Red, MaterialOf(Crate));
                return;
            }
            StringAssert.Contains(red, Lines(Ok("UndoRun", Undo(paint) + " -force -apply")));
            StringAssert.Contains(red, Text(Crate));
        }

        [Test]
        public void ADeletedPrefabWhoseMaterialWentLaterStaysAway()
        {
            RunResult prefabs = Ok("DeleteAsset", "-scandir=" + Folder + " -force -permanent -apply", Scene, Heavy, Crate);
            string red = AssetDatabase.AssetPathToGUID(Red);
            Ok("DeleteAsset", "-scandir=" + Folder + " -permanent -apply", Red);
            AssertRefused(Undo(prefabs), Crate, red);
        }

        [Test]
        public void AReferenceBrokenBeforeTheRunDoesNotCount()
        {
            string ghost = Folder + "/Ghost.prefab";
            var go = new GameObject("Ghost");
            go.AddComponent<RunTestOld>();
            PrefabUtility.SaveAsPrefabAsset(go, ghost);
            Object.DestroyImmediate(go);
            Rewrite(ghost, AssetDatabase.AssetPathToGUID(ScriptPath<RunTestOld>()), Ghost);

            // The repair taken back, and the whole prefab deleted and brought back.
            RunResult clean = Ok("RemoveMissingScripts", "-apply", ghost);
            Assert.IsFalse(Text(ghost).Contains(Ghost));
            StringAssert.DoesNotContain(Ghost, Lines(Ok("UndoRun", Undo(clean) + " -apply")));
            StringAssert.Contains(Ghost, Text(ghost));
            Ok("UndoRun", Undo(Ok("DeleteAsset", "-scandir=" + Folder + " -permanent -apply", ghost)) + " -apply");
            StringAssert.Contains(Ghost, Text(ghost));
        }

        [Test]
        public void MoveDeleteAndDuplicateUndoWithUsers()
        {
            // The users of a moved asset follow its GUID back.
            string moved = Folder + "/Paint/Red2.mat";
            Ok("UndoRun", Undo(Ok("MoveAsset", "-from=" + Red + " -to=" + moved + " -apply")) + " -apply");
            Assert.AreEqual(Red, MaterialOf(Crate));

            RunResult gone = Ok("DeleteAsset", "-scandir=" + Folder + " -force -permanent -apply", Red);
            Ok("UndoRun", Undo(gone) + " -apply");
            Assert.AreEqual(Red, MaterialOf(Crate));

            // A copy carries the bundle name of its original, which is no use of it.
            AssetImporter.GetAtPath(Red).SetAssetBundleNameAndVariant("dotassetundotest", string.Empty);
            try
            {
                Ok("UndoRun", Undo(Ok("DuplicateAsset", "-from=" + Red + " -to=" + Blue + " -apply")) + " -apply");
                Assert.IsFalse(Exists(Blue));
            }
            finally
            {
                AssetImporter.GetAtPath(Red).SetAssetBundleNameAndVariant(string.Empty, string.Empty);
                AssetDatabase.RemoveUnusedAssetBundleNames();
            }
        }

        [Test]
        public void FilesOfTheSameRunDoNotCount()
        {
            // The prefab uses the material and the scene is in the build, all from one run.
            string sub = Folder + "/New";
            RunResult create = Ok("CreateAsset", Spec(@"{'Assets': [
                {'Kind': 'Material', 'Path': '" + sub + @"/M.mat', 'Properties': {}},
                {'Kind': 'Prefab', 'Path': '" + sub + @"/P.prefab', 'Root': 'P', 'Components': ['MeshFilter', 'MeshRenderer'],
                 'Ops': [{'Op': 'Set', 'Path': 'P', 'Component': 'MeshRenderer', 'Properties': {'m_Materials': ['" + sub + @"/M.mat']}}]},
                {'Kind': 'Scene', 'Path': '" + sub + @"/S.unity', 'AddToBuild': true,
                 'Ops': [{'Op': 'AddPrefabInstance', 'Prefab': '" + sub + @"/P.prefab', 'Name': 'P'}]}]}"));
            RunResult undo = Ok("UndoRun", Undo(create) + " -apply");
            Assert.IsFalse(AssetDatabase.IsValidFolder(sub));
            RunResult redo = Ok("UndoRun", Undo(undo) + " -apply");
            Assert.IsTrue(Exists(sub + "/P.prefab"));
            Assert.IsTrue(EditorBuildSettings.scenes.Any(s => s.path == sub + "/S.unity"));
            Ok("UndoRun", Undo(redo) + " -apply");
            Assert.IsFalse(EditorBuildSettings.scenes.Any(s => s.path == sub + "/S.unity"));
        }

        // An Addressables entry of a folder names every file in it, also the one the run just created there.
        [Test]
        public void AnAddressablesFolderUsesNothingANamedAssetIsUsed()
        {
            const string config = "com.unity.addressableassets";
            Object real;
            if (EditorBuildSettings.TryGetConfigObject(config, out real))
            {
                Assert.Ignore("the project has Addressables of its own");
            }
            string made = Folder + "/Loaded/New.mat";
            AssetDatabase.CreateFolder(Folder, "Loaded");
            var group = ScriptableObject.CreateInstance<RunTestAddressables>();
            group.m_SerializeEntries.Add(new RunTestAddressables.Entry { m_GUID = AssetDatabase.AssetPathToGUID(Folder + "/Loaded") });
            AssetDatabase.CreateAsset(group, Folder + "/Group.asset");
            var settings = ScriptableObject.CreateInstance<RunTestAddressables>();
            settings.m_GroupAssets.Add(group);
            AssetDatabase.CreateAsset(settings, Folder + "/Settings.asset");
            EditorBuildSettings.AddConfigObject(config, settings, true);
            try
            {
                string spec = Spec("{'Assets': [{'Kind': 'Material', 'Path': '" + made + "', 'Properties': {}}]}");
                Ok("UndoRun", Undo(Ok("CreateAsset", spec)) + " -apply");
                Assert.IsFalse(Exists(made));

                RunResult create = Ok("CreateAsset", spec);
                RunResult delete = Run("DeleteAsset", string.Empty, made);
                Assert.AreEqual(1, delete.ExitCode, Lines(delete));
                StringAssert.Contains("Addressables group Group", Lines(delete));
                group.m_SerializeEntries.Add(new RunTestAddressables.Entry { m_GUID = AssetDatabase.AssetPathToGUID(made) });
                AssertRefused(Undo(create), made + " is used by Addressables group Group");
            }
            finally
            {
                EditorBuildSettings.RemoveConfigObject(config);
            }
        }

        // An interrupted run and an unfinished rollback must get their files back whatever happened since.
        [TestCase("Interrupted")]
        [TestCase("RollbackIncomplete")]
        public void ARecoveryIsNeverRefused(string mark)
        {
            RunResult create = CreateBlue();
            Paint(Blue);
            JObject json = RunJournal.Load(JournalFile(create));
            json[mark] = true;
            File.WriteAllText(JournalFile(create), json.ToString());
            RunResult undo = Ok("UndoRun", Undo(create) + " -apply");
            StringAssert.Contains(Blue + " is used by " + Crate, Lines(undo));
            Assert.IsFalse(Exists(Blue));
        }

        // The common undo right after a write: no search over the project.
        [Test]
        public void AnEditIsUndoneWithoutASearch()
        {
            RunResult edit = Ok("EditMaterial", Spec("{'Targets': [{'AssetPath': '" + Red + "', 'RenderQueue': 2470}]}") + " -apply");
            StringAssert.DoesNotContain("indexing references", Lines(Ok("UndoRun", Undo(edit) + " -apply")));
        }

        [Test]
        public void UndoSeesAnAssemblyThatNamesACreatedOne()
        {
            string id = "undosafe-" + System.Guid.NewGuid().ToString("N");
            string dir = DotAssetPaths.Combine(RunJournal.Root, id);
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(DotAssetPaths.Combine(dir, RunJournal.FileName), new JObject
                {
                    ["Id"] = id,
                    ["Seq"] = 0,
                    ["RunName"] = "DuplicateAsset",
                    ["Entries"] = new JArray(JObject.FromObject(new RunJournal.Entry { Path = Assembly, Existed = false, After = RunJournal.Hash(Assembly) })),
                }.ToString());
                RunResult r = Run("UndoRun", "-run=" + id);
                Assert.AreEqual(1, r.ExitCode, Lines(r));
                StringAssert.Contains(Assembly + " is used by Packages/com.alexmah.dotasset.tests/DotAsset.Tests.asmdef", Lines(r));
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }
    }
}
