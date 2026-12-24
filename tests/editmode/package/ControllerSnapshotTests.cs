using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DotAsset.Tests
{
    // The snapshot of a controller, its state machines, states and blend trees. Unity 2022.3 and 6000.0 log an
    // assertion when most of them are cloned, which failed the target, with or without a missing script.
    public sealed class ControllerSnapshotTests : RunFixture
    {
        const string Guid = "0123456789abcdef0123456789abcdef";
        static readonly string Rig = Folder + "/Rig.controller";
        static readonly string Swing = Folder + "/Swing.anim";
        static readonly string Sway = Folder + "/Sway.anim";

        // Behaviours on a state, a sub-state machine and a synced layer, which also has a motion, a blend tree and
        // transitions. With broken, one behaviour of each has a missing script.
        static void NewRig(bool broken)
        {
            AssetDatabase.CreateAsset(new AnimationClip(), Swing);
            AssetDatabase.CreateAsset(new AnimationClip(), Sway);
            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(Swing);
            AnimatorController controller = AnimatorController.CreateAnimatorControllerAtPath(Rig);
            controller.AddParameter("Speed", AnimatorControllerParameterType.Float);
            AnimatorStateMachine root = controller.layers[0].stateMachine;
            AnimatorState mixed = root.AddState("Mixed");
            mixed.motion = clip;
            mixed.AddStateMachineBehaviour<RunTestGoneBehaviour>();
            mixed.AddStateMachineBehaviour<RunTestBehaviour>();
            AnimatorStateMachine sub = root.AddStateMachine("Sub");
            sub.AddStateMachineBehaviour<RunTestGoneBehaviour>();
            sub.AddStateMachineBehaviour<RunTestBehaviour>();
            AnimatorState deep = sub.AddState("Deep");
            mixed.AddTransition(deep).AddCondition(AnimatorConditionMode.Greater, 0.5f, "Speed");
            root.AddAnyStateTransition(mixed);
            root.AddStateMachineTransition(sub, mixed);
            BlendTree tree;
            controller.CreateBlendTreeInController("Blend", out tree);
            tree.AddChild(clip);
            controller.AddLayer("Synced");
            AnimatorControllerLayer[] layers = controller.layers;
            layers[1].syncedLayerIndex = 0;
            controller.layers = layers;
            controller.SetStateEffectiveMotion(deep, clip, 1);
            controller.AddEffectiveStateMachineBehaviour<RunTestGoneBehaviour>(deep, 1);
            controller.AddEffectiveStateMachineBehaviour<RunTestBehaviour>(deep, 1);
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssetIfDirty(controller);
            if (broken)
            {
                string text = Text(Rig);
                AssetDatabase.DeleteAsset(Rig);
                Import(text.Replace(AssetDatabase.AssetPathToGUID(ScriptPath<RunTestGoneBehaviour>()), Guid));
            }
        }

        static void Import(string text)
        {
            File.WriteAllText(Absolute(Rig), text);
            AssetDatabase.ImportAsset(Rig, ImportAssetOptions.ForceUpdate);
        }

        static Object[] Objects()
        {
            return AssetDatabase.LoadAllAssetsAtPath(Rig).Where(o => o != null).ToArray();
        }

        // Every serialized property of every object in the file, and whether the object has unsaved changes.
        static string[] State()
        {
            return State(Objects());
        }

        internal static string[] State(Object[] objects)
        {
            var lines = new List<string>();
            foreach (Object o in objects)
            {
                string id = Id(o);
                lines.Add(id + " dirty " + EditorUtility.IsDirty(o));
                using (var so = new SerializedObject(o))
                {
                    SerializedProperty p = so.GetIterator();
                    while (p.Next(true))
                    {
                        if (p.propertyType == SerializedPropertyType.ObjectReference)
                        {
                            lines.Add(id + " " + p.propertyPath + " = " + Id(p.objectReferenceValue));
                        }
                        else if (p.propertyType != SerializedPropertyType.Generic)
                        {
                            lines.Add(id + " " + p.propertyPath + " = " + p.boxedValue);
                        }
                    }
                }
            }
            lines.Sort(StringComparer.Ordinal);
            return lines.ToArray();
        }

        static string Id(Object o)
        {
            string guid;
            long id;
            return o == null ? "none" : AssetDatabase.TryGetGUIDAndLocalFileIdentifier(o, out guid, out id) ? guid + "/" + id : "not in a file: " + o;
        }

        static int Loaded()
        {
            return Resources.FindObjectsOfTypeAll<AnimatorController>().Length + Resources.FindObjectsOfTypeAll<AnimatorStateMachine>().Length
                + Resources.FindObjectsOfTypeAll<AnimatorState>().Length + Resources.FindObjectsOfTypeAll<StateMachineBehaviour>().Length;
        }

        // The run changes the objects, then Unity cannot write the file because another program holds it.
        static void FailsUnchanged(string run, string args)
        {
            string[] state = State();
            int loaded = Loaded();
            byte[] before = File.ReadAllBytes(Absolute(Rig));
            RunResult r;
            using (new FileStream(Absolute(Rig), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                r = Run(run, args + " -apply");
            }
            string lines = string.Join("\n", r.Lines.ToArray());
            Assert.AreEqual(1, r.ExitCode, lines);
            // The held file is the reason, not the snapshot.
            StringAssert.DoesNotContain("Assertion failed", lines);
            StringAssert.Contains("cannot read the file", lines);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(Absolute(Rig)), "the file changed after all\n" + lines);
            CollectionAssert.AreEqual(state, State(), "the objects are not what they were\n" + lines);
            Assert.AreEqual(loaded, Loaded(), "the run left objects in memory\n" + lines);
        }

        [Test]
        public void RemapReferenceWritesAHealthyController()
        {
            NewRig(false);
            string swing = AssetDatabase.AssetPathToGUID(Swing);
            StringAssert.Contains(swing, Text(Rig));
            Ok("RemapReference", "-from=" + Swing + " -to=" + Sway + " -scandir=" + Folder + " -apply");
            StringAssert.DoesNotContain(swing, Text(Rig));
            StringAssert.Contains(AssetDatabase.AssetPathToGUID(Sway), Text(Rig));
        }

        [Test]
        public void AFailedRemapLeavesTheController([Values(false, true)] bool broken)
        {
            NewRig(broken);
            FailsUnchanged("RemapReference", "-from=" + Swing + " -to=" + Sway + " -scandir=" + Folder);
        }

        [TestCase("Mixed", "AnimatorState", "'m_Speed': 2, 'm_Name': 'Other'")]
        [TestCase("Sub", "AnimatorStateMachine", "'m_AnyStatePosition': [7, 7, 0]")]
        [TestCase("Blend", "UnityEditor.Animations.BlendTree", "'m_MaxThreshold': 7")]
        public void AFailedEditAssetLeavesTheController(string sub, string type, string properties)
        {
            NewRig(true);
            FailsUnchanged("EditAsset", Spec("{'Targets': [{'AssetPath': '" + Rig + "', 'Sub': '" + sub + "', 'SubType': '" + type + "', 'Properties': {" + properties + "}}]}"));
        }

        // Every list emptied and every name changed, then dropped. The next save must write what it would have written
        // without the edit, a synced layer's motion and its link to a behaviour with a missing script included.
        [Test]
        public void ADroppedSnapshotRestoresEveryList()
        {
            NewRig(true);
            string text = Text(Rig);
            string untouched = Saved();
            StringAssert.IsMatch(@"m_Behaviours:\r?\n    - m_State: .*\r?\n      m_StateMachineBehaviours:\r?\n      - .*\r?\n      - ", untouched);
            StringAssert.IsMatch(@"m_Motions:\r?\n    - serializedVersion: .*\r?\n      m_State: .*\r?\n      m_Motion: .*guid: " + AssetDatabase.AssetPathToGUID(Swing), untouched);
            Import(text);
            Object[] objects = Objects();
            var state = objects.OfType<AnimatorState>().First(s => s.name == "Blend");
            EditorUtility.SetDirty(state);
            string[] before = State();
            int loaded = Loaded();
            List<AssetSnapshot> snapshots = objects.Select(o => new AssetSnapshot(o)).ToList();
            foreach (Object o in objects)
            {
                using (var so = new SerializedObject(o))
                {
                    so.FindProperty("m_Name").stringValue = "Changed";
                    foreach (string list in new[] { "m_StateMachineBehaviours", "m_ChildStates", "m_ChildStateMachines", "m_StateMachineTransitions", "m_AnyStateTransitions", "m_Transitions", "m_Childs", "m_AnimatorParameters", "m_AnimatorLayers" })
                    {
                        SerializedProperty p = so.FindProperty(list);
                        if (p != null)
                        {
                            p.arraySize = 0;
                        }
                    }
                    so.ApplyModifiedPropertiesWithoutUndo();
                }
                EditorUtility.SetDirty(o);
            }
            CollectionAssert.AreNotEqual(before, State());
            foreach (AssetSnapshot s in snapshots)
            {
                s.Dispose();
            }
            // Blend had unsaved changes before and keeps them, nothing else has any.
            CollectionAssert.AreEqual(before, State());
            Assert.AreEqual(loaded, Loaded(), "the snapshots left objects in memory");
            Assert.AreEqual(untouched, Saved());
        }

        static string Saved()
        {
            foreach (Object o in Objects())
            {
                EditorUtility.SetDirty(o);
            }
            AssetDatabase.SaveAssetIfDirty(AssetDatabase.LoadMainAssetAtPath(Rig));
            return Text(Rig);
        }
    }
}
