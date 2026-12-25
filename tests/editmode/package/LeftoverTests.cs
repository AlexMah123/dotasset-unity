using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace DotAsset.Tests
{
    // A run that changes loaded assets and does not save them. In a headless host the next run starts clean, nothing that
    // was unsaved before the run is touched.
    public sealed class LeftoverTests : RunFixture
    {
        const string Stats = Folder + "/Grunt.asset";
        const string Pic = Folder + "/Pic.png";
        const string Time = "ProjectSettings/TimeManager.asset";
        static readonly string[] All = { Stats, Red, Crate, Pic, Time };
        Scene open;

        [SetUp]
        public void MakeAssets()
        {
            var stats = ScriptableObject.CreateInstance<EnemyStats>();
            AssetDatabase.CreateAsset(stats, Stats);
            var sub = ScriptableObject.CreateInstance<EnemyStats>();
            sub.name = "Sub";
            AssetDatabase.AddObjectToAsset(sub, stats);
            AssetDatabase.SaveAssetIfDirty(stats);
            WritePng(Pic);
            CollectionAssert.IsEmpty(HostRefresh.DirtyFiles());
        }

        [TearDown]
        public void PutBack()
        {
            SceneSession.HeadlessInTest = null;
            if (open.IsValid())
            {
                EditorSceneManager.CloseScene(open, true);
            }
            SettingsFile.Reload(Time);
        }

        static float Health()
        {
            return AssetDatabase.LoadAssetAtPath<EnemyStats>(Stats).health;
        }

        static string Values()
        {
            return string.Join(" ", new object[]
            {
                Health(), AssetDatabase.LoadAssetAtPath<Material>(Red).renderQueue,
                AssetDatabase.LoadAssetAtPath<GameObject>(Crate).GetComponent<Rigidbody>().mass,
                AssetDatabase.LoadAssetAtPath<GameObject>(Heavy).GetComponent<Rigidbody>().mass,
                ((TextureImporter)AssetImporter.GetAtPath(Pic)).maxTextureSize,
                new SerializedObject(SettingsFile.Live(Time)).FindProperty("m_TimeScale").floatValue,
            }.Select(v => System.Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray());
        }

        static List<string> Files()
        {
            return All.Concat(new[] { Pic + ".meta" }).Select(p => System.Convert.ToBase64String(File.ReadAllBytes(Absolute(p)))).ToList();
        }

        static string[] Warnings(RunResult r)
        {
            return r.Lines.Where(l => l.StartsWith("W ")).ToArray();
        }

        [TestCase("-apply -fail", 1)]
        [TestCase("-apply -throw", 1)]
        [TestCase("", 0)]
        public void WhatAFailedOrDryRunLeavesIsDroppedInAHost(string args, int code)
        {
            string before = Values();
            List<string> files = Files();
            RunResult r = Run("EditLeftoverProbe", args + " -settings", All.Where(p => p != Time).ToArray());
            string lines = string.Join("\n", r.Lines.ToArray());
            Assert.AreEqual(code, r.ExitCode, lines);
            CollectionAssert.IsEmpty(HostRefresh.DirtyFiles(), lines);
            Assert.AreEqual(before, Values(), "memory does not have what is on disk");
            CollectionAssert.AreEqual(files, Files(), "a file was written");
            Assert.AreEqual(1, Warnings(r).Length, lines);
            foreach (string path in All)
            {
                StringAssert.Contains(path, Warnings(r)[0]);
            }
            Assert.AreEqual(2, AssetDatabase.LoadAllAssetsAtPath(Stats).Length, "the sub-asset is lost");

            Ok("EditMaterial", Spec(@"{'Targets': [{'AssetPath': '" + Red + @"', 'RenderQueue': 2450}]}") + " -apply");
        }

        [Test]
        public void ARunThatSucceedsIsOnlyWarned()
        {
            RunResult r = Run("EditLeftoverProbe", "-apply", Stats, Red);
            string lines = string.Join("\n", r.Lines.ToArray());
            Assert.AreEqual(0, r.ExitCode, lines);
            Assert.AreEqual(77f, Health(), "the change was dropped");
            Assert.AreEqual(1, Warnings(r).Length, lines);
            StringAssert.Contains(Stats + ", " + Red, Warnings(r)[0]);
            StringAssert.Contains("AssetDatabase.SaveAssetIfDirty", Warnings(r)[0]);
        }

        [TestCase("-apply -fail")]
        [TestCase("")]
        public void AnOpenEditorKeepsThem(string args)
        {
            SceneSession.HeadlessInTest = false;
            RunResult r = Run("EditLeftoverProbe", args, Stats);
            Assert.AreEqual(77f, Health(), "the change was dropped");
            CollectionAssert.AreEqual(new[] { Stats }, HostRefresh.DirtyFiles());
            StringAssert.Contains(Stats, Warnings(r).Single());
        }

        [Test]
        public void WhatWasUnsavedBeforeTheRunStays()
        {
            var red = AssetDatabase.LoadAssetAtPath<Material>(Red);
            red.renderQueue = 2222;
            EditorUtility.SetDirty(red);
            // Reading Crate again would build its variant again and drop this.
            Rigidbody heavy = AssetDatabase.LoadAssetAtPath<GameObject>(Heavy).GetComponent<Rigidbody>();
            heavy.mass = 88f;
            EditorUtility.SetDirty(heavy);
            RunResult r = Run("EditLeftoverProbe", "-apply -fail", Stats, Crate);
            string lines = string.Join("\n", r.Lines.ToArray());
            Assert.AreEqual(100f, Health());
            Assert.AreEqual(2222, AssetDatabase.LoadAssetAtPath<Material>(Red).renderQueue);
            Assert.AreEqual(88f, AssetDatabase.LoadAssetAtPath<GameObject>(Heavy).GetComponent<Rigidbody>().mass);
            CollectionAssert.AreEquivalent(new[] { Red, Heavy, Crate }, HostRefresh.DirtyFiles(), lines);
            StringAssert.DoesNotContain(Red, Warnings(r).Single());
        }

        // -atomic writes the old bytes back first, then the memory follows them.
        [Test]
        public void TheRollbackComesFirst()
        {
            string file = Text(Stats);
            RunResult r = Run("EditLeftoverProbe", "-apply -fail -written -atomic", Stats);
            string lines = string.Join("\n", r.Lines.ToArray());
            Assert.AreEqual(file, Text(Stats), lines);
            Assert.AreEqual(100f, Health(), lines);
            CollectionAssert.IsEmpty(HostRefresh.DirtyFiles(), lines);

            r = Run("EditLeftoverProbe", "-apply -fail -written", Stats);
            Assert.AreEqual(50f, Health(), "the file has the value the run saved");
            CollectionAssert.IsEmpty(HostRefresh.DirtyFiles());
        }

        // A scene from --open-scene that uses the asset still does, and keeps its own unsaved changes. The reference fails
        // here when the drop destroys the objects instead of unloading them. The part on the scene's own changes has never
        // failed, the drop only looks at asset files.
        [Test]
        public void AnOpenSceneKeepsItsReferenceAndItsChanges()
        {
            string path = Folder + "/Use.unity";
            Ok("CreateAsset", Spec(@"{'Assets': [{'Kind': 'Scene', 'Path': '" + path + @"', 'Ops': [
                {'Op': 'AddGameObject', 'Name': 'User', 'Components': ['RunTestForms']}]}]}"));
            open = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            var user = open.GetRootGameObjects().Single().GetComponent<RunTestForms>();
            user.material = AssetDatabase.LoadAssetAtPath<Material>(Red);
            user.any = AssetDatabase.LoadMainAssetAtPath(Stats);
            Assert.IsTrue(EditorSceneManager.SaveScene(open));
            user.gameObject.name = "Renamed";
            EditorSceneManager.MarkSceneDirty(open);
            Run("EditLeftoverProbe", "-apply -fail", Red, Stats);
            CollectionAssert.IsEmpty(HostRefresh.DirtyFiles(), "nothing was dropped");
            var held = new SerializedObject(user);
            Assert.IsNotNull(held.FindProperty("material").objectReferenceValue, "the scene lost its material");
            Assert.IsNotNull(held.FindProperty("any").objectReferenceValue, "the scene lost its asset");
            Assert.IsTrue(open.isDirty);
            Assert.AreEqual("Renamed", user.gameObject.name);
            Assert.IsTrue(EditorSceneManager.SaveScene(open));
            StringAssert.Contains(AssetDatabase.AssetPathToGUID(Red), Text(path), "the scene lost its material");
            StringAssert.Contains(AssetDatabase.AssetPathToGUID(Stats), Text(path), "the scene lost its asset");
        }
    }
}
