using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // One test per spec op no other test runs: -apply, then read the result back through the export.
    public sealed class OpCoverageTests : RunFixture
    {
        const string GhostGuid = "d07a55e7d07a55e7d07a55e7d07a55e7";

        void Edit(string run, string asset, string ops)
        {
            Ok(run, Spec(@"{'Targets': [{'AssetPath': '" + asset + @"', 'Ops': [" + ops + "]}]}") + " -apply");
        }

        static double[] Position(JObject export, string path)
        {
            return Component(export, path, "Transform")["Properties"]["m_LocalPosition"].Select(v => (double)v).ToArray();
        }

        static bool Overrides(JObject export, string property)
        {
            return Node(export, "Crate")["PrefabInstance"]["Overrides"].Any(o => (string)o["Property"] == property);
        }

        [Test]
        public void DeleteRemovesTheObject()
        {
            Edit("EditPrefab", Crate, @"{'Op': 'Delete', 'Path': 'Crate/Mesh'}");
            JObject crate = Export("PrefabExport", Crate);
            Assert.IsNull(Node(crate, "Crate/Mesh"));
            Assert.IsNotNull(Node(crate, "Crate"));
        }

        [Test]
        public void ReparentKeepsTheWorldPositionOnlyWithWorldPositionStays()
        {
            // Arm and both objects start under the root, a Set gives each its position, then two move under Arm.
            Edit("EditPrefab", Crate, @"{'Op': 'AddGameObject', 'Parent': 'Crate', 'Name': 'Arm'},
                {'Op': 'AddGameObject', 'Parent': 'Crate', 'Name': 'Stays'},
                {'Op': 'AddGameObject', 'Parent': 'Crate', 'Name': 'Local'},
                {'Op': 'Set', 'Path': 'Crate/Arm', 'Component': 'Transform', 'Properties': {'m_LocalPosition': [5, 0, 0]}},
                {'Op': 'Set', 'Path': 'Crate/Stays', 'Component': 'Transform', 'Properties': {'m_LocalPosition': [1, 0, 0]}},
                {'Op': 'Set', 'Path': 'Crate/Local', 'Component': 'Transform', 'Properties': {'m_LocalPosition': [1, 0, 0]}},
                {'Op': 'Reparent', 'Path': 'Crate/Stays', 'Parent': 'Crate/Arm', 'WorldPositionStays': true},
                {'Op': 'Reparent', 'Path': 'Crate/Local', 'Parent': 'Crate/Arm', 'WorldPositionStays': false}");
            JObject crate = Export("PrefabExport", Crate);
            Assert.IsNull(Node(crate, "Crate/Stays"));
            CollectionAssert.AreEqual(new[] { -4.0, 0.0, 0.0 }, Position(crate, "Crate/Arm/Stays"), "the world position moved");
            CollectionAssert.AreEqual(new[] { 1.0, 0.0, 0.0 }, Position(crate, "Crate/Arm/Local"), "the local position changed");
        }

        [Test]
        public void RevertOverridesTakesTheComponentsOverrideBack()
        {
            string set = @"{'Op': 'Set', 'Path': 'Crate', 'Component': 'Rigidbody', 'Properties': {'m_Mass': 9}}";
            Edit("EditScene", Scene, set);
            Assert.IsTrue(Overrides(Export("SceneExport", Scene), "m_Mass"), "no override to revert");

            Edit("EditScene", Scene, @"{'Op': 'RevertOverrides', 'Path': 'Crate', 'Component': 'Rigidbody'}");
            Assert.IsFalse(Overrides(Export("SceneExport", Scene), "m_Mass"));

            Edit("EditScene", Scene, set);
            Edit("EditScene", Scene, @"{'Op': 'RevertOverrides', 'Path': 'Crate'}");
            Assert.IsFalse(Overrides(Export("SceneExport", Scene), "m_Mass"), "reverting the whole instance kept it");
        }

        [Test]
        public void UnpackPrefabTurnsTheInstanceIntoPlainObjects()
        {
            Assert.IsNotNull(Node(Export("SceneExport", Scene), "Crate")["PrefabInstance"]);
            Edit("EditScene", Scene, @"{'Op': 'UnpackPrefab', 'Path': 'Crate'}");
            JObject scene = Export("SceneExport", Scene);
            Assert.IsNull(Node(scene, "Crate")["PrefabInstance"]);
            Assert.IsNotNull(Component(scene, "Crate", "Rigidbody"));
            Assert.IsNotNull(Node(scene, "Crate/Mesh"));
        }

        [Test]
        public void RemoveMissingScriptsOpTakesOnlyTheMissingOne()
        {
            string path = Folder + "/Ghost.prefab";
            var go = new GameObject("Ghost");
            go.AddComponent<BoxCollider>();
            go.AddComponent<RunTestOld>();
            PrefabUtility.SaveAsPrefabAsset(go, path);
            Object.DestroyImmediate(go);
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            Rewrite(path, AssetDatabase.AssetPathToGUID(ScriptPath<RunTestOld>()), GhostGuid);

            Edit("EditPrefab", path, @"{'Op': 'RemoveMissingScripts', 'Path': 'Ghost'}");
            StringAssert.DoesNotContain(GhostGuid, Text(path));
            Assert.IsNotNull(Component(Export("PrefabExport", path), "Ghost", "BoxCollider"));
        }

        [Test]
        public void RemoveKeysAndRemoveCurveTakeKeysAndCurvesOut()
        {
            string wave = NewClip();
            Edit("EditAnimationClip", wave, @"{'Op': 'RemoveKeys', 'Path': 'Body/Arm', 'Type': 'Transform', 'Property': 'm_LocalPosition.x', 'Times': [1]}");
            JToken curve = Export("AnimationClipExport", wave)["Clips"][0]["Curves"].Single();
            CollectionAssert.AreEqual(new[] { 0.0 }, curve["Keys"].Select(k => (double)k["Time"]).ToArray());

            Edit("EditAnimationClip", wave, @"{'Op': 'RemoveCurve', 'Path': 'Body/Arm', 'Type': 'Transform', 'Property': 'm_LocalPosition.x'},
                {'Op': 'RemoveCurve', 'Path': 'Body', 'Type': 'MeshRenderer', 'Property': 'm_Materials.Array.data[0]'}");
            JToken clip = Export("AnimationClipExport", wave)["Clips"][0];
            Assert.IsEmpty(clip["Curves"], clip.ToString());
            Assert.IsEmpty(clip["ObjectCurves"], clip.ToString());
        }

        JToken Controller()
        {
            return Export("AnimatorControllerExport", Door);
        }

        JToken Machine()
        {
            return Controller()["Layers"][0]["StateMachine"];
        }

        static JToken State(JToken machine, string path)
        {
            return machine["States"].FirstOrDefault(s => (string)s["Path"] == path);
        }

        static string[] Names(JToken list)
        {
            return list.Select(t => (string)t["Name"]).ToArray();
        }

        [Test]
        public void SetParameterAndRemoveParameterChangeTheParameters()
        {
            Edit("EditAnimatorController", Door, @"{'Op': 'SetParameter', 'Name': 'Open', 'Default': true},
                {'Op': 'AddParameter', 'Name': 'Extra', 'Type': 'Int'}");
            Assert.IsTrue((bool)Controller()["Parameters"][0]["Default"]);

            Edit("EditAnimatorController", Door, @"{'Op': 'RemoveParameter', 'Name': 'Extra'}");
            CollectionAssert.AreEqual(new[] { "Open" }, Names(Controller()["Parameters"]));
        }

        [Test]
        public void AddSetAndRemoveLayerChangeTheLayers()
        {
            Edit("EditAnimatorController", Door, @"{'Op': 'AddLayer', 'Name': 'Upper', 'Weight': 0.5, 'Blending': 'Additive'}");
            JToken added = Controller()["Layers"][1];
            Assert.AreEqual("Upper", (string)added["Name"]);
            Assert.AreEqual(0.5, (double)added["Weight"]);
            Assert.AreEqual("Additive", (string)added["Blending"]);

            Edit("EditAnimatorController", Door, @"{'Op': 'SetLayer', 'Layer': 'Upper', 'NewName': 'Arms', 'Weight': 0.25}");
            JToken changed = Controller()["Layers"][1];
            Assert.AreEqual("Arms", (string)changed["Name"]);
            Assert.AreEqual(0.25, (double)changed["Weight"]);

            Edit("EditAnimatorController", Door, @"{'Op': 'RemoveLayer', 'Layer': 'Arms'}");
            Assert.AreEqual(1, Controller()["Layers"].Count());
        }

        [Test]
        public void SetDefaultStateAndRemoveStateChangeTheStates()
        {
            Assert.AreEqual("Closed", (string)Machine()["DefaultState"]);
            Edit("EditAnimatorController", Door, @"{'Op': 'SetDefaultState', 'State': 'Opened'}");
            Assert.AreEqual("Opened", (string)Machine()["DefaultState"]);

            Edit("EditAnimatorController", Door, @"{'Op': 'RemoveState', 'State': 'Closed'}");
            JToken machine = Machine();
            Assert.IsNull(State(machine, "Closed"));
            Assert.IsNotNull(State(machine, "Opened"));
        }

        [Test]
        public void SetTransitionAndRemoveTransitionChangeTheTransition()
        {
            Edit("EditAnimatorController", Door, @"{'Op': 'SetTransition', 'From': 'Closed', 'To': 'Opened', 'HasExitTime': true, 'ExitTime': 0.5, 'Duration': 0.75}");
            JToken transition = State(Machine(), "Closed")["Transitions"].Single();
            Assert.IsTrue((bool)transition["HasExitTime"]);
            Assert.AreEqual(0.5, (double)transition["ExitTime"]);
            Assert.AreEqual(0.75, (double)transition["Duration"]);

            Edit("EditAnimatorController", Door, @"{'Op': 'RemoveTransition', 'From': 'Closed', 'To': 'Opened'}");
            Assert.IsNull(State(Machine(), "Closed")["Transitions"]);
        }
    }
}
