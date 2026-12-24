using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // A curve key keeps its broken flag when it is written back.
    public sealed class AnimationClipBrokenTests : RunFixture
    {
        const string Property = "m_LocalPosition.x";
        static readonly string Clip = Folder + "/Broken.anim";

        // Unbroken and broken keys with auto, linear, constant and free sides.
        static AnimationCurve Mixed()
        {
            var curve = new AnimationCurve(new Keyframe(0, 0), new Keyframe(1, 2), new Keyframe(2, 1, 0.5f, 0.5f),
                new Keyframe(3, 4, 1, -1), new Keyframe(4, 0), new Keyframe(5, 3));
            Key(curve, 0, AnimationUtility.TangentMode.ClampedAuto, AnimationUtility.TangentMode.ClampedAuto, false);
            Key(curve, 1, AnimationUtility.TangentMode.Linear, AnimationUtility.TangentMode.Free, true);
            Key(curve, 2, AnimationUtility.TangentMode.Free, AnimationUtility.TangentMode.Free, false);
            Key(curve, 3, AnimationUtility.TangentMode.Free, AnimationUtility.TangentMode.Free, true);
            Key(curve, 4, AnimationUtility.TangentMode.ClampedAuto, AnimationUtility.TangentMode.Constant, true);
            Key(curve, 5, AnimationUtility.TangentMode.ClampedAuto, AnimationUtility.TangentMode.ClampedAuto, false);
            return curve;
        }

        static void Key(AnimationCurve curve, int i, AnimationUtility.TangentMode left, AnimationUtility.TangentMode right, bool broken)
        {
            AnimationUtility.SetKeyLeftTangentMode(curve, i, left);
            AnimationUtility.SetKeyRightTangentMode(curve, i, right);
            AnimationUtility.SetKeyBroken(curve, i, broken);
        }

        static void NewMixedClip()
        {
            var clip = new AnimationClip();
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("", typeof(Transform), Property), Mixed());
            AssetDatabase.CreateAsset(clip, Clip);
        }

        static JToken Keys()
        {
            return Export("AnimationClipExport", Clip, "-full").SelectTokens("..Keys").First();
        }

        RunResult Edit(string op, string rest)
        {
            return Ok("EditAnimationClip", Spec("{'Targets': [{'AssetPath': '" + Clip + "', 'Ops': [{'Op': '" + op
                + "', 'Path': '', 'Type': 'Transform', 'Property': '" + Property + "', " + rest + "}]}]}") + " -apply");
        }

        static bool[] Broken()
        {
            AnimationClip clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(Clip);
            AnimationCurve curve = AnimationUtility.GetEditorCurve(clip, EditorCurveBinding.FloatCurve("", typeof(Transform), Property));
            return Enumerable.Range(0, curve.length).Select(i => AnimationUtility.GetKeyBroken(curve, i)).ToArray();
        }

        [Test]
        public void ExportedKeysWrittenBackChangeNothing()
        {
            NewMixedClip();
            JToken keys = Keys();
            string before = Text(Clip);
            Edit("SetCurve", "'Keys': " + keys);
            Assert.AreEqual(keys.ToString(), Keys().ToString());
            Assert.AreEqual(before, Text(Clip));
        }

        [Test]
        public void KeysThatStayKeepTheirBrokenFlag()
        {
            NewMixedClip();
            Edit("SetKeys", "'Keys': [{'Time': 6, 'Value': 1}]");
            CollectionAssert.AreEqual(new[] { false, true, false, true, true, false }, Broken().Take(6).ToArray(), "after SetKeys");
            Edit("RemoveKeys", "'Times': [6]");
            CollectionAssert.AreEqual(new[] { false, true, false, true, true, false }, Broken(), "after RemoveKeys");
        }

        // What a spec leaves out is as it was: Unity marks a key broken when a mode is set on it. Broken as given wins.
        [Test]
        public void TheBrokenFlagASpecGivesOrLeavesOut()
        {
            NewMixedClip();
            Edit("SetCurve", "'Keys': [{'Time': 0, 'Value': 1}, {'Time': 1, 'Value': 2, 'InTangent': 1, 'OutTangent': 2},"
                + " {'Time': 2, 'Value': 1, 'InMode': 'Linear'}, {'Time': 3, 'Value': 1, 'InMode': 'ClampedAuto', 'OutMode': 'ClampedAuto'},"
                + " {'Time': 4, 'Value': 1, 'InMode': 'ClampedAuto', 'OutMode': 'ClampedAuto', 'Broken': false},"
                + " {'Time': 5, 'Value': 1, 'Broken': true}, {'Time': 6, 'Value': 1, 'Broken': false}]");
            CollectionAssert.AreEqual(new[] { true, false, true, true, false, true, false }, Broken());
        }
    }
}
