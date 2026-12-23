using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DotAsset.Tests
{
    // A dry run on a scene already open in the editor works on the loaded scene and has to leave it as it was, clean,
    // or the -apply run that follows would be refused for unsaved changes. Unity 6000.0 in batch mode leaves the scene
    // clean after the undo revert on its own, so this does not show a missing SceneSession.ClearDirtiness there.
    public sealed class SceneDryRunTests : RunFixture
    {
        Scene open;

        [SetUp]
        public void OpenTheScene()
        {
            open = EditorSceneManager.OpenScene(Scene, OpenSceneMode.Additive);
        }

        [TearDown]
        public void CloseTheScene()
        {
            SceneSession.SavedOpenScenes.Clear();
            if (open.IsValid())
            {
                EditorSceneManager.CloseScene(open, true);
            }
        }

        string[] Roots()
        {
            return open.GetRootGameObjects().Select(g => g.name).ToArray();
        }

        [Test]
        public void ADryRunLeavesTheOpenSceneCleanAndTheApplyFollows()
        {
            string spec = Spec(@"{'Targets': [{'AssetPath': '" + Scene + @"', 'Ops': [{'Op': 'AddGameObject', 'Name': 'Added'}]}]}");
            byte[] before = File.ReadAllBytes(Absolute(Scene));
            string[] roots = Roots();

            Ok("EditScene", spec);
            Assert.IsFalse(open.isDirty, "the dry run left the scene dirty");
            CollectionAssert.AreEqual(roots, Roots(), "the dry run left an object in the scene");
            CollectionAssert.AreEqual(before, File.ReadAllBytes(Absolute(Scene)), "the dry run wrote the scene");

            Ok("EditScene", spec + " -apply");
            CollectionAssert.Contains(Roots(), "Added");
            StringAssert.Contains("m_Name: Added", Text(Scene));
        }
    }
}
