using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace DotAsset.Tests
{
    // Forms of an export that must tell two cases apart: no reference or a deleted one, the first twin or the second.
    public sealed class ExportFormTests : RunFixture
    {
        const string Twins = Folder + "/Twins.prefab";
        const string Variant = Folder + "/TwinsVariant.prefab";
        const string Gone = Folder + "/Gone.mat";
        const string GhostGuid = "0123456789abcdef0123456789abcdef";

        // Two BoxColliders, two children named Old, two materials and a text.
        static void SaveTwins()
        {
            AssetDatabase.CreateAsset(new Material(AssetDatabase.LoadAssetAtPath<Material>(Red)), Gone);
            var root = new GameObject("Twins", typeof(BoxCollider), typeof(BoxCollider), typeof(RunTestRefs), typeof(MeshRenderer));
            root.GetComponent<RunTestRefs>().note = "full";
            var red = AssetDatabase.LoadAssetAtPath<Material>(Red);
            root.GetComponent<MeshRenderer>().sharedMaterials = new[] { red, red };
            foreach (string name in new[] { "Old", "Other", "Old" })
            {
                new GameObject(name).transform.SetParent(root.transform, false);
            }
            PrefabUtility.SaveAsPrefabAsset(root, Twins);
            Object.DestroyImmediate(root);
        }

        // Saves a variant of Twins.prefab after the change and returns its PrefabInstance.
        static JToken InstanceAfter(System.Action<GameObject> change, string deleted = null)
        {
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(Twins));
            try
            {
                change(instance);
                foreach (Component c in instance.GetComponents<Component>())
                {
                    PrefabUtility.RecordPrefabInstancePropertyModifications(c);
                }
                PrefabUtility.SaveAsPrefabAsset(instance, Variant);
            }
            finally
            {
                Object.DestroyImmediate(instance);
            }
            if (deleted != null)
            {
                AssetDatabase.DeleteAsset(deleted);
                AssetDatabase.ImportAsset(Variant, ImportAssetOptions.ForceUpdate);
            }
            return Export("PrefabExport", Variant)["Hierarchy"][0]["PrefabInstance"];
        }

        static JObject Override(JToken instance, string property)
        {
            JToken entry = instance["Overrides"].FirstOrDefault(o => (string)o["Property"] == property);
            Assert.IsNotNull(entry, "no override of " + property + ": " + instance);
            return (JObject)entry;
        }

        static void IsReference(JToken instance, string property, JToken want)
        {
            JObject entry = Override(instance, property);
            Assert.IsTrue(entry.ContainsKey("Reference"), entry.ToString());
            Assert.IsFalse(entry.ContainsKey("Value"), entry.ToString());
            Assert.IsTrue(JToken.DeepEquals(want, entry["Reference"]), entry.ToString());
        }

        static JObject Missing()
        {
            return new JObject { ["Missing"] = true };
        }

        // FL-4: all three were "Value": "". The last two elements are ones the source does not have.
        [Test]
        public void AnOverrideTellsNoneEmptyTextAndDeletedApart()
        {
            SaveTwins();
            JToken instance = InstanceAfter(go =>
            {
                var gone = AssetDatabase.LoadAssetAtPath<Material>(Gone);
                go.GetComponent<RunTestRefs>().note = "";
                var red = AssetDatabase.LoadAssetAtPath<Material>(Red);
                go.GetComponent<MeshRenderer>().sharedMaterials = new[] { null, gone, red, gone, null };
            }, Gone);
            IsReference(instance, "m_Materials.Array.data[0]", JValue.CreateNull());
            IsReference(instance, "m_Materials.Array.data[1]", Missing());
            IsReference(instance, "m_Materials.Array.data[2]", Red);
            IsReference(instance, "m_Materials.Array.data[3]", Missing());
            JObject note = Override(instance, "note");
            Assert.AreEqual("", (string)note["Value"], note.ToString());
            Assert.IsFalse(note.ContainsKey("Reference"), note.ToString());
            Assert.AreEqual("5", (string)Override(instance, "m_Materials.Array.size")["Value"]);
        }

        // The overrides of a component the instance removed stay in the file, without an object to look at.
        [Test]
        public void AnOverrideOfARemovedComponentTellsNoneAndDeletedApart()
        {
            SaveTwins();
            JToken instance = InstanceAfter(go =>
            {
                var gone = AssetDatabase.LoadAssetAtPath<Material>(Gone);
                go.GetComponent<MeshRenderer>().sharedMaterials = new[] { null, gone };
                PrefabUtility.RecordPrefabInstancePropertyModifications(go.GetComponent<MeshRenderer>());
                Object.DestroyImmediate(go.GetComponent<MeshRenderer>());
            }, Gone);
            Assert.IsTrue(Override(instance, "m_Materials.Array.data[0]").ContainsKey("Target"), instance.ToString());
            IsReference(instance, "m_Materials.Array.data[0]", JValue.CreateNull());
            IsReference(instance, "m_Materials.Array.data[1]", Missing());
        }

        // FL-6: a text cannot grow keys later. A script that is gone was left out.
        [Test]
        public void AStatesBehavioursAreObjects()
        {
            string path = Folder + "/Behaving.controller";
            AnimatorController controller = AnimatorController.CreateAnimatorControllerAtPath(path);
            AnimatorState state = controller.layers[0].stateMachine.AddState("Idle");
            state.AddStateMachineBehaviour<RunTestBehaviour>();
            AnimatorState ghost = controller.layers[0].stateMachine.AddState("Ghost");
            ghost.AddStateMachineBehaviour<RunTestGoneBehaviour>();
            ghost.AddStateMachineBehaviour<RunTestBehaviour>();
            AssetDatabase.SaveAssetIfDirty(controller);
            string text = Text(path);
            string guid = AssetDatabase.AssetPathToGUID(ScriptPath<RunTestGoneBehaviour>());
            StringAssert.Contains(guid, text);
            AssetDatabase.DeleteAsset(path);
            File.WriteAllText(Absolute(path), text.Replace(guid, GhostGuid));
            AssetDatabase.ImportAsset(path);

            JToken states = Export("AnimatorControllerExport", path)["Layers"][0]["StateMachine"]["States"];
            JToken idle = states.First(s => (string)s["Path"] == "Idle")["Behaviours"];
            Assert.IsTrue(JToken.DeepEquals(new JArray(new JObject { ["Type"] = "RunTestBehaviour" }), idle), states.ToString());
            JToken lost = states.First(s => (string)s["Path"] == "Ghost")["Behaviours"];
            Assert.IsTrue(JToken.DeepEquals(new JArray(new JObject { ["Type"] = "(Missing Script)", ["Missing"] = true },
                new JObject { ["Type"] = "RunTestBehaviour" }), lost), states.ToString());
        }

        // FL-8: both variants read the same. Index counts in the source prefab, as a spec for it does.
        [TestCase(0)]
        [TestCase(1)]
        public void ARemovedComponentSaysWhichTwin(int which)
        {
            SaveTwins();
            JToken instance = InstanceAfter(go => Object.DestroyImmediate(go.GetComponents<BoxCollider>()[which]));
            JToken removed = instance["RemovedComponents"].Single();
            Assert.AreEqual("BoxCollider", (string)removed["Type"]);
            Assert.AreEqual(which == 0 ? null : (int?)which, (int?)removed["Index"], removed.ToString());
        }

        [TestCase(0)]
        [TestCase(1)]
        public void ARemovedGameObjectSaysWhichTwin(int which)
        {
            SaveTwins();
            JToken instance = InstanceAfter(go => Object.DestroyImmediate(go.transform.GetChild(which * 2).gameObject));
            JToken removed = instance["RemovedGameObjects"].Single();
            Assert.AreEqual("Old", (string)removed["Name"]);
            Assert.AreEqual(which == 0 ? null : (int?)which, (int?)removed["Index"], removed.ToString());
        }
    }
}
