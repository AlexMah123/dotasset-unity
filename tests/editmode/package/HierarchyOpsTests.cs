using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DotAsset.Tests
{
    // Duplicate, and the Position, Rotation and Scale of the ops that add an object.
    public sealed class HierarchyOpsTests : RunFixture
    {
        const string Squad = Folder + "/Squad.prefab";

        // Squad, holding Orc (PlayerController), Orc/Gun (Gun and a PlayerController), Orc/Box (Crate, heavier) and
        // Rack (Gun). Orc aims at its own gun, the gun at the rack, and the root at Orc's gun.
        void MakeSquad()
        {
            Ok("CreateAsset", Spec(@"{'Assets': [{'Kind': 'Prefab', 'Path': '" + Squad + @"', 'Root': 'Squad',
                'Ops': [
                    {'Op': 'AddGameObject', 'Parent': 'Squad', 'Name': 'Orc', 'Components': ['PlayerController']},
                    {'Op': 'AddGameObject', 'Parent': 'Squad/Orc', 'Name': 'Gun', 'Components': ['Gun', 'PlayerController']},
                    {'Op': 'AddPrefabInstance', 'Parent': 'Squad/Orc', 'Prefab': '" + Crate + @"', 'Name': 'Box'},
                    {'Op': 'Set', 'Path': 'Squad/Orc/Box', 'Component': 'Rigidbody', 'Properties': {'m_Mass': 9}},
                    {'Op': 'AddGameObject', 'Parent': 'Squad', 'Name': 'Rack', 'Components': ['Gun']},
                    {'Op': 'AddComponent', 'Path': 'Squad', 'Type': 'PlayerController'},
                    {'Op': 'Set', 'Path': 'Squad/Orc', 'Component': 'PlayerController', 'Properties': {'weapon': {'Object': 'Squad/Orc/Gun', 'Component': 'Gun'}}},
                    {'Op': 'Set', 'Path': 'Squad/Orc/Gun', 'Component': 'PlayerController', 'Properties': {'weapon': {'Object': 'Squad/Rack', 'Component': 'Gun'}}},
                    {'Op': 'Set', 'Path': 'Squad', 'Component': 'PlayerController', 'Properties': {'weapon': {'Object': 'Squad/Orc/Gun', 'Component': 'Gun'}}}
                ]}]}"));
        }

        string Targets(string asset, string ops)
        {
            return Spec("{'Targets': [{'AssetPath': '" + asset + "', 'Ops': [" + ops + "]}]}");
        }

        void Apply(string run, string asset, string ops)
        {
            Ok(run, Targets(asset, ops) + " -apply");
        }

        static GameObject Load(string prefab)
        {
            return AssetDatabase.LoadAssetAtPath<GameObject>(prefab);
        }

        static string SourceOf(Transform t)
        {
            return PrefabUtility.IsAnyPrefabInstanceRoot(t.gameObject)
                ? PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(t.gameObject)
                : null;
        }

        static string[] Children(Transform t)
        {
            return Enumerable.Range(0, t.childCount).Select(i => t.GetChild(i).name).ToArray();
        }

        static void AreClose(Vector3 expected, Vector3 actual, string message)
        {
            Assert.Less((expected - actual).magnitude, 0.001f, message + ": " + actual);
        }

        [Test]
        public void ADuplicateKeepsItsNestedPrefab()
        {
            MakeSquad();
            Apply("EditPrefab", Squad, "{'Op': 'Duplicate', 'Path': 'Squad/Orc', 'Name': 'Orc2', 'Position': [4, 0, 0]}");
            Transform copy = Load(Squad).transform.Find("Orc2");
            Assert.IsNotNull(copy);
            AreClose(new Vector3(4, 0, 0), copy.localPosition, "position");
            Transform box = copy.Find("Box");
            Assert.AreEqual(Crate, SourceOf(box), "the nested prefab lost its link");
            Assert.AreEqual(9f, box.GetComponent<Rigidbody>().mass, "the override is gone");
            Assert.IsNotNull(PrefabUtility.GetPropertyModifications(box.gameObject));
            CollectionAssert.AreEqual(new[] { "Orc", "Orc2", "Rack" }, Children(Load(Squad).transform), "not right after the original");
        }

        [Test]
        public void ADuplicatedInstanceKeepsItsLinkInAScene()
        {
            Apply("EditScene", Scene, @"{'Op': 'Set', 'Path': 'Crate', 'Component': 'Rigidbody', 'Properties': {'m_Mass': 9}},
                {'Op': 'Duplicate', 'Path': 'Crate', 'Name': 'Crate2', 'Position': [2, 0, 5], 'Rotation': [0, 90, 0], 'Scale': [2, 2, 2], 'Active': false}");
            Scene scene = EditorSceneManager.OpenScene(Scene, OpenSceneMode.Additive);
            try
            {
                GameObject[] roots = scene.GetRootGameObjects();
                CollectionAssert.AreEqual(new[] { "Crate", "Crate2" }, roots.Select(g => g.name).ToArray());
                Transform copy = roots[1].transform;
                Assert.AreEqual(Crate, SourceOf(copy));
                Assert.AreEqual(9f, copy.GetComponent<Rigidbody>().mass);
                AreClose(new Vector3(2, 0, 5), copy.localPosition, "position");
                AreClose(new Vector3(0, 90, 0), copy.localEulerAngles, "rotation");
                AreClose(new Vector3(2, 2, 2), copy.localScale, "scale");
                Assert.IsFalse(copy.gameObject.activeSelf);
                Assert.IsTrue(roots[0].activeSelf);
            }
            finally
            {
                EditorSceneManager.CloseScene(scene, true);
            }
        }

        [Test]
        public void AnEmptyParentPutsTheCopyAtTheSceneRoot()
        {
            Apply("EditScene", Scene, "{'Op': 'Duplicate', 'Path': 'Crate/Mesh', 'Parent': '', 'Name': 'Free'}");
            Scene scene = EditorSceneManager.OpenScene(Scene, OpenSceneMode.Additive);
            try
            {
                CollectionAssert.AreEqual(new[] { "Crate", "Free" }, scene.GetRootGameObjects().Select(g => g.name).ToArray());
            }
            finally
            {
                EditorSceneManager.CloseScene(scene, true);
            }
        }

        [Test]
        public void AReferenceInsideTheCopyStaysInside()
        {
            MakeSquad();
            Apply("EditPrefab", Squad, "{'Op': 'Duplicate', 'Path': 'Squad/Orc', 'Name': 'Orc2'}");
            Transform root = Load(Squad).transform;
            Transform orc = root.Find("Orc");
            Transform copy = root.Find("Orc2");
            Assert.AreSame(copy.Find("Gun").GetComponent<Gun>(), copy.GetComponent<PlayerController>().weapon, "inside");
            Assert.AreSame(root.Find("Rack").GetComponent<Gun>(), copy.Find("Gun").GetComponent<PlayerController>().weapon, "outside");
            Assert.AreSame(orc.Find("Gun").GetComponent<Gun>(), root.GetComponent<PlayerController>().weapon, "from outside");
            Assert.AreSame(orc.Find("Gun").GetComponent<Gun>(), orc.GetComponent<PlayerController>().weapon, "the original");
        }

        [Test]
        public void ADuplicateWithoutNameTakesUnitysNumberingAndAnotherParent()
        {
            MakeSquad();
            RunResult r = Ok("EditPrefab", Targets(Squad, "{'Op': 'Duplicate', 'Path': 'Squad/Orc'}"));
            Assert.IsTrue(r.Plan.Any(p => ((string)p["Detail"] ?? "").Contains("Squad/Orc (1)")), string.Join("\n", r.Lines.ToArray()));

            Apply("EditPrefab", Squad, "{'Op': 'Duplicate', 'Path': 'Squad/Orc/Gun', 'Parent': 'Squad/Rack'}, {'Op': 'Duplicate', 'Path': 'Squad/Orc', 'SiblingIndex': 0}");
            Transform root = Load(Squad).transform;
            CollectionAssert.AreEqual(new[] { "Orc (1)", "Orc", "Rack" }, Children(root));
            Assert.AreEqual(1, root.Find("Rack").childCount);
            Assert.AreEqual(2, root.Find("Orc").childCount, "the original changed");
        }

        [Test]
        public void ADuplicateInsideAPrefabInstanceIsAnAddedObject()
        {
            Apply("EditScene", Scene, "{'Op': 'Duplicate', 'Path': 'Crate/Mesh', 'Name': 'Mesh2'}");
            Scene scene = EditorSceneManager.OpenScene(Scene, OpenSceneMode.Additive);
            try
            {
                Transform copy = scene.GetRootGameObjects()[0].transform.Find("Mesh2");
                Assert.IsNotNull(copy);
                Assert.IsTrue(PrefabUtility.IsAddedGameObjectOverride(copy.gameObject));
                Assert.IsNotNull(copy.GetComponent<MeshRenderer>());
            }
            finally
            {
                EditorSceneManager.CloseScene(scene, true);
            }
        }

        [Test]
        public void DuplicateRefusesThePrefabRootAndItsOwnInside()
        {
            MakeSquad();
            string before = Text(Squad);
            RunResult r = Run("EditPrefab", Targets(Squad, "{'Op': 'Duplicate', 'Path': 'Squad'}") + " -apply");
            Assert.AreEqual(1, r.ExitCode);
            StringAssert.Contains("cannot duplicate the prefab root", string.Join("\n", r.Lines.ToArray()));
            r = Run("EditPrefab", Targets(Squad, "{'Op': 'Duplicate', 'Path': 'Squad/Orc', 'Parent': 'Squad/Orc/Gun'}") + " -apply");
            Assert.AreEqual(1, r.ExitCode);
            StringAssert.Contains("into itself", string.Join("\n", r.Lines.ToArray()));
            Assert.AreEqual(before, Text(Squad));
        }

        [Test]
        public void AnAddedInstanceIsPlaced()
        {
            MakeSquad();
            Apply("EditPrefab", Squad, @"{'Op': 'AddPrefabInstance', 'Parent': 'Squad/Rack', 'Prefab': '" + Crate + @"', 'Name': 'Spare', 'Position': [2, 0, 5], 'Rotation': [0, 90, 0], 'Scale': [1, 2, 3]},
                {'Op': 'AddGameObject', 'Parent': 'Squad', 'Name': 'Mark', 'Position': [1, 2, 3], 'Rotation': [0, 45, 0], 'Scale': [2, 2, 2]}");
            Transform spare = Load(Squad).transform.Find("Rack/Spare");
            AreClose(new Vector3(2, 0, 5), spare.localPosition, "instance position");
            AreClose(new Vector3(0, 90, 0), spare.localEulerAngles, "instance rotation");
            AreClose(new Vector3(1, 2, 3), spare.localScale, "instance scale");
            Transform mark = Load(Squad).transform.Find("Mark");
            AreClose(new Vector3(1, 2, 3), mark.localPosition, "position");
            AreClose(new Vector3(0, 45, 0), mark.localEulerAngles, "rotation");
            AreClose(new Vector3(2, 2, 2), mark.localScale, "scale");

            Apply("EditScene", Scene, "{'Op': 'AddPrefabInstance', 'Prefab': '" + Crate + "', 'Name': 'Far', 'Position': [7, 0, 0]}");
            Scene scene = EditorSceneManager.OpenScene(Scene, OpenSceneMode.Additive);
            try
            {
                Transform far = scene.GetRootGameObjects().First(g => g.name == "Far").transform;
                AreClose(new Vector3(7, 0, 0), far.localPosition, "kept in the saved scene");
            }
            finally
            {
                EditorSceneManager.CloseScene(scene, true);
            }
        }

        [TestCase("[1, 2]")]
        [TestCase("[1, 2, 3, 4]")]
        [TestCase("5")]
        [TestCase("[1, 'a', 3]")]
        public void APositionTakesThreeNumbers(string value)
        {
            RunResult r = Run("EditScene", Targets(Scene, "{'Op': 'AddGameObject', 'Name': 'X', 'Position': " + value + "}"));
            Assert.AreEqual(1, r.ExitCode);
            StringAssert.Contains("Position: takes [x, y, z]", string.Join("\n", r.Lines.ToArray()));
        }

        [Test]
        public void ARectTransformRefusesPosition()
        {
            RunResult r = Run("EditScene", Targets(Scene, "{'Op': 'AddGameObject', 'Name': 'Ui', 'RectTransform': true, 'Position': [1, 0, 0]}") + " -apply");
            Assert.AreEqual(1, r.ExitCode);
            StringAssert.Contains("a RectTransform is placed with Set and m_AnchoredPosition", string.Join("\n", r.Lines.ToArray()));
            StringAssert.DoesNotContain("m_Name: Ui", Text(Scene));
            Apply("EditScene", Scene, "{'Op': 'AddGameObject', 'Name': 'Ui', 'RectTransform': true, 'Rotation': [0, 0, 90], 'Scale': [2, 2, 1]}");
            StringAssert.Contains("m_Name: Ui", Text(Scene));
        }

        [Test]
        public void ADryRunDuplicatesNothing()
        {
            MakeSquad();
            string before = Text(Squad);
            string scene = Text(Scene);
            RunResult r = Ok("EditPrefab", Targets(Squad, "{'Op': 'Duplicate', 'Path': 'Squad/Orc', 'Name': 'Orc2'}"));
            Assert.IsTrue(r.Plan.Any(p => (string)p["Action"] == "op" && ((string)p["Detail"]).Contains("Squad/Orc2")),
                string.Join("\n", r.Lines.ToArray()));
            Ok("EditScene", Targets(Scene, "{'Op': 'Duplicate', 'Path': 'Crate'}"));
            Assert.AreEqual(before, Text(Squad));
            Assert.AreEqual(scene, Text(Scene));
        }

        [Test]
        public void CreateAssetOpsDuplicate()
        {
            string path = Folder + "/Pair.prefab";
            Ok("CreateAsset", Spec(@"{'Assets': [{'Kind': 'Prefab', 'Path': '" + path + @"', 'Root': 'Pair', 'Ops': [
                {'Op': 'AddPrefabInstance', 'Parent': 'Pair', 'Prefab': '" + Crate + @"', 'Name': 'Left'},
                {'Op': 'Duplicate', 'Path': 'Pair/Left', 'Name': 'Right', 'Position': [1, 0, 0]}]}]}"));
            Assert.AreEqual(Crate, SourceOf(Load(path).transform.Find("Right")));
            AreClose(new Vector3(1, 0, 0), Load(path).transform.Find("Right").localPosition, "position");
        }

        // A prefab's copy lives in a preview scene, the user's Ctrl+Z and Selection are not its business.
        [Test]
        public void ADuplicateInAPrefabLeavesUndoAndSelectionAlone()
        {
            MakeSquad();
            var mine = new GameObject("Before");
            try
            {
                Selection.objects = new Object[] { mine };
                Undo.IncrementCurrentGroup();
                Undo.RecordObject(mine, "Mine");
                mine.name = "Mine";
                Undo.FlushUndoRecordObjects();
                Undo.IncrementCurrentGroup();
                Apply("EditPrefab", Squad, "{'Op': 'Duplicate', 'Path': 'Squad/Orc'}");
                CollectionAssert.AreEqual(new Object[] { mine }, Selection.objects, "the selection changed");
                Undo.PerformUndo();
                Assert.AreEqual("Before", mine.name, "the run left an undo step of its own");
            }
            finally
            {
                Object.DestroyImmediate(mine);
                Selection.objects = new Object[0];
            }
        }

        // The scene is open, as it is in the editor: one Ctrl+Z takes the whole run back and no more, and what was
        // selected stays selected.
        [Test]
        public void ADuplicateInAnOpenSceneIsOneUndoStep()
        {
            Apply("EditScene", Scene, "{'Op': 'AddGameObject', 'Name': 'Group'}, {'Op': 'AddGameObject', 'Parent': 'Group', 'Name': 'Orc'}");
            Scene open = EditorSceneManager.OpenScene(Scene, OpenSceneMode.Additive);
            try
            {
                GameObject group = open.GetRootGameObjects().First(g => g.name == "Group");
                Undo.IncrementCurrentGroup();
                Undo.RecordObject(group, "Mine");
                group.name = "Mine";
                Undo.FlushUndoRecordObjects();
                EditorSceneManager.SaveScene(open);
                Undo.IncrementCurrentGroup();
                Selection.objects = new Object[] { group };
                Undo.IncrementCurrentGroup();
                Apply("EditScene", Scene, @"{'Op': 'Duplicate', 'Path': 'Mine/Orc', 'Name': 'Orc2'},
                    {'Op': 'Duplicate', 'Path': 'Crate', 'Name': 'Crate2'}");
                Assert.AreEqual(2, group.transform.childCount);
                Assert.AreEqual(3, open.GetRootGameObjects().Length);
                CollectionAssert.AreEqual(new Object[] { group }, Selection.objects, "the selection changed");

                Undo.PerformUndo();
                Assert.AreEqual(1, group.transform.childCount, "one step did not take the copy in the group back");
                Assert.AreEqual(2, open.GetRootGameObjects().Length, "one step did not take the root copy back");
                Assert.AreEqual("Mine", group.name, "one step took more than the run");
                CollectionAssert.AreEqual(new Object[] { group }, Selection.objects, "the selection changed on undo");
            }
            finally
            {
                SceneSession.SavedOpenScenes.Clear();
                EditorSceneManager.CloseScene(open, true);
                Selection.objects = new Object[0];
            }
        }
    }
}
