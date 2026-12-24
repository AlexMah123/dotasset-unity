using System.Linq;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DotAsset.Tests
{
    // An editor started with --launch can show an Untitled scene, next to which Unity makes no new scene. The runs take
    // the paths of an open editor here.
    public sealed class UntitledSceneTests : RunFixture
    {
        const string New = Folder + "/New.unity";

        [SetUp]
        public void ActAsTheEditor()
        {
            SceneSession.HeadlessInTest = false;
        }

        [TearDown]
        public void Leave()
        {
            SceneSession.HeadlessInTest = null;
            StageUtility.GoToMainStage();
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }

        string Create()
        {
            return Spec("{'Assets': [{'Kind': 'Scene', 'Path': '" + New + "', 'Ops': [{'Op': 'AddGameObject', 'Name': 'Made'}]}]}");
        }

        static string Lines(RunResult r)
        {
            return string.Join("\n", r.Lines.ToArray());
        }

        static string[] Roots()
        {
            return SceneManager.GetActiveScene().GetRootGameObjects().Select(g => g.name).ToArray();
        }

        static void IsUntitled(string[] roots)
        {
            Assert.AreEqual(1, SceneManager.sceneCount);
            Assert.AreEqual(string.Empty, SceneManager.GetActiveScene().path);
            Assert.IsFalse(SceneManager.GetActiveScene().isDirty, "the Untitled scene has unsaved changes");
            CollectionAssert.AreEqual(roots, Roots());
        }

        [Test]
        public void ANewSceneTakesTheUntouchedOnesPlace([Values(NewSceneSetup.EmptyScene, NewSceneSetup.DefaultGameObjects)] NewSceneSetup setup)
        {
            EditorSceneManager.NewScene(setup, NewSceneMode.Single);
            string[] roots = Roots();
            Ok("CreateAsset", Create());
            StringAssert.Contains("m_Name: Made", Text(New));
            IsUntitled(roots);

            // A spec that fails after the scene was made.
            RunResult r = Run("CreateAsset", Spec("{'Assets': [{'Kind': 'Scene', 'Path': '" + Folder + "/Bad.unity', 'Ops': [{'Op': 'Delete', 'Path': 'NoSuchObject'}]}]}"));
            Assert.AreEqual(1, r.ExitCode, Lines(r));
            IsUntitled(roots);
        }

        [Test]
        public void AnUntitledSceneWithChangesStaysAndTheWayOutIsNamed()
        {
            Scene untitled = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var mine = new GameObject("Mine");
            EditorSceneManager.MarkSceneDirty(untitled);
            RunResult r = Run("CreateAsset", Create());
            Assert.AreEqual(1, r.ExitCode, Lines(r));
            StringAssert.Contains("--open-scene <scene> --force", Lines(r));
            Assert.IsFalse(System.IO.File.Exists(Absolute(New)));
            Assert.IsTrue(mine != null && untitled.isDirty, "the unsaved work is gone");
        }

        [Test]
        public void NextToASavedSceneTheWayOutIsNamed()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            EditorSceneManager.OpenScene(Scene, OpenSceneMode.Additive);
            RunResult r = Run("CreateAsset", Create());
            Assert.AreEqual(1, r.ExitCode, Lines(r));
            StringAssert.Contains("--open-scene <scene>", Lines(r));
            Assert.AreEqual(2, SceneManager.sceneCount);
        }

        // Unity opens a saved scene next to an Untitled one, so the runs on a closed scene need nothing.
        [Test]
        public void AClosedSceneIsEditedNextToAnUntitledOne([Values(false, true)] bool changed)
        {
            Scene untitled = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            if (changed)
            {
                EditorSceneManager.MarkSceneDirty(untitled);
            }
            string spec = Spec("{'Targets': [{'AssetPath': '" + Scene + "', 'Ops': [{'Op': 'AddGameObject', 'Name': 'Added'}]}]}");
            Ok("EditScene", spec);
            Ok("EditScene", spec + " -apply");
            StringAssert.Contains("m_Name: Added", Text(Scene));
            Assert.AreEqual(1, SceneManager.sceneCount);
            Assert.AreEqual(changed, untitled.isDirty);
            Assert.AreEqual(2, untitled.rootCount);
        }
    }
}
