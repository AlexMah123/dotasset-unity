using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DotAsset.Tests
{
    // The rollback RunDispatcher does when a target of an atomic run fails: two targets, the first one written, the
    // second one failing. Atomic, the first is back as it was and no journal is left. Not atomic, it stays written,
    // which also shows the first target was written before the rollback undid it.
    public sealed class AtomicRollbackTests : RunFixture
    {
        const string Missing = Folder + "/Missing.mat";

        static void AssertFailed(RunResult r, string what)
        {
            Assert.AreEqual(1, r.ExitCode, what + "\n" + string.Join("\n", r.Lines.ToArray()));
        }

        static void AssertNoJournal(RunResult r)
        {
            Assert.IsFalse(r.Outputs.Any(o => o.EndsWith("journal.json")), "a rolled back run kept its journal: " + string.Join(", ", r.Outputs));
        }

        [Test]
        public void MigrateRunIsAtomicByDefault()
        {
            string before = Text(Red);
            string args = "-from=_Color -to=_DotAssetTint -apply";
            RunResult atomic = Run("RenameShaderProperty", args, Red, Missing);
            AssertFailed(atomic, "a missing second target");
            Assert.AreEqual(before, Text(Red), "the failed Migrate run left Red.mat renamed");
            AssertNoJournal(atomic);

            AssertFailed(Run("RenameShaderProperty", args + " -atomic=false", Red, Missing), "-atomic=false with a missing target");
            Assert.AreNotEqual(before, Text(Red), "with -atomic=false the target that worked was not written");
        }

        [Test]
        public void EditRunRollsBackWithAtomic()
        {
            string before = Text(Red);
            string spec = Spec(@"{'Targets': [{'AssetPath': '" + Red + @"', 'RenderQueue': 2450},
                {'AssetPath': '" + Missing + @"', 'RenderQueue': 2450}]}");
            RunResult atomic = Run("EditMaterial", spec + " -apply -atomic");
            AssertFailed(atomic, "a missing second target");
            Assert.AreEqual(before, Text(Red), "the failed -atomic Edit run left Red.mat written");
            Assert.AreNotEqual(2450, AssetDatabase.LoadAssetAtPath<Material>(Red).renderQueue, "the loaded Red.mat kept the queue");
            AssertNoJournal(atomic);

            AssertFailed(Run("EditMaterial", spec + " -apply"), "without -atomic, a missing target");
            Assert.AreEqual(2450, AssetDatabase.LoadAssetAtPath<Material>(Red).renderQueue, "without -atomic the target that worked was not written");
        }

        const string Blue = Folder + "/Blue.mat";
        const string Late = Folder + "/Zed.prefab";
        Scene open;

        [TearDown]
        public void CloseTheScene()
        {
            SceneSession.SavedOpenScenes.Clear();
            if (open.IsValid())
            {
                EditorSceneManager.CloseScene(open, true);
            }
            open = default(Scene);
        }

        // Red to Blue in Crate.prefab, then in the open scene, then in Zed.prefab, with held in another program's hands.
        RunResult RemapWithHeld(string held)
        {
            AssetDatabase.CopyAsset(Red, Blue);
            AssetDatabase.CopyAsset(Crate, Late);
            Ok("EditScene", Spec("{'Targets': [{'AssetPath': '" + Scene + "', 'Ops': [{'Op': 'AddGameObject', 'Name': 'Ball',"
                + " 'Components': [{'Type': 'MeshRenderer', 'Properties': {'m_Materials': ['" + Red + "']}}]}]}]}") + " -apply");
            open = EditorSceneManager.OpenScene(Scene, OpenSceneMode.Additive);
            using (new FileStream(Absolute(held), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                return Run("RemapReference", "-from=" + Red + " -to=" + Blue + " -scandir=" + Folder + " -apply");
            }
        }

        static string Lines(RunResult r)
        {
            return string.Join("\n", r.Lines.ToArray());
        }

        // S-4: the open scene could not be saved, so its file never changed, and there is nothing to put back under it.
        [Test]
        public void AnOpenSceneTheRunNeverWroteBlocksNoRollback()
        {
            RunResult r = RemapWithHeld(Scene);
            AssertFailed(r, "a held scene");
            StringAssert.Contains("failed for " + Scene, Lines(r));
            StringAssert.DoesNotContain(AssetDatabase.AssetPathToGUID(Blue), Text(Crate), Lines(r));
            StringAssert.DoesNotContain(AssetDatabase.AssetPathToGUID(Blue), Text(Late), Lines(r));
            StringAssert.Contains("every file the run wrote is back as it was", Lines(r));
            Assert.IsTrue(open.isLoaded && !open.isDirty, "the open scene did not stay as it was");
            AssertNoJournal(r);
        }

        // The open scene was saved before the failure: it stays as the run wrote it, the rest is back, and the run says
        // which is which and what finishes it.
        [Test]
        public void ASceneTheRunWroteIsNamedAndTheRestIsBack()
        {
            RunResult r = RemapWithHeld(Late);
            AssertFailed(r, "a held prefab after the scene");
            string blue = AssetDatabase.AssetPathToGUID(Blue);
            StringAssert.DoesNotContain(blue, Text(Crate), Lines(r));
            StringAssert.Contains(blue, Text(Scene), "the scene was not saved before the failure, the case is gone");
            string warning = r.Lines.First(l => l.StartsWith("W -atomic could not roll back "));
            StringAssert.Contains(Scene + ": open in the editor", warning);
            StringAssert.Contains("every other path is back", warning);
            StringAssert.Contains("UndoRun --args", Lines(r));

            EditorSceneManager.CloseScene(open, true);
            Ok("UndoRun", "-run=last -apply");
            StringAssert.DoesNotContain(blue, Text(Scene));
            StringAssert.DoesNotContain(blue, Text(Crate));
        }

        [Test]
        public void ImportRunRollsBackWithAtomic()
        {
            string blue = Folder + "/Blue.mat";
            string spec = Spec(@"{'Assets': [
                {'Kind': 'Material', 'Path': '" + blue + @"', 'Properties': {}},
                {'Kind': 'Prefab', 'Path': '" + Folder + @"/Broken.prefab', 'Root': 'Broken',
                 'Ops': [{'Op': 'Rename', 'Path': 'Broken/DoesNotExist', 'NewName': 'X'}]}]}");
            RunResult atomic = Run("CreateAsset", spec + " -atomic");
            AssertFailed(atomic, "a bad op in the second asset");
            Assert.IsFalse(File.Exists(Absolute(blue)), "the failed -atomic Import run left Blue.mat");
            Assert.IsFalse(File.Exists(Absolute(blue) + ".meta"), "the failed -atomic Import run left Blue.mat.meta");
            Assert.IsNull(AssetDatabase.LoadAssetAtPath<Material>(blue), "Unity still loads Blue.mat");
            AssertNoJournal(atomic);

            AssertFailed(Run("CreateAsset", spec), "without -atomic, a bad op");
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<Material>(blue), "without -atomic the asset that worked was not made");
        }
    }
}
