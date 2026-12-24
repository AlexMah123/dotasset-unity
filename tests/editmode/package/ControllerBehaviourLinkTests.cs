using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace DotAsset.Tests
{
    // Unity drops a state's link to a behaviour whose script is missing when it loads a controller, so every save by
    // Unity loses it. The runs that save a controller say so.
    public sealed class ControllerBehaviourLinkTests : RunFixture
    {
        const string Guid = "0123456789abcdef0123456789abcdef";
        static readonly string Ghost = Folder + "/Ghost.controller";

        static readonly string Swing = Folder + "/Swing.anim";
        static readonly string Sway = Folder + "/Sway.anim";

        // Behaviours with a missing script on the state Haunted, the sub-state machine Sub and its state Sub/Deep.
        // Haunted plays Swing.anim, Sub/Deep a clip inside the controller.
        static void NewGhost()
        {
            AssetDatabase.CreateAsset(new AnimationClip(), Swing);
            AssetDatabase.CreateAsset(new AnimationClip(), Sway);
            AnimatorController controller = AnimatorController.CreateAnimatorControllerAtPath(Ghost);
            AnimatorStateMachine root = controller.layers[0].stateMachine;
            AnimatorState haunted = root.AddState("Haunted");
            haunted.motion = AssetDatabase.LoadAssetAtPath<AnimationClip>(Swing);
            haunted.AddStateMachineBehaviour<RunTestGoneBehaviour>();
            haunted.AddStateMachineBehaviour<RunTestBehaviour>();
            AnimatorStateMachine sub = root.AddStateMachine("Sub");
            sub.AddStateMachineBehaviour<RunTestGoneBehaviour>();
            AnimatorState deep = sub.AddState("Deep");
            deep.AddStateMachineBehaviour<RunTestGoneBehaviour>();
            var inner = new AnimationClip { name = "Inner" };
            AnimationUtility.SetEditorCurve(inner, EditorCurveBinding.FloatCurve("Leg", typeof(Transform), "m_LocalPosition.x"), AnimationCurve.Linear(0, 0, 1, 1));
            AssetDatabase.AddObjectToAsset(inner, controller);
            deep.motion = inner;
            AssetDatabase.SaveAssetIfDirty(controller);
            string text = Text(Ghost);
            string guid = AssetDatabase.AssetPathToGUID(ScriptPath<RunTestGoneBehaviour>());
            AssetDatabase.DeleteAsset(Ghost);
            File.WriteAllText(Absolute(Ghost), text.Replace(guid, Guid));
            AssetDatabase.ImportAsset(Ghost);
        }

        // The entries of behaviour lists that point to an object with the missing script. The object itself stays.
        static int Links()
        {
            string text = Text(Ghost);
            return Regex.Matches(text, @"^--- !u!114 &(-?\d+)\r?\n(?:(?!--- ).*\n)*?  m_Script: \{fileID: -?\d+, guid: " + Guid, RegexOptions.Multiline)
                .Cast<Match>().Sum(m => Regex.Matches(text, "^  - \\{fileID: " + m.Groups[1].Value + "\\}\r?$", RegexOptions.Multiline).Count);
        }

        static string[] Warnings(RunResult r)
        {
            return r.Lines.Where(l => l.StartsWith("W ") && l.Contains("script is missing")).ToArray();
        }

        static void OneWarning(RunResult r, string stage)
        {
            string lines = stage + "\n" + string.Join("\n", r.Lines.ToArray());
            string[] warnings = Warnings(r);
            Assert.AreEqual(1, warnings.Length, lines);
            foreach (string part in new[] { Ghost, "Base Layer/Haunted", "Base Layer/Sub,", "Base Layer/Sub/Deep", "UndoRun" })
            {
                StringAssert.Contains(part, warnings[0], lines);
            }
        }

        // The dry run and the apply warn, the save drops the links and UndoRun brings the file back.
        static void Check(string run, string args, params string[] assets)
        {
            byte[] before = File.ReadAllBytes(Absolute(Ghost));
            RunResult dry = Ok(run, args, assets);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(Absolute(Ghost)), "the dry run wrote");
            RunResult r = Ok(run, args + " -apply", assets);
            Assert.AreEqual(0, Links(), "the save kept the links, nothing to warn of\n" + string.Join("\n", r.Lines.ToArray()));
            OneWarning(dry, "dry run");
            OneWarning(r, "apply");
            Ok("UndoRun", "-run=last -apply");
            CollectionAssert.AreEqual(before, File.ReadAllBytes(Absolute(Ghost)), "UndoRun did not restore the file");
        }

        [Test]
        public void EditAnimatorController()
        {
            NewGhost();
            Check("EditAnimatorController", Spec("{'Targets': [{'AssetPath': '" + Ghost + "', 'Ops': [{'Op': 'AddState', 'Path': 'New'}]}]}"));
        }

        [Test]
        public void EditAsset()
        {
            NewGhost();
            // Nothing to write, nothing to warn of.
            var idle = new List<RunResult>
            {
                Ok("EditAsset", Spec("{'Targets': [{'AssetPath': '" + Ghost + "', 'Sub': 'Inner', 'SubType': 'AnimationClip', 'Properties': {'m_SampleRate': 60}}]}") + " -apply"),
                Ok("RebindAnimation", "-from=Tail -to=Fin -scandir=" + Folder + " -apply"),
                Ok("ResaveAsset", "-metaonly -apply", Ghost),
            };
            Assert.IsEmpty(idle.SelectMany(Warnings).ToArray());
            Assert.AreEqual(3, Links(), "a run that changes nothing wrote the file");
            Check("EditAsset", Spec("{'Targets': [{'AssetPath': '" + Ghost + "', 'Sub': 'Inner', 'SubType': 'AnimationClip', 'Properties': {'m_SampleRate': 24}}]}"));
        }

        [Test]
        public void EditAnimationClip()
        {
            NewGhost();
            Check("EditAnimationClip", Spec("{'Targets': [{'AssetPath': '" + Ghost + "', 'Clip': 'Inner', 'FrameRate': 24}]}"));
        }

        [Test]
        public void RebindAnimation()
        {
            NewGhost();
            Check("RebindAnimation", "-from=Leg -to=Shin -scandir=" + Folder);
        }

        [Test]
        public void RemapReference()
        {
            NewGhost();
            byte[] before = File.ReadAllBytes(Absolute(Ghost));
            string args = "-from=" + Swing + " -to=" + Sway + " -scandir=" + Folder;
            RunResult dry = Ok("RemapReference", args);
            if (Run("RemapReference", args + " -apply").ExitCode != 0)
            {
                // Before 6000.7 Unity fails an assertion on the snapshot of such a controller, nothing is saved.
                CollectionAssert.AreEqual(before, File.ReadAllBytes(Absolute(Ghost)), "a failed remap wrote");
                Assert.Ignore("this Unity cannot remap in a controller with a missing script");
            }
            Assert.AreEqual(0, Links(), "the save kept the links, nothing to warn of");
            OneWarning(dry, "dry run");
            Ok("UndoRun", "-run=last -apply");
            CollectionAssert.AreEqual(before, File.ReadAllBytes(Absolute(Ghost)), "UndoRun did not restore the file");
            OneWarning(Ok("RemapReference", args + " -apply"), "apply");
        }

        [Test]
        public void ResaveAsset()
        {
            NewGhost();
            Check("ResaveAsset", "", Ghost);
        }
    }
}
