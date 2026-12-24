using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DotAsset.Tests
{
    // A --serve host with a scene from --open-scene. A run on anything else leaves that scene open as it was, somebody
    // may have changed it with a script of their own and not saved it yet.
    public sealed class HostSceneTests : RunFixture
    {
        const string Mine = Folder + "/Mine.unity";
        const string New = Folder + "/New";

        static readonly Dictionary<string, Func<HostSceneTests, RunResult>> All = new Dictionary<string, Func<HostSceneTests, RunResult>>
        {
            { "EditScene", t => Run("EditScene", t.Added()) },
            { "EditScene -apply", t => Run("EditScene", t.Added() + " -apply") },
            { "SceneExport", t => Run("SceneExport", string.Empty, Scene) },
            { "AuditMesh", t => Run("AuditMesh", "-scandir=" + Folder) },
            { "RemapReference -apply", t => Run("RemapReference", "-from=" + Red + " -to=" + Folder + "/Blue.mat -scandir=" + Folder + " -apply") },
            { "CreateAsset Scene", t => t.Create("{'Kind': 'Scene', 'Path': '" + New + ".unity', 'Ops': [{'Op': 'AddGameObject', 'Name': 'Made'}]}") },
            { "CreateAsset Prefab", t => t.Create("{'Kind': 'Prefab', 'Path': '" + New + ".prefab', 'Ops': [{'Op': 'AddGameObject', 'Name': 'Made', 'Parent': 'New'}]}") },
            { "CreateAsset PrefabVariant", t => t.Create("{'Kind': 'PrefabVariant', 'Path': '" + New + ".prefab', 'Base': '" + Crate + "'}") },
        };

        static IEnumerable<string> Names()
        {
            return All.Keys;
        }

        string Added()
        {
            return Spec("{'Targets': [{'AssetPath': '" + Scene + "', 'Ops': [{'Op': 'AddGameObject', 'Name': 'Added'}]}]}");
        }

        RunResult Create(string entry)
        {
            return Run("CreateAsset", Spec("{'Assets': [" + entry + "]}"));
        }

        [TearDown]
        public void Leave()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }

        [Test]
        public void ARunOnSomethingElseLeavesTheOpenSceneAlone([ValueSource("Names")] string name, [Values(false, true)] bool changed)
        {
            UnityEditor.AssetDatabase.CopyAsset(Red, Folder + "/Blue.mat");
            Ok("EditScene", Spec("{'Targets': [{'AssetPath': '" + Scene + "', 'Ops': [{'Op': 'AddGameObject', 'Name': 'Ball',"
                + " 'Components': [{'Type': 'MeshRenderer', 'Properties': {'m_Materials': ['" + Red + "']}}]}]}]}") + " -apply");
            Ok("CreateAsset", Spec("{'Assets': [{'Kind': 'Scene', 'Path': '" + Mine + "', 'Ops': [{'Op': 'AddGameObject', 'Name': 'Kept'}]}]}"));
            Scene open = EditorSceneManager.OpenScene(Mine, OpenSceneMode.Single);
            if (changed)
            {
                new GameObject("Unsaved");
                EditorSceneManager.MarkSceneDirty(open);
            }
            byte[] file = File.ReadAllBytes(Absolute(Mine));

            RunResult r = All[name](this);

            string lines = string.Join("\n", r.Lines.ToArray());
            Assert.IsTrue(r.ExitCode == 0 || r.ExitCode == 3, lines);
            Assert.IsTrue(open.IsValid() && open.isLoaded, "the run closed the open scene");
            Assert.AreEqual(1, SceneManager.sceneCount, "another scene stayed open");
            Assert.AreEqual(open, SceneManager.GetActiveScene());
            CollectionAssert.AreEqual(changed ? new[] { "Kept", "Unsaved" } : new[] { "Kept" }, open.GetRootGameObjects().Select(g => g.name).ToArray());
            Assert.AreEqual(changed, open.isDirty, "unsaved changes");
            CollectionAssert.AreEqual(file, File.ReadAllBytes(Absolute(Mine)));
        }
    }
}
