using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DotAsset.Tests
{
    // Runs on a file that is loaded, as in a --serve host after --open-scene: the loaded copy is written back by the
    // next EditScene, so nothing a run wrote to the file may be missing from it.
    public sealed class OpenSceneRewriteTests : RunFixture
    {
        const string Moved = Folder + "/Moved.unity";
        const string Other = Folder + "/Other.mat";
        Scene open;

        [TearDown]
        public void CloseWhatIsOpen()
        {
            StageUtility.GoToMainStage();
            if (open.IsValid())
            {
                EditorSceneManager.CloseScene(open, true);
            }
            open = default(Scene);
        }

        void Open()
        {
            open = EditorSceneManager.OpenScene(Scene, OpenSceneMode.Additive);
        }

        // A Unit in the scene with this component, and a renderer that uses Red.
        void AddUnit(string component, string properties)
        {
            Ok("EditScene", Spec(@"{'Targets': [{'AssetPath': '" + Scene + @"', 'Ops': [
                {'Op': 'AddGameObject', 'Name': 'Unit', 'Components': ['MeshRenderer']},
                {'Op': 'Set', 'Path': 'Unit', 'Component': 'MeshRenderer', 'Properties': {'m_Materials': ['" + Red + @"']}},
                {'Op': 'AddComponent', 'Path': 'Unit', 'Type': '" + component + "', 'Properties': " + properties + "}]}]}") + " -apply");
        }

        // The later edit that writes the loaded copy: another object of the same scene.
        void EditLater(string scene)
        {
            Ok("EditScene", Spec(@"{'Targets': [{'AssetPath': '" + scene + @"', 'Ops': [{'Op': 'AddGameObject', 'Name': 'Later'}]}]}") + " -apply");
            StringAssert.Contains("m_Name: Later", Text(scene));
        }

        static void Refused(RunResult r, string path, string reason)
        {
            string lines = string.Join("\n", r.Lines.ToArray());
            Assert.AreEqual(1, r.ExitCode, lines);
            StringAssert.Contains("failed for " + path + ". Reason: " + reason, lines);
        }

        static string RenameHealth
        {
            get { return "-script=" + ScriptPath<RunTestField>() + " -from=hp -to=health -scandir=" + Folder; }
        }

        [Test]
        public void RenameFieldLeavesTheOpenScene()
        {
            AddUnit("RunTestField", "{'health': 7}");
            Rewrite(Scene, "  health: 7", "  hp: 7");
            Open();
            string before = Text(Scene);
            Refused(Run("RenameField", RenameHealth), Scene, "the scene is open");
            RunResult apply = Run("RenameField", RenameHealth + " -apply");
            Refused(apply, Scene, "the scene is open");
            // Nobody closes a scene in a host by hand, so the way out is a wrapper call.
            StringAssert.Contains("--open-scene", string.Join("\n", apply.Lines.ToArray()));
            Assert.AreEqual(before, Text(Scene));

            EditorSceneManager.CloseScene(open, true);
            Ok("RenameField", RenameHealth + " -apply");
            Open();
            EditLater(Scene);
            StringAssert.Contains("  health: 7", Text(Scene));
        }

        [Test]
        public void RemapScriptLeavesTheOpenScene()
        {
            AddUnit("RunTestOld", "{'hp': 7}");
            Open();
            string before = Text(Scene);
            string args = "-from=" + ScriptPath<RunTestOld>() + " -to=" + ScriptPath<RunTestNew>() + " -scandir=" + Folder;
            Refused(Run("RemapScript", args + " -apply"), Scene, "the scene is open");
            Assert.AreEqual(before, Text(Scene));
        }

        // A run that opens a scene by itself closes it, so the refusal never waits for a scene nobody asked for.
        [Test]
        public void ASceneRunLeavesNoSceneOpen()
        {
            AddUnit("RunTestField", "{'health': 7}");
            Rewrite(Scene, "  health: 7", "  hp: 7");
            Ok("SceneExport", "", Scene);
            Assert.IsFalse(SceneManager.GetSceneByPath(Scene).isLoaded, "SceneExport left it open");
            Ok("RenameField", RenameHealth + " -apply");
            EditLater(Scene);
            Assert.IsFalse(SceneManager.GetSceneByPath(Scene).isLoaded, "EditScene left it open");
            StringAssert.Contains("  health: 7", Text(Scene));
        }

        [Test]
        public void RenameFieldLeavesAPrefabWithUnsavedWork()
        {
            string prefab = FieldPrefab();
            var field = AssetDatabase.LoadAssetAtPath<GameObject>(prefab).GetComponent<RunTestField>();
            EditorUtility.SetDirty(field);
            Refused(Run("RenameField", RenameHealth + " -apply"), prefab, "it has unsaved changes");
            StringAssert.Contains("  hp: 7", Text(prefab));
            EditorUtility.ClearDirty(field);
            Ok("RenameField", RenameHealth + " -apply");
            StringAssert.Contains("  health: 7", Text(prefab));
        }

        [Test]
        public void RenameFieldLeavesThePrefabInPrefabMode()
        {
            string prefab = FieldPrefab();
            PrefabStageUtility.OpenPrefab(prefab);
            Refused(Run("RenameField", RenameHealth + " -apply"), prefab, "the prefab is open in Prefab Mode");
            StringAssert.Contains("  hp: 7", Text(prefab));
        }

        static string FieldPrefab()
        {
            string path = Folder + "/Field.prefab";
            var go = new GameObject("Field");
            go.AddComponent<RunTestField>().health = 7;
            PrefabUtility.SaveAsPrefabAsset(go, path);
            Object.DestroyImmediate(go);
            Rewrite(path, "  health: 7", "  hp: 7");
            return path;
        }

        // Another program changes the file of the open scene. A --serve host imports it before the next run and keeps the
        // old copy loaded, the Unity CLI's route imports nothing.
        [TestCase(true)]
        [TestCase(false)]
        public void AnEditNeverPutsTheOldSceneBack(bool imported)
        {
            AddUnit("RunTestField", "{'health': 7}");
            Open();
            string changed = Text(Scene).Replace("  health: 7", "  health: 8");
            System.IO.File.WriteAllText(Absolute(Scene), changed);
            if (imported)
            {
                AssetDatabase.ImportAsset(Scene, ImportAssetOptions.ForceUpdate);
            }
            string add = Spec(@"{'Targets': [{'AssetPath': '" + Scene + @"', 'Ops': [{'Op': 'AddGameObject', 'Name': 'Later'}]}]}");
            const string reason = Scene + " is open and was changed on disk";
            Refused(Run("EditScene", add), Scene, reason);
            Refused(Run("EditScene", add + " -apply"), Scene, reason);
            Refused(Run("ResaveAsset", "-apply", Scene), Scene, reason);
            Assert.AreEqual(changed, Text(Scene));
            // A run that only reads says that it shows the open copy.
            StringAssert.Contains(reason, string.Join("\n", Ok("SceneExport", "", Scene).Lines.ToArray()));
            StringAssert.Contains(reason, string.Join("\n", Run("AuditMesh", "", Scene).Lines.ToArray()));

            EditorSceneManager.CloseScene(open, true);
            Open();
            EditLater(Scene);
            StringAssert.Contains("  health: 8", Text(Scene));
        }

        // A new date is no change, and neither is what DotAsset or the user saved.
        [Test]
        public void AnOpenSceneIsEditedAgainAndAgain()
        {
            AddUnit("RunTestField", "{'health': 7}");
            Open();
            EditLater(Scene);
            System.IO.File.SetLastWriteTimeUtc(Absolute(Scene), System.DateTime.UtcNow.AddMinutes(1));
            EditLater(Scene);
            new GameObject("ByHand");
            SceneManager.MoveGameObjectToScene(GameObject.Find("ByHand"), open);
            Assert.IsTrue(EditorSceneManager.SaveScene(open));
            RunResult last = Ok("EditScene", Spec(@"{'Targets': [{'AssetPath': '" + Scene + @"', 'Ops': [{'Op': 'AddGameObject', 'Name': 'Last'}]}]}") + " -apply");
            StringAssert.DoesNotContain("changed on disk", string.Join("\n", last.Lines.ToArray()));
            StringAssert.Contains("m_Name: ByHand", Text(Scene));
        }

        // The other runs that write a scene file: the loaded copy has what they wrote.
        [Test]
        public void MoveAssetTakesTheOpenSceneAlong()
        {
            AddUnit("RunTestField", "{'health': 7}");
            Open();
            Ok("MoveAsset", "-from=" + Scene + " -to=" + Moved + " -apply");
            EditLater(Moved);
            StringAssert.Contains("  health: 7", Text(Moved));
            Assert.IsFalse(System.IO.File.Exists(Absolute(Scene)), "the old file is back");
        }

        [Test]
        public void ResaveAssetKeepsTheOpenScene()
        {
            AddUnit("RunTestField", "{'health': 7}");
            Open();
            Ok("ResaveAsset", "-apply", Scene);
            StringAssert.Contains("  health: 7", Text(Scene));
            EditLater(Scene);
            StringAssert.Contains("  health: 7", Text(Scene));
        }

        [Test]
        public void RemapReferenceChangesTheOpenSceneToo()
        {
            AddUnit("RunTestField", "{'health': 7}");
            AssetDatabase.CopyAsset(Red, Other);
            Open();
            Ok("RemapReference", "-from=" + Red + " -to=" + Other + " -scandir=" + Folder + " -apply");
            // Unity marks the scene dirty after the save. The queue then saves it again, see SceneSettle.
            Assert.IsTrue(EditorSceneManager.SaveScene(open));
            EditLater(Scene);
            StringAssert.Contains(AssetDatabase.AssetPathToGUID(Other), Text(Scene));
            StringAssert.DoesNotContain(AssetDatabase.AssetPathToGUID(Red), Text(Scene));
        }

        [Test]
        public void UndoRunLeavesTheOpenScene()
        {
            Open();
            EditLater(Scene);
            string before = Text(Scene);
            RunResult undo = Run("UndoRun", "-run=last -apply");
            Refused(undo, Scene, "open in the editor");
            Assert.AreEqual(before, Text(Scene));
        }
    }
}
