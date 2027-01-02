using System;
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
    // CreateAsset -rebuild: a prefab built again from its changed spec keeps its GUID and the local IDs, so what points
    // into it from outside still holds. Lamp has what Unity's own save over a prefab mixes up: children of one name in
    // different parents and next to each other, several components of one type, two instances of one prefab and a model.
    public sealed class RebuildPrefabTests : RunFixture
    {
        const string Lamp = Folder + "/Lamp.prefab";
        const string LampVariant = Folder + "/RedLamp.prefab";
        const string Model = Folder + "/Tri.obj";
        const string Holder = Folder + "/Holder.asset";
        const string Room = Folder + "/Room.unity";

        const string Body = @"
            {'Op': 'AddGameObject', 'Parent': 'Lamp', 'Name': 'Arm'},
            {'Op': 'AddGameObject', 'Parent': 'Lamp/Arm', 'Name': 'Mesh', 'Components': ['BoxCollider']},
            {'Op': 'AddGameObject', 'Parent': 'Lamp', 'Name': 'Leg'},
            {'Op': 'AddGameObject', 'Parent': 'Lamp/Leg', 'Name': 'Mesh', 'Components': ['BoxCollider']}";

        const string Pegs = @",
            {'Op': 'AddGameObject', 'Parent': 'Lamp', 'Name': 'Peg', 'Components': ['BoxCollider']},
            {'Op': 'AddGameObject', 'Parent': 'Lamp', 'Name': 'Peg', 'Components': ['BoxCollider']},
            {'Op': 'AddGameObject', 'Parent': 'Lamp', 'Name': 'Peg', 'Components': ['BoxCollider']}";

        const string Nested = @",
            {'Op': 'AddPrefabInstance', 'Parent': 'Lamp', 'Prefab': '" + Crate + @"', 'Name': 'Crate'},
            {'Op': 'AddPrefabInstance', 'Parent': 'Lamp', 'Prefab': '" + Crate + @"', 'Name': 'Crate'},
            {'Op': 'AddComponent', 'Path': 'Lamp/Crate[1]/Mesh', 'Type': 'SphereCollider'},
            {'Op': 'AddGameObject', 'Parent': 'Lamp/Crate[1]', 'Name': 'Lid', 'Components': ['BoxCollider']},
            {'Op': 'AddPrefabInstance', 'Parent': 'Lamp', 'Prefab': '" + Model + @"', 'Name': 'Tri'},
            {'Op': 'AddComponent', 'Path': 'Lamp/Tri', 'Type': 'BoxCollider'}";

        const string Colliders = "'BoxCollider', {'Type': 'BoxCollider', 'Properties': {'m_IsTrigger': true}}";

        [SetUp]
        public void BuildLamp()
        {
            File.WriteAllText(Absolute(Model), "o Tri\nv 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
            AssetDatabase.ImportAsset(Model);
            Ok("CreateAsset", LampSpec(Body + Pegs + Nested));
        }

        [TearDown]
        public void Leave()
        {
            DotAssetPaths.Tries = 40;
            StageUtility.GoToMainStage();
            Assert.IsEmpty(Directory.GetDirectories(Application.dataPath, "DotAssetRebuild*"), "the folder the prefab was built in is left");
        }

        string LampSpec(string ops, string components = Colliders)
        {
            return Spec("{'Assets': [" + Entry(ops, components) + "]}");
        }

        static string Entry(string ops, string components = Colliders)
        {
            return "{'Kind': 'Prefab', 'Path': '" + Lamp + "', 'Root': 'Lamp', 'Components': [" + components + "], 'Ops': [" + ops + "]}";
        }

        static string Size(string path, float x)
        {
            return ", {'Op': 'Set', 'Path': '" + path + "', 'Component': 'BoxCollider', 'Properties': {'m_Size.x': " + x + "}}";
        }

        static string Lines(RunResult r)
        {
            return string.Join("\n", r.Lines.ToArray());
        }

        static long Id(Object o)
        {
            string guid;
            long id;
            Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(o, out guid, out id));
            return id;
        }

        // The local ID of every GameObject and component of a prefab, by path, type and index.
        static Dictionary<string, long> Ids(string prefab)
        {
            var ids = new Dictionary<string, long>();
            foreach (GameObject go in HierarchyPath.DepthFirst(AssetDatabase.LoadAssetAtPath<GameObject>(prefab)))
            {
                string path = HierarchyPath.Of(go);
                ids.Add(path, Id(go));
                foreach (Component c in go.GetComponents<Component>())
                {
                    ids.Add(path + " " + c.GetType().Name + HierarchyPath.IndexAmongSameType(c), Id(c));
                }
            }
            return ids;
        }

        static BoxCollider Box(string prefab, string path)
        {
            string error;
            GameObject go = HierarchyPath.Resolve(new[] { AssetDatabase.LoadAssetAtPath<GameObject>(prefab) }, path, out error);
            Assert.IsNotNull(go, error);
            return go.GetComponent<BoxCollider>();
        }

        static string Undo(RunResult r)
        {
            string journal = r.Outputs.First(o => o.EndsWith("journal.json"));
            return "-run=" + Path.GetFileName(Path.GetDirectoryName(journal)) + " -apply";
        }

        [Test]
        public void EveryIdStaysAndOnlyTheValueChanges()
        {
            byte[] meta = File.ReadAllBytes(Absolute(Lamp) + ".meta");
            Dictionary<string, long> before = Ids(Lamp);
            string[] text = Text(Lamp).Split('\n');
            RunResult r = Ok("CreateAsset", LampSpec(Body + Pegs + Nested + Size("Lamp/Peg[1]", 3)) + " -rebuild");
            StringAssert.Contains("created 0, rebuilt 1, unchanged 0, already existed 0, failed 0", Lines(r));
            Assert.AreEqual(0, r.Warnings, Lines(r));
            Assert.AreEqual(3, Box(Lamp, "Lamp/Peg[1]").size.x);
            CollectionAssert.AreEquivalent(before, Ids(Lamp));
            CollectionAssert.AreEqual(meta, File.ReadAllBytes(Absolute(Lamp) + ".meta"));
            string[] now = Text(Lamp).Split('\n');
            Assert.AreEqual(text.Length, now.Length);
            Assert.AreEqual(1, now.Where((line, i) => line != text[i]).Count(), "more than the one value changed");
        }

        // The rebuilt file is one Unity would write itself, or the next edit would rewrite it as a whole.
        [Test]
        public void UnitySavesTheRebuiltPrefabTheSameWay()
        {
            Ok("CreateAsset", LampSpec(@"{'Op': 'AddGameObject', 'Parent': 'Lamp', 'Name': 'First'}," + Body + Pegs + Nested + Size("Lamp/Leg/Mesh", 3)) + " -rebuild");
            string rebuilt = Text(Lamp);
            GameObject contents = PrefabUtility.LoadPrefabContents(Lamp);
            PrefabUtility.SaveAsPrefabAsset(contents, Lamp);
            PrefabUtility.UnloadPrefabContents(contents);
            Assert.AreEqual(rebuilt, Text(Lamp));
        }

        [Test]
        public void LinksFromOutsideStillHold()
        {
            Ok("CreateAsset", Spec(@"{'Assets': [
                {'Kind': 'PrefabVariant', 'Path': '" + LampVariant + @"', 'Base': '" + Lamp + @"', 'Ops': [
                    {'Op': 'Set', 'Path': 'RedLamp/Leg/Mesh', 'Component': 'BoxCollider', 'Properties': {'m_Size.y': 7}},
                    {'Op': 'Set', 'Path': 'RedLamp/Crate[1]', 'Component': 'Rigidbody', 'Properties': {'m_Mass': 70}}]},
                {'Kind': 'Scene', 'Path': '" + Room + @"', 'Ops': [
                    {'Op': 'AddPrefabInstance', 'Prefab': '" + Lamp + @"', 'Name': 'Lamp'},
                    {'Op': 'Set', 'Path': 'Lamp/Peg[1]', 'Component': 'BoxCollider', 'Properties': {'m_Size.y': 8}},
                    {'Op': 'AddGameObject', 'Parent': 'Lamp/Peg[2]', 'Name': 'Note'}]}]}"));
            var holder = ScriptableObject.CreateInstance<RunTestHolder>();
            holder.any = Box(Lamp, "Lamp/Leg/Mesh");
            AssetDatabase.CreateAsset(holder, Holder);
            AssetDatabase.SaveAssetIfDirty(holder);

            Ok("CreateAsset", LampSpec(Body + Pegs + Nested + Size("Lamp/Peg[1]", 3) + Size("Lamp/Leg/Mesh", 4)) + " -rebuild");

            Assert.AreEqual(new Vector3(4, 7, 1), Box(LampVariant, "RedLamp/Leg/Mesh").size, "the variant");
            string error;
            var variant = AssetDatabase.LoadAssetAtPath<GameObject>(LampVariant);
            Assert.AreEqual(70, HierarchyPath.Resolve(new[] { variant }, "RedLamp/Crate[1]", out error).GetComponent<Rigidbody>().mass, "in a nested prefab");
            // Read again from its file. Unity may give one object two C# ones, so they are compared the way Unity does.
            AssetDatabase.ImportAsset(Holder, ImportAssetOptions.ForceUpdate);
            Assert.IsTrue(Box(Lamp, "Lamp/Leg/Mesh") == AssetDatabase.LoadAssetAtPath<RunTestHolder>(Holder).any, "the asset");
            Scene scene = EditorSceneManager.OpenScene(Room, OpenSceneMode.Additive);
            try
            {
                GameObject peg = HierarchyPath.Resolve(scene.GetRootGameObjects(), "Lamp/Peg[1]", out error);
                Assert.AreEqual(new Vector3(3, 8, 1), peg.GetComponent<BoxCollider>().size, "the instance in the scene");
                Assert.IsNotNull(HierarchyPath.Resolve(scene.GetRootGameObjects(), "Lamp/Peg[2]/Note", out error), error);
            }
            finally
            {
                EditorSceneManager.CloseScene(scene, true);
            }
        }

        [Test]
        public void WhatTheSpecLeavesOutIsGoneAndNamed()
        {
            Dictionary<string, long> before = Ids(Lamp);
            RunResult r = Ok("CreateAsset", LampSpec(@"
                {'Op': 'AddGameObject', 'Parent': 'Lamp', 'Name': 'Leg'},
                {'Op': 'AddGameObject', 'Parent': 'Lamp/Leg', 'Name': 'Mesh'}" + Nested, "'BoxCollider'") + " -rebuild");
            StringAssert.Contains(Lamp + ": gone, the spec does not name them: Lamp BoxCollider[1], Lamp/Arm, Lamp/Leg/Mesh BoxCollider, "
                + "Lamp/Peg[0], Lamp/Peg[1], Lamp/Peg[2]. References to them break", Lines(r));
            Dictionary<string, long> now = Ids(Lamp);
            Assert.IsFalse(now.Keys.Any(k => k.Contains("Arm") || k.Contains("Peg")));
            foreach (var one in now)
            {
                Assert.AreEqual(before[one.Key], one.Value, one.Key);
            }
        }

        // The same place is all that counts, a moved or renamed child is a new one.
        [Test]
        public void AMovedOrRenamedChildIsNamedAsGone()
        {
            Dictionary<string, long> before = Ids(Lamp);
            RunResult r = Ok("CreateAsset", LampSpec(Body + @",
                {'Op': 'Rename', 'Path': 'Lamp/Arm', 'NewName': 'Hand'},
                {'Op': 'Reparent', 'Path': 'Lamp/Leg/Mesh', 'Parent': 'Lamp'}" + Pegs + Nested) + " -rebuild");
            StringAssert.Contains("gone, the spec does not name them: Lamp/Arm, Lamp/Leg/Mesh. References", Lines(r));
            Dictionary<string, long> now = Ids(Lamp);
            CollectionAssert.DoesNotContain(before.Values, now["Lamp/Hand"]);
            CollectionAssert.DoesNotContain(before.Values, now["Lamp/Mesh"]);
        }

        [Test]
        public void AnotherCountOfOneNameIsNamed()
        {
            RunResult r = Ok("CreateAsset", LampSpec(Body + @",
                {'Op': 'AddGameObject', 'Parent': 'Lamp', 'Name': 'Peg', 'Components': ['BoxCollider']},
                {'Op': 'AddGameObject', 'Parent': 'Lamp', 'Name': 'Peg', 'Components': ['BoxCollider']}" + Nested, Colliders + ", 'BoxCollider'") + " -rebuild");
            StringAssert.Contains("Lamp had 3 children named Peg, now 2. They keep their IDs in order", Lines(r));
            StringAssert.Contains("Lamp had 2 components of type BoxCollider, now 3. They keep their IDs in order", Lines(r));
        }

        // The same place, but an instance of another prefab: its objects cannot have the old IDs.
        [Test]
        public void AnInstanceOfAnotherPrefabIsNamed()
        {
            RunResult r = Ok("CreateAsset", LampSpec(Body + Pegs + Nested.Replace(Model, Heavy)) + " -rebuild");
            StringAssert.Contains(Lamp + ": Lamp/Tri has a new ID, references to it and to what is on it break", Lines(r));
        }

        [Test]
        public void AFailedOpLeavesTheOldPrefab()
        {
            byte[] before = File.ReadAllBytes(Absolute(Lamp));
            RunResult r = Run("CreateAsset", LampSpec(Body + Size("Lamp/Gone", 3)) + " -rebuild");
            Assert.AreEqual(1, r.ExitCode, Lines(r));
            StringAssert.Contains("no GameObject 'Gone'", Lines(r));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(Absolute(Lamp)));
        }

        [Test]
        public void UndoRunAndAtomicBringTheOldOneBack()
        {
            byte[] before = File.ReadAllBytes(Absolute(Lamp));
            RunResult r = Ok("CreateAsset", LampSpec(Body) + " -rebuild");
            CollectionAssert.AreNotEqual(before, File.ReadAllBytes(Absolute(Lamp)));
            Ok("UndoRun", Undo(r));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(Absolute(Lamp)), "after UndoRun");

            string failing = "{'Kind': 'Prefab', 'Path': '" + Folder + "/Bad.prefab', 'Components': ['NoSuchType']}";
            r = Run("CreateAsset", Spec("{'Assets': [" + Entry(Body) + ", " + failing + "]}") + " -rebuild -atomic");
            Assert.AreEqual(1, r.ExitCode, Lines(r));
            StringAssert.Contains("rebuilt Prefab " + Lamp, Lines(r));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(Absolute(Lamp)), "after -atomic");
        }

        [Test]
        public void AnUnchangedSpecLeavesTheFileAlone()
        {
            byte[] before = File.ReadAllBytes(Absolute(Lamp));
            DateTime written = File.GetLastWriteTimeUtc(Absolute(Lamp));
            RunResult r = Ok("CreateAsset", LampSpec(Body + Pegs + Nested) + " -rebuild");
            StringAssert.Contains(Lamp + ": the values are already there, not saved", Lines(r));
            StringAssert.Contains("created 0, rebuilt 0, unchanged 1, already existed 0, failed 0", Lines(r));
            Assert.AreEqual(0, r.Warnings, Lines(r));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(Absolute(Lamp)));
            Assert.AreEqual(written, File.GetLastWriteTimeUtc(Absolute(Lamp)));
        }

        // Runs the rebuild, which must fail with reason and leave the file as it is.
        void Refused(string reason, string args = null, string path = Lamp)
        {
            byte[] before = File.ReadAllBytes(Absolute(path));
            RunResult r = Run("CreateAsset", (args ?? LampSpec(Body)) + " -rebuild");
            Assert.AreEqual(1, r.ExitCode, Lines(r));
            StringAssert.Contains("CreateAsset failed for " + path + ". Reason: ", Lines(r));
            StringAssert.Contains(reason, Lines(r));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(Absolute(path)));
        }

        [Test]
        public void UnsavedChangesAreRefused()
        {
            BoxCollider box = Box(Lamp, "Lamp/Leg/Mesh");
            box.size = Vector3.one * 9;
            EditorUtility.SetDirty(box);
            Refused(Lamp + " has unsaved changes in the editor");
            Assert.AreEqual(9, Box(Lamp, "Lamp/Leg/Mesh").size.x, "the unsaved change is lost");
        }

        [Test]
        public void AnOpenPrefabIsRefused()
        {
            if (PrefabStageUtility.OpenPrefab(Lamp) == null)
            {
                Assert.Ignore("Prefab Mode does not open here");
            }
            Refused("the prefab is open in Prefab Mode, close it first");
            EditorSceneManager.MarkSceneDirty(PrefabStageUtility.GetCurrentPrefabStage().scene);
            Refused(Lamp + " is open in Prefab Mode with unsaved changes");
            PrefabStageUtility.GetCurrentPrefabStage().ClearDirtiness();
        }

        [Test]
        public void AHeldOrReadOnlyFileIsRefused()
        {
            DotAssetPaths.Tries = 2;
            AssetDatabase.ReleaseCachedFileHandles();
            using (new FileStream(Absolute(Lamp), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                Refused("another program holds it");
            }
            File.SetAttributes(Absolute(Lamp), FileAttributes.ReadOnly);
            try
            {
                Refused(Lamp);
            }
            finally
            {
                File.SetAttributes(Absolute(Lamp), FileAttributes.Normal);
            }
        }

        [Test]
        public void AVariantIsRefused()
        {
            Refused(Heavy + " is a prefab variant", Spec("{'Assets': [{'Kind': 'Prefab', 'Path': '" + Heavy + "'}]}"), Heavy);
        }

        [Test]
        public void APrefabThatWouldContainItselfIsRefused()
        {
            string shelf = Folder + "/Shelf.prefab";
            Ok("CreateAsset", Spec(@"{'Assets': [{'Kind': 'Prefab', 'Path': '" + shelf + @"', 'Ops': [
                {'Op': 'AddPrefabInstance', 'Parent': 'Shelf', 'Prefab': '" + Lamp + @"'}]}]}"));
            Refused("a prefab cannot contain itself, " + shelf + " holds an instance of it",
                LampSpec(@"{'Op': 'AddPrefabInstance', 'Parent': 'Lamp', 'Prefab': '" + shelf + "'}"));
        }

        [Test]
        public void OtherKindsAreSkipped()
        {
            string before = Text(Red);
            string spec = Spec(@"{'Assets': [{'Kind': 'Material', 'Path': '" + Red + "', 'RenderQueue': 2450}, " + Entry(Body) + "]}");
            RunResult r = Ok("CreateAsset", spec);
            StringAssert.Contains(Red + " already exists, skipped\n", Lines(r));
            StringAssert.Contains(Lamp + " already exists, skipped, -rebuild builds it again from the spec", Lines(r));
            StringAssert.Contains("created 0, already existed 2, failed 0", Lines(r));
            r = Ok("CreateAsset", spec + " -rebuild");
            StringAssert.Contains(Red + " already exists, skipped, -rebuild works for prefabs and font assets only", Lines(r));
            StringAssert.Contains("created 0, rebuilt 1, unchanged 0, already existed 1, failed 0", Lines(r));
            Assert.AreEqual(before, Text(Red));
        }
    }
}
