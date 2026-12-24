using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace DotAsset.Tests
{
    // What a run leaves in a scene that is open: a dry run and a failed run nothing at all, for every op, and no run
    // loses the saved values of a missing script or of [SerializeReference] data of a missing type. Unity's undo does.
    // Every op runs in one test, on a scene that is opened once.
    public sealed class OpenSceneSafetyTests : RunFixture
    {
        const string DeadScript = "d07a55e7d07a55e7d07a55e7d07a55e7";
        const string Other = Folder + "/Other.unity";

        // Undo is left out of the comparison: any recorded undo step drops the user's redo step in Unity, and so does a run.
        static readonly Dictionary<string, string> Ops = new Dictionary<string, string>
        {
            { "AddGameObject", "{'Op': 'AddGameObject', 'Name': 'New', 'Components': ['BoxCollider', 'Light'], 'Position': [1, 2, 3], 'Tag': 'Player', 'Static': true}" },
            { "AddGameObject child first", "{'Op': 'AddGameObject', 'Parent': 'A', 'Name': 'New', 'SiblingIndex': 0}" },
            { "AddGameObject beside a ghost", "{'Op': 'AddGameObject', 'Parent': 'Ghosts', 'Name': 'New', 'SiblingIndex': 0}" },
            { "AddPrefabInstance", "{'Op': 'AddPrefabInstance', 'Prefab': '" + Heavy + "', 'Name': 'H', 'Position': [1, 2, 3]}" },
            { "AddPrefabInstance child first", "{'Op': 'AddPrefabInstance', 'Prefab': '" + Heavy + "', 'Parent': 'A', 'SiblingIndex': 0}" },
            { "Duplicate root", "{'Op': 'Duplicate', 'Path': 'A', 'Name': 'A2'}" },
            { "Duplicate root, Unity's name", "{'Op': 'Duplicate', 'Path': 'A'}" },
            { "Duplicate child", "{'Op': 'Duplicate', 'Path': 'A/One', 'Name': 'OneB'}" },
            { "Duplicate instance", "{'Op': 'Duplicate', 'Path': 'Crate'}" },
            { "Duplicate ghost", "{'Op': 'Duplicate', 'Path': 'Ghosts/Ghost', 'Name': 'Z'}" },
            { "Delete first root", "{'Op': 'Delete', 'Path': 'Crate'}" },
            { "Delete middle root", "{'Op': 'Delete', 'Path': 'A'}" },
            { "Delete child", "{'Op': 'Delete', 'Path': 'A/One'}" },
            { "Rename", "{'Op': 'Rename', 'Path': 'A', 'NewName': 'Z'}" },
            { "Rename instance", "{'Op': 'Rename', 'Path': 'Crate', 'NewName': 'Z'}" },
            { "Rename ghost", "{'Op': 'Rename', 'Path': 'Ghosts/Ghost', 'NewName': 'Z'}" },
            { "Reparent root under root", "{'Op': 'Reparent', 'Path': 'A', 'Parent': 'B'}" },
            { "Reparent child to root", "{'Op': 'Reparent', 'Path': 'A/One'}" },
            { "Reparent child order", "{'Op': 'Reparent', 'Path': 'A/Three', 'Parent': 'A', 'SiblingIndex': 0}" },
            { "Reparent child elsewhere first", "{'Op': 'Reparent', 'Path': 'A/Two', 'Parent': 'B', 'SiblingIndex': 0, 'WorldPositionStays': true}" },
            { "Reparent beside a ghost", "{'Op': 'Reparent', 'Path': 'Ghosts/Plain', 'Parent': 'Ghosts', 'SiblingIndex': 0}" },
            { "SetGameObject", "{'Op': 'SetGameObject', 'Path': 'A', 'Active': false, 'Tag': 'Player', 'Layer': 'UI', 'Static': ['BatchingStatic']}" },
            { "SetGameObject instance", "{'Op': 'SetGameObject', 'Path': 'Crate', 'Active': false, 'Tag': 'Player', 'Layer': 'UI', 'Static': ['BatchingStatic']}" },
            { "AddComponent", "{'Op': 'AddComponent', 'Path': 'A', 'Type': 'Rigidbody', 'Properties': {'m_Mass': 2}}" },
            { "AddComponent instance", "{'Op': 'AddComponent', 'Path': 'Crate', 'Type': 'AudioSource'}" },
            { "AddComponent ghost", "{'Op': 'AddComponent', 'Path': 'Ghosts/Ghost', 'Type': 'Light'}" },
            { "RemoveComponent", "{'Op': 'RemoveComponent', 'Path': 'B', 'Type': 'BoxCollider'}" },
            { "RemoveComponent instance", "{'Op': 'RemoveComponent', 'Path': 'Crate', 'Type': 'BoxCollider'}" },
            { "RemoveComponent ghost", "{'Op': 'RemoveComponent', 'Path': 'Ghosts/Ghost', 'Type': 'BoxCollider'}" },
            { "Set", "{'Op': 'Set', 'Path': 'B', 'Component': 'BoxCollider', 'Properties': {'m_IsTrigger': true}}" },
            { "Set the same", "{'Op': 'Set', 'Path': 'B', 'Component': 'BoxCollider', 'Properties': {'m_IsTrigger': false}}" },
            { "Set instance", "{'Op': 'Set', 'Path': 'Crate', 'Component': 'Rigidbody', 'Properties': {'m_Mass': 77}}" },
            { "Set reference type", "{'Op': 'Set', 'Path': 'B', 'Component': 'RunTestRefs', 'Properties': {'item': {'$type': 'RunTestFreeze', 'x': 7}, 'items': [{'$type': 'RunTestBurn', 'x': 1}]}}" },
            { "Set scene reference", "{'Op': 'Set', 'Path': 'B', 'Component': 'FixedJoint', 'Properties': {'m_ConnectedBody': {'Object': 'Crate'}}}" },
            { "Set ghost", "{'Op': 'Set', 'Path': 'Ghosts/Ghost', 'Component': 'BoxCollider', 'Properties': {'m_IsTrigger': true}}" },
            { "RevertOverrides", "{'Op': 'RevertOverrides', 'Path': 'Crate'}" },
            { "RevertOverrides component", "{'Op': 'RevertOverrides', 'Path': 'Crate', 'Component': 'Rigidbody'}" },
            { "UnpackPrefab", "{'Op': 'UnpackPrefab', 'Path': 'Crate'}" },
            { "UnpackPrefab completely", "{'Op': 'UnpackPrefab', 'Path': 'Crate', 'Completely': true}" },
            { "Several", "{'Op': 'AddGameObject', 'Name': 'New'}, {'Op': 'Reparent', 'Path': 'A', 'Parent': 'New'}, {'Op': 'Duplicate', 'Path': 'New', 'Name': 'New2'}, {'Op': 'Delete', 'Path': 'New2/A/One'}" },
        };

        // Ops that take values of the ghosts away on purpose.
        static readonly Dictionary<string, string> Taking = new Dictionary<string, string>
        {
            { "Delete ghosts", "{'Op': 'Delete', 'Path': 'Ghosts'}" },
            { "RemoveMissingScripts", "{'Op': 'RemoveMissingScripts', 'Path': 'Ghosts'}" },
            { "RemoveMissingScripts everywhere", "{'Op': 'RemoveMissingScripts'}" },
        };

        static readonly Dictionary<string, string> Failing = new Dictionary<string, string>
        {
            { "root index, add", "{'Op': 'AddGameObject', 'Name': 'First', 'SiblingIndex': 0}" },
            { "root index, instance", "{'Op': 'AddPrefabInstance', 'Prefab': '" + Heavy + "', 'SiblingIndex': 0}" },
            { "root index, duplicate", "{'Op': 'Duplicate', 'Path': 'A', 'SiblingIndex': 0}" },
            { "root index, reparent", "{'Op': 'Reparent', 'Path': 'A/One', 'SiblingIndex': 0}" },
            { "no such object", "{'Op': 'Rename', 'Path': 'A', 'NewName': 'Z'}, {'Op': 'Delete', 'Path': 'NoSuchObject'}" },
            { "part of an instance", "{'Op': 'Delete', 'Path': 'Crate/Mesh'}" },
            { "no such tag", "{'Op': 'SetGameObject', 'Path': 'A', 'Tag': 'NoSuchTag'}" },
            { "no such field", "{'Op': 'Set', 'Path': 'B', 'Component': 'BoxCollider', 'Properties': {'m_NoSuch': 1}}" },
            { "Unity's own refusal", "{'Op': 'AddComponent', 'Path': 'B', 'Type': 'BoxCollider'}, {'Op': 'AddComponent', 'Path': 'Crate', 'Type': 'Rigidbody'}" },
        };

        Scene open;
        Scene other;

        [TearDown]
        public void Close()
        {
            StageUtility.GoToMainStage();
            SceneSession.SavedOpenScenes.Clear();
            Selection.objects = new Object[0];
            CloseBoth();
        }

        void CloseBoth()
        {
            foreach (Scene s in new[] { open, other })
            {
                if (s.IsValid())
                {
                    EditorSceneManager.CloseScene(s, true);
                }
            }
            open = default(Scene);
            other = default(Scene);
        }

        string Edit(string ops)
        {
            return Spec("{'Targets': [{'AssetPath': '" + Scene + "', 'Ops': [" + ops + "]}]}");
        }

        static string Lines(RunResult r)
        {
            return "exit " + r.ExitCode + "\n" + string.Join("\n", r.Lines.ToArray());
        }

        // Ghosts/Ghost has a script and Ghosts/Lost a [SerializeReference] type, both gone when ghosts is true.
        void Build(bool ghosts)
        {
            Ok("EditScene", Edit(@"{'Op': 'Set', 'Path': 'Crate', 'Component': 'Rigidbody', 'Properties': {'m_Mass': 9}},
                {'Op': 'AddGameObject', 'Parent': 'Crate/Mesh', 'Name': 'Extra'},
                {'Op': 'AddGameObject', 'Name': 'A'}, {'Op': 'AddGameObject', 'Parent': 'A', 'Name': 'One', 'Position': [1, 0, 0]},
                {'Op': 'AddGameObject', 'Parent': 'A', 'Name': 'Two'}, {'Op': 'AddGameObject', 'Parent': 'A', 'Name': 'Three'},
                {'Op': 'AddGameObject', 'Name': 'B', 'Components': ['BoxCollider', 'FixedJoint', {'Type': 'RunTestRefs', 'Properties': {'item': {'$type': 'RunTestBurn', 'x': 3}}}]},
                {'Op': 'AddGameObject', 'Parent': 'B', 'Name': 'BChild'},
                {'Op': 'AddGameObject', 'Name': 'Ghosts'}, {'Op': 'AddGameObject', 'Parent': 'Ghosts', 'Name': 'Plain'},
                {'Op': 'AddGameObject', 'Parent': 'Ghosts', 'Name': 'Ghost', 'Components': [{'Type': 'RunTestOld', 'Properties': {'hp': 41}}, 'BoxCollider']},
                {'Op': 'AddGameObject', 'Parent': 'Ghosts', 'Name': 'Lost', 'Components': [{'Type': 'RunTestRefs', 'Properties': {'item': {'$type': 'RunTestFreezeLong', 'x': 4242}}}]},
                {'Op': 'AddGameObject', 'Name': 'Hidden'}, {'Op': 'AddGameObject', 'Name': 'Last'}") + " -apply");
            Open();
            open.GetRootGameObjects().First(g => g.name == "Hidden").hideFlags = HideFlags.HideInHierarchy | HideFlags.NotEditable;
            Save();
            CloseBoth();
            if (ghosts)
            {
                Rewrite(Scene, AssetDatabase.AssetPathToGUID(ScriptPath<RunTestOld>()), DeadScript);
                Rewrite(Scene, "class: RunTestFreezeLong", "class: RunTestGone");
            }
            Open();
            Save();
        }

        void Open()
        {
            open = EditorSceneManager.OpenScene(Scene, OpenSceneMode.Additive);
        }

        string Save()
        {
            EditorSceneManager.MarkSceneDirty(open);
            EditorSceneManager.SaveScene(open);
            return Text(Scene);
        }

        static bool KeepsTheValues(string text)
        {
            return text.Contains("hp: 41") && text.Contains("x: 4242");
        }

        // Everything a user or the next run could notice, in the loaded scenes and outside them.
        static List<string> World()
        {
            var lines = new List<string>();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene s = SceneManager.GetSceneAt(i);
                lines.Add(i + " " + s.path + " dirty " + s.isDirty + " active " + (s == SceneManager.GetActiveScene()));
                foreach (Transform t in s.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<Transform>(true)))
                {
                    string where = i + " " + HierarchyPath.Of(t.gameObject) + "#" + t.GetSiblingIndex() + " ";
                    lines.Add(where + t.gameObject.hideFlags + " " + EditorJsonUtility.ToJson(t.gameObject) + PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(t.gameObject));
                    lines.AddRange(t.GetComponents<Component>().Select(c => where + (c == null ? "missing" : c.GetType().Name + EditorJsonUtility.ToJson(c))));
                }
            }
            lines.Add("selected " + string.Join(",", Selection.objects.Select(o => o == null ? "null" : o.name).ToArray()));
            lines.Add("light " + RenderSettings.fog + RenderSettings.ambientMode + RenderSettings.ambientLight + RenderSettings.skybox + RenderSettings.sun
                + LightmapSettings.lightmaps.Length + LightmapSettings.lightmapsMode + (Lightmapping.lightingDataAsset == null) + LightmapSettings.lightProbes);
            return lines;
        }

        static RunResult Held(Func<RunResult> run)
        {
            using (new FileStream(Absolute(Scene), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                return run();
            }
        }

        // Runs it and compares the world, then the file the next save writes.
        void LeavesNothing(string what, int code, Func<RunResult> run, List<string> problems)
        {
            List<string> before = World();
            string file = Text(Scene);
            RunResult r = run();
            if (r.ExitCode != code)
            {
                problems.Add(what + ": expected exit " + code + ", " + Lines(r));
            }
            List<string> after = World();
            problems.AddRange(before.Except(after).Select(l => what + ": - " + l));
            problems.AddRange(after.Except(before).Select(l => what + ": + " + l));
            // Unity's own undo gives the stripped objects of an unpacked instance new ids, the scene is the same otherwise.
            bool same = what.StartsWith("UnpackPrefab") ? KeepsTheValues(Save()) : Save() == file;
            if (!same)
            {
                problems.Add(what + ": the next save writes another file");
                string text = Text(Scene);
                problems.AddRange(file.Split('\n').Except(text.Split('\n')).Take(5).Select(l => "  - " + l));
            }
            if (Text(Scene) != file)
            {
                // The next op starts from the same scene again.
                EditorSceneManager.CloseScene(open, true);
                File.WriteAllText(Absolute(Scene), file);
                AssetDatabase.ImportAsset(Scene, ImportAssetOptions.ForceUpdate);
                Open();
                Select();
            }
        }

        void Select()
        {
            Selection.objects = open.GetRootGameObjects().Cast<Object>().ToArray();
        }

        static void Report(List<string> problems)
        {
            Assert.IsEmpty(problems, problems.Count + " problem(s)\n" + string.Join("\n", problems.Take(60).Select(p => p.Length > 400 ? p.Substring(0, 400) : p).ToArray()));
        }

        [Test]
        public void ADryOrFailedRunLeavesNothing([Values(false, true)] bool ghosts)
        {
            Build(ghosts);
            Select();
            var problems = new List<string>();
            foreach (KeyValuePair<string, string> op in Ops.Concat(Taking))
            {
                string good = Edit(op.Value);
                string late = Edit(op.Value + ", {'Op': 'Rename', 'Path': 'NoSuchObject', 'NewName': 'x'}");
                LeavesNothing(op.Key + ", dry", 0, () => Run("EditScene", good), problems);
                LeavesNothing(op.Key + ", late failure", 1, () => Run("EditScene", late + " -apply"), problems);
                // A save that fails reverts as a late failure does, and takes seconds: Unity waits for the file.
                if (op.Key == (ghosts ? "Delete ghosts" : "Several"))
                {
                    LeavesNothing(op.Key + ", held file", 1, () => Held(() => Run("EditScene", good + " -apply")), problems);
                }
            }
            foreach (KeyValuePair<string, string> op in Failing)
            {
                LeavesNothing(op.Key + ", dry", 1, () => Run("EditScene", Edit(op.Value)), problems);
                LeavesNothing(op.Key + ", apply", 1, () => Run("EditScene", Edit(op.Value) + " -apply"), problems);
            }
            Report(problems);
        }

        static string Told(RunResult r)
        {
            // Without the summary, which has the time in it, and the journal's id.
            return "exit " + r.ExitCode + " warnings " + r.Warnings + " errors " + r.Errors + "\n"
                + string.Join("\n", r.Lines.Where(l => !l.Contains("journal") && !l.Contains("UndoRun") && !System.Text.RegularExpressions.Regex.IsMatch(l, @", \d+[.,]\ds$")).ToArray())
                + "\n" + string.Join("\n", r.Plan.Select(p => p.ToString(Newtonsoft.Json.Formatting.None)).ToArray());
        }

        // The same scene with and without ghosts, so the ops run on a copy and in the open scene: a caller sees no
        // difference, and the values are in the file after the dry run and the -apply.
        [Test]
        public void ACallerSeesNoDifferenceAndTheApplyKeepsTheValues()
        {
            var told = new Dictionary<string, string>();
            var problems = new List<string>();
            foreach (bool ghosts in new[] { false, true })
            {
                CloseBoth();
                DeleteAssets();
                CreateAssets();
                Build(ghosts);
                string file = Text(Scene);
                foreach (KeyValuePair<string, string> op in Ops.Concat(Failing))
                {
                    RunResult dry = Run("EditScene", Edit(op.Value));
                    RunResult apply = Run("EditScene", Edit(op.Value) + " -apply");
                    string now = "DRY " + Told(dry) + "\nAPPLY " + Told(apply);
                    if (!ghosts)
                    {
                        told[op.Key] = now;
                    }
                    else
                    {
                        if (told[op.Key] != now)
                        {
                            problems.Add(op.Key + ": without ghosts " + told[op.Key] + "\nwith ghosts " + now);
                        }
                        if (!KeepsTheValues(Text(Scene)))
                        {
                            problems.Add(op.Key + ": the values are gone from the file");
                        }
                    }
                    if (Text(Scene) != file)
                    {
                        EditorSceneManager.CloseScene(open, true);
                        File.WriteAllText(Absolute(Scene), file);
                        AssetDatabase.ImportAsset(Scene, ImportAssetOptions.ForceUpdate);
                        Open();
                    }
                }
            }
            Assert.IsEmpty(problems, string.Join("\n", problems.ToArray()));
        }

        [Test]
        public void PrefabModeAndOtherScenesStayAsTheyAre()
        {
            // First: headless it closes the open scenes.
            Ok("CreateAsset", Spec("{'Assets': [{'Kind': 'Scene', 'Path': '" + Other + "', 'Ops': [{'Op': 'AddGameObject', 'Name': 'Far', 'Components': ['FixedJoint']}]}]}"));
            Build(true);
            other = EditorSceneManager.OpenScene(Other, OpenSceneMode.Additive);
            var joint = other.GetRootGameObjects()[0].GetComponent<FixedJoint>();
            joint.connectedBody = open.GetRootGameObjects().First(g => g.name == "Crate").GetComponent<Rigidbody>();
            // A tool's own object, which no file has.
            GameObject tool = EditorUtility.CreateGameObjectWithHideFlags("Tool", HideFlags.DontSave);
            SceneManager.MoveGameObjectToScene(tool, open);
            Save();
            PrefabStage stage = PrefabStageUtility.OpenPrefab(Crate);
            var problems = new List<string>();
            LeavesNothing("dry", 0, () => Run("EditScene", Edit(Taking["Delete ghosts"])), problems);
            LeavesNothing("late", 1, () => Run("EditScene", Edit(Taking["Delete ghosts"] + ", " + Failing["no such object"]) + " -apply"), problems);
            Report(problems);
            Ok("EditScene", Edit(Ops["AddComponent ghost"]) + " -apply");
            Assert.IsTrue(KeepsTheValues(Text(Scene)), "the values are gone from the file");
            Assert.IsTrue(joint.connectedBody != null, "the reference from the other scene is gone");
            Assert.IsTrue(tool != null, "the tool's object is gone");
            Assert.AreSame(stage, PrefabStageUtility.GetCurrentPrefabStage(), "Prefab Mode was closed");
        }

        [Test]
        public void RemoveMissingScriptsLeavesAHeldScene()
        {
            Build(true);
            var problems = new List<string>();
            LeavesNothing("dry", 0, () => Run("RemoveMissingScripts", "", Scene), problems);
            RunResult r = null;
            LeavesNothing("held", 1, () => r = Held(() => Run("RemoveMissingScripts", "-apply", Scene)), problems);
            Report(problems);
            StringAssert.Contains("another program holds it", Lines(r));
            Ok("RemoveMissingScripts", "-apply", Scene);
            Assert.IsFalse(Text(Scene).Contains("hp: 41"), "the missing script is still there");
            StringAssert.Contains("x: 4242", Text(Scene));
        }

        // The save fails because the file is held, and it still is when the scene is compared with it: no false alarm.
        [Test]
        public void ARunThatLosesNothingOnAHeldSceneStaysQuiet()
        {
            const string blue = Folder + "/Blue.mat";
            Assert.IsTrue(AssetDatabase.CopyAsset(Red, blue));
            Build(true);
            Ok("EditScene", Edit("{'Op': 'AddGameObject', 'Name': 'Ball', 'Components': [{'Type': 'MeshRenderer', 'Properties': {'m_Materials': ['" + Red + "']}}]}") + " -apply");
            Save();
            var problems = new List<string>();
            RunResult r = null;
            LeavesNothing("held", 1, () => r = Held(() => Run("RemapReference", "-from=" + Red + " -to=" + blue + " -scandir=" + Folder + " -apply")), problems);
            Report(problems);
            Assert.IsFalse(r.Lines.Any(l => l.Contains("lost saved values")), Lines(r));
        }

        // A run of the project itself, which changes the open scene and drops it, dry or failed.
        RunLog Own(Action change)
        {
            var log = new RunLog("Own", true);
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            RunLog.Current = log;
            try
            {
                string error;
                using (SceneSession session = SceneSession.Open(Scene, "Own", out error))
                {
                    Assert.IsNotNull(session, error);
                    change();
                }
            }
            finally
            {
                RunLog.Current = null;
            }
            return log;
        }

        // An id that starts another one must not find the document of the longer one.
        [Test]
        public void AScriptIsFoundByItsWholeId()
        {
            string longer = "--- !u!114 &123\nMonoBehaviour:\n  hp: 1", own = "--- !u!114 &12 stripped\nMonoBehaviour:\n  hp: 2";
            Assert.AreEqual(own, MissingScripts.Body(longer + "\n" + own + "\n", 12));
            Assert.AreEqual(longer, MissingScripts.Body(longer + "\n" + own + "\n", 123));
            Assert.IsNull(MissingScripts.Body(longer + "\n", 12));
            Assert.AreEqual("--- !u!114 &12", MissingScripts.Body(longer + "\n--- !u!114 &12", 12));
        }

        [Test]
        public void AnOwnRunThatLosesValuesSaysSoAndBlocksTheNextSave([Values("script", "type", "remove")] string kind)
        {
            Build(true);
            string file = Text(Scene);
            GameObject ghost = open.GetRootGameObjects().First(g => g.name == "Ghosts").transform.Find(kind == "type" ? "Lost" : "Ghost").gameObject;
            RunLog log = Own(() =>
            {
                if (kind != "remove")
                {
                    Undo.DestroyObjectImmediate(ghost);
                    return;
                }
                Undo.RegisterFullObjectHierarchyUndo(ghost, "remove");
                GameObjectUtility.RemoveMonoBehavioursWithMissingScript(ghost);
            });
            Assert.AreEqual(1, log.Warnings, string.Join("\n", log.Lines.ToArray()));
            StringAssert.Contains("--open-scene " + Scene + " --force", log.Lines[0]);
            Assert.IsTrue(open.isDirty, "the scene is marked clean");
            RunResult next = Run("EditScene", Edit(Ops["AddGameObject"]) + " -apply");
            Assert.AreEqual(1, next.ExitCode, Lines(next));
            StringAssert.Contains("unsaved changes", Lines(next));
            Assert.AreEqual(file, Text(Scene));
        }

        [Test]
        public void AnOwnRunThatLosesNothingLeavesTheSceneClean()
        {
            Build(true);
            GameObject a = open.GetRootGameObjects().First(g => g.name == "A");
            Transform ghost = open.GetRootGameObjects().First(g => g.name == "Ghosts").transform.Find("Ghost");
            var problems = new List<string>();
            RunLog log = null;
            LeavesNothing("own", 0, () =>
            {
                log = Own(() =>
                {
                    Undo.RecordObject(a, "rename");
                    a.name = "Z";
                    Undo.RecordObject(ghost, "move");
                    ghost.localPosition = Vector3.one;
                    var made = new GameObject("Made");
                    Undo.RegisterCreatedObjectUndo(made, "make");
                });
                return new RunResult();
            }, problems);
            Report(problems);
            Assert.AreEqual(0, log.Warnings, string.Join("\n", log.Lines.ToArray()));
            Ok("EditScene", Edit(Ops["AddGameObject"]) + " -apply");
            Assert.IsTrue(KeepsTheValues(Text(Scene)));
        }
    }
}
