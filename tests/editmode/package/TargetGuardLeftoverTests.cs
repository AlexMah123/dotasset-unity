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
    // The same cases again: what a run leaves behind when it writes nothing, and what UndoRun brings back.
    public sealed partial class TargetGuardTests
    {
        // Fails every save Unity makes, as it does itself after some seconds when another program holds the file.
        sealed class HeldSave : AssetModificationProcessor
        {
            public static bool On;

            static string[] OnWillSaveAssets(string[] paths)
            {
                if (!On || paths.Length == 0)
                {
                    return paths;
                }
                Debug.LogError("held for the test: " + paths[0]);
                return new string[0];
            }
        }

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
            HeldSave.On = false;
        }

        // A second good target would be lost with a run that ends on the first, so no run may end on a locked file.
        [Test]
        public void AFullyLockedFileFailsAlone([ValueSource("DiskCases")] string name, [Values("", " -apply")] string apply)
        {
#if !UNITY_6000_0_OR_NEWER
            Assert.Ignore("Unity 2022.3 can crash when it loads a prefab it cannot read");
#endif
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
            // Unity 2022.3 loads the clips of a locked controller twice, after an error that names the file.
            Assert.IsTrue(r.Lines.Any(l => l.StartsWith("E ") && l.Contains(Door) && (l.Contains("cannot read the file") || l.Contains("2 clips are named"))), "no reason, " + Lines(r));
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

        static List<string> Files()
        {
            return new[] { Absolute(Folder), Absolute("ProjectSettings") }.SelectMany(d => Directory.GetFiles(d, "*", SearchOption.AllDirectories))
                .Select(f => f.Replace('\\', '/')).OrderBy(f => f, StringComparer.Ordinal)
                .Select(f => f + " " + BitConverter.ToString(File.ReadAllBytes(f))).ToList();
        }

        // Any change to a clip empties m_ClipBindingConstant in memory, Unity's own SerializedObject and undo do the same.
        // It works the value out again from the curves when it loads the file, so it is left out here.
        static readonly Regex Bindings = new Regex(@"""m_ClipBindingConstant"":\{""genericBindings"":\[.*?\],""pptrCurveMapping"":\[.*?\]\}");
        static readonly Regex BindingLines = new Regex(@"(?ms)^  m_ClipBindingConstant:.*?(?=^  \w)");

        static IEnumerable<string> AssetPaths()
        {
            return AssetDatabase.FindAssets(string.Empty, new[] { Folder }).Select(AssetDatabase.GUIDToAssetPath).Distinct()
                .Where(p => !AssetDatabase.IsValidFolder(p)).OrderBy(p => p, StringComparer.Ordinal);
        }

        // Unity 2022.3 notes the controller itself in each of its parameters once they are read, and saves that.
        static readonly Regex ParameterOwner = new Regex(@"""m_Controller"":\{[^}]*\}");
        static readonly Regex ParameterOwnerLine = new Regex(@"(?m)^    m_Controller: \{fileID: (0|9100000)\}");

        // Every object of the test folder with its values, name, flags and dirty flag, and the settings Unity has loaded.
        static List<string> Memory()
        {
            var lines = new List<string>();
            foreach (string path in AssetPaths().Concat(new[] { Physics3D }))
            {
                IEnumerable<Object> objects = AssetScan.HasExtension(path, ".unity") ? new Object[0] : AssetDatabase.LoadAllAssetsAtPath(path);
                foreach (Object o in objects.Concat(new Object[] { AssetImporter.GetAtPath(path) }).Where(o => o != null))
                {
                    lines.Add(path + " " + o.GetType().Name + " '" + o.name + "' " + o.hideFlags + " dirty " + EditorUtility.IsDirty(o) + " "
                        + ParameterOwner.Replace(Bindings.Replace(EditorJsonUtility.ToJson(o), string.Empty), string.Empty));
                }
            }
            return lines;
        }

        // What Save Project would write if everything in the folder was dirty.
        static List<string> NextSave()
        {
            foreach (string path in AssetPaths().Where(p => !AssetScan.HasExtension(p, ".unity")))
            {
                Object main = AssetDatabase.LoadMainAssetAtPath(path);
                if (main != null && !AssetDatabase.IsForeignAsset(main) && !(main is GameObject))
                {
                    foreach (Object o in AssetDatabase.LoadAllAssetsAtPath(path).Where(o => o != null))
                    {
                        EditorUtility.SetDirty(o);
                    }
                    AssetDatabase.SaveAssetIfDirty(main);
                }
                EditorUtility.SetDirty(AssetImporter.GetAtPath(path));
                AssetDatabase.WriteImportSettingsIfDirty(path);
            }
            return Directory.GetFiles(Absolute(Folder), "*", SearchOption.AllDirectories).Select(f => f.Replace('\\', '/'))
                .Where(f => !AssetScan.HasExtension(f, ".png")).OrderBy(f => f, StringComparer.Ordinal)
                .Select(f => f + "\n" + ParameterOwnerLine.Replace(BindingLines.Replace(File.ReadAllText(f), string.Empty), string.Empty)).ToList();
        }

        static void Same(List<string> before, List<string> now, string what)
        {
            List<string> gone = before.Except(now).ToList();
            List<string> added = now.Except(before).ToList();
            if (gone.Count + added.Count == 0)
            {
                return;
            }
            string a = gone.FirstOrDefault() ?? string.Empty;
            string b = added.FirstOrDefault() ?? string.Empty;
            int at = 0;
            while (at < a.Length && at < b.Length && a[at] == b[at])
            {
                at++;
            }
            int from = Math.Max(0, at - 60);
            Assert.Fail(what + ", " + a.Split('\n')[0].Substring(0, Math.Min(120, a.Split('\n')[0].Length)) + "\n- " + a.Substring(Math.Min(from, a.Length), Math.Min(300, a.Length - Math.Min(from, a.Length)))
                + "\n+ " + b.Substring(Math.Min(from, b.Length), Math.Min(300, b.Length - Math.Min(from, b.Length))));
        }

        // The runs on assets. A scene is another matter, an open one is put back through Unity's undo.
        static IEnumerable<string> AssetCases()
        {
            return OnDisk.Keys.Where(k => k != "EditScene" && k != "ResaveAsset: scene");
        }

        // DuplicateAsset writes a file that is not there yet, UndoRun leaves a file it did not write, and a resave of
        // import settings that would not change them has nothing to write.
        static IEnumerable<string> FailingCases()
        {
            return AssetCases().Where(k => k != "DuplicateAsset" && k != "UndoRun" && k != "ResaveAsset: import settings");
        }

        void LeavesNothing(string name, string apply)
        {
            Guarded g = OnDisk[name](this);
            string[] assets = g.Asset == null ? new string[0] : new[] { g.Asset };
            List<string> saved = NextSave();
            List<string> files = Files();
            List<string> memory = Memory();
            RunResult r;
            using (apply.Length == 0 ? null : Hold(g.Path + (g.Meta ? ".meta" : string.Empty), FileShare.ReadWrite))
            {
                // A resave the hook stops leaves the object dirty, one the locked file stops does not.
                HeldSave.On = apply.Length > 0 && RunOf(name) != "ResaveAsset";
                r = Run(RunOf(name), g.Args + apply, assets);
                HeldSave.On = false;
            }
            // Unity 6000.7 does not write a file a resave would leave as it is, so nothing fails there.
            bool nothingToSave = RunOf(name) == "ResaveAsset" && r.ExitCode == 0 && Lines(r).Contains("resaved 0 asset(s), 1 unchanged");
            Assert.AreEqual(apply.Length == 0 || nothingToSave ? 0 : 1, r.ExitCode, Lines(r));
            Same(files, Files(), "a file changed");
            Same(memory, Memory(), "an object changed");
            Same(saved, NextSave(), "the next save changes");
        }

        [Test]
        public void ADryRunLeavesNothing([ValueSource("AssetCases")] string name)
        {
            LeavesNothing(name, string.Empty);
        }

        // Another program holds the file, so the run fails at the save, after it changed the objects.
        [Test]
        public void AFailedRunLeavesNothing([ValueSource("FailingCases")] string name)
        {
            LeavesNothing(name, " -apply");
        }

        [Test]
        public void UndoRunBringsBackTheBytes([ValueSource("AssetCases")] string name)
        {
            if (name == "UndoRun")
            {
                Assert.Ignore("the run under test");
            }
            Guarded g = OnDisk[name](this);
            NextSave();
            List<string> files = Files();
            Ok(RunOf(name), g.Args + " -apply", g.Asset == null ? new string[0] : new[] { g.Asset });
            if (RunOf(name) != "ResaveAsset")
            {
                CollectionAssert.AreNotEqual(files, Files(), "the run wrote nothing");
                Ok("UndoRun", "-run=last -apply");
            }
            Same(files, Files(), "not as before");
        }
    }
}
