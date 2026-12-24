using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DotAsset.Tests
{
    // The same cases again: a file another program holds, so that nothing can read it.
    public sealed partial class TargetGuardTests
    {
        // Nobody lets go of the file here, so waiting for it only costs time.
        static FileStream Hold(string path, FileShare share)
        {
            DotAssetPaths.Tries = 2;
            for (int i = 0; ; i++)
            {
                try
                {
                    // Unity keeps a file open it could not load everything from.
                    AssetDatabase.ReleaseCachedFileHandles();
                    return new FileStream(Absolute(path), FileMode.Open, FileAccess.ReadWrite, share);
                }
                catch (IOException)
                {
                    if (i == 20)
                    {
                        throw;
                    }
                    System.Threading.Thread.Sleep(50);
                }
            }
        }

        [TearDown]
        public void LetGo()
        {
            DotAssetPaths.Tries = 40;
        }

        // A second good target would be lost with a run that ends on the first, so no run may end on a locked file.
        [Test]
        public void AFullyLockedFileFailsAlone([ValueSource("DiskCases")] string name, [Values("", " -apply")] string apply)
        {
            Guarded g = OnDisk[name](this);
            RunResult r;
            using (Hold(g.Path + (g.Meta ? ".meta" : string.Empty), FileShare.None))
            {
                r = Run(RunOf(name), g.Args + apply, g.Asset == null ? new string[0] : new[] { g.Asset });
            }
            Assert.IsFalse(Lines(r).Contains("unhandled"), Lines(r));
            Assert.IsTrue(apply.Length == 0 && r.ExitCode == 0 || r.FailedTargets.Count > 0, Lines(r));
        }

        const string Other = Folder + "/Other.controller";

        // A clip Arm that both controllers hold.
        static void TwoControllers()
        {
            Assert.IsTrue(AssetDatabase.CopyAsset(Door, Other));
            foreach (string path in new[] { Door, Other })
            {
                var clip = new AnimationClip { name = "In" };
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Arm", typeof(Transform), "m_LocalPosition.x"), AnimationCurve.Linear(0, 0, 1, 2));
                AnimationUtility.SetObjectReferenceCurve(clip, EditorCurveBinding.PPtrCurve("Arm", typeof(MeshRenderer), "m_Materials.Array.data[0]"),
                    new[] { new ObjectReferenceKeyframe { time = 0, value = AssetDatabase.LoadAssetAtPath<Material>(Red) } });
                AssetDatabase.AddObjectToAsset(clip, path);
                AssetDatabase.SaveAssetIfDirty(AssetDatabase.LoadMainAssetAtPath(path));
            }
        }

        // Every run that asks ControllerBehaviours what a save would drop, which reads the file.
        [Test]
        public void ALockedControllerLeavesTheOtherOneToTheRun(
            [Values("EditAnimatorController", "EditAsset", "EditAnimationClip", "RebindAnimation", "RemapReference", "ResaveAsset")] string run,
            [Values("", " -apply")] string apply)
        {
            TwoControllers();
            NewBlue();
            Func<string, string> both = rest => Spec("{'Targets': [{'AssetPath': '" + Door + "', " + rest + "}, {'AssetPath': '" + Other + "', " + rest + "}]}");
            string args = run == "EditAnimatorController" ? both("'Ops': [{'Op': 'AddParameter', 'Name': 'P', 'Type': 'Int'}]")
                : run == "EditAsset" ? both("'Sub': 'Closed', 'Properties': {'m_Speed': 2}")
                : run == "EditAnimationClip" ? both("'Clip': 'In', 'Settings': {'LoopTime': true}")
                : run == "RebindAnimation" ? "-from=Arm -to=Leg -scandir=" + Folder + " -atomic=false"
                : run == "RemapReference" ? "-from=" + Red + " -to=" + Blue + " -scandir=" + Folder + " -atomic=false"
                : "-atomic=false";
            string before = Text(Other);
            RunResult r;
            using (Hold(Door, FileShare.None))
            {
                r = Run(run, args + apply, run == "ResaveAsset" ? new[] { Door, Other } : new string[0]);
            }
            Assert.AreEqual(1, r.ExitCode, Lines(r));
            CollectionAssert.AreEqual(new[] { Door }, r.FailedTargets.Select(t => t.Split(' ')[0]), Lines(r));
            Assert.IsTrue(r.Lines.Any(l => l.StartsWith("E ") && l.Contains(Door) && l.Contains("cannot read the file")), "no reason, " + Lines(r));
            if (run != "ResaveAsset")
            {
                Assert.AreEqual(apply.Length > 0, before != Text(Other), Lines(r));
            }
        }

#if UNITY_6000_0_OR_NEWER
        // Unity knows no type for an .asset whose main script is gone, so the file is read before it is a target.
        [Test]
        public void ALockedAssetWithoutATypeFailsAlone([Values("", " -apply")] string apply)
        {
            string ghost = NewPrefab<RunTestOld>();
            Rewrite(ghost, AssetDatabase.AssetPathToGUID(ScriptPath<RunTestOld>()), GhostGuid);
            string bundle = NewBundle();
            string text = Text(bundle).Replace(AssetDatabase.AssetPathToGUID(ScriptPath<ItemDefinition>()), GhostGuid);
            AssetDatabase.DeleteAsset(bundle);
            File.WriteAllText(Absolute(bundle), text);
            AssetDatabase.ImportAsset(bundle);
            Assert.IsNull(AssetDatabase.GetMainAssetTypeAtPath(bundle));
            RunResult r;
            using (Hold(bundle, FileShare.None))
            {
                r = Run("RemoveMissingScripts", "-atomic=false" + apply, bundle, ghost);
            }
            CollectionAssert.AreEqual(new[] { bundle }, r.FailedTargets, Lines(r));
            Assert.AreEqual(apply.Length > 0, !Text(ghost).Contains(GhostGuid), Lines(r));
        }
#endif
    }
}
