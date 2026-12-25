using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace DotAsset
{
    // GameObject operations shared by EditPrefab, EditScene and CreateAsset's prefabs. Ops run in order, later ops
    // see what earlier ones made, and the first failing op stops the list. The caller decides whether to save.
    //
    //   {"Op": "AddGameObject", "Parent": "Root", "Name": "Hand", "Components": ["BoxCollider", {"Type": "Light", "Properties": {...}}]}
    //   {"Op": "AddPrefabInstance", "Parent": "Root", "Prefab": "Assets/Gun.prefab", "Name": "Gun"}
    //   {"Op": "Duplicate", "Path": "Root/Hand", "Name": "Hand2", "Position": [1, 0, 0]}
    //   {"Op": "Delete", "Path": "Root/Old"}
    //   {"Op": "Rename", "Path": "Root/Old", "NewName": "New"}
    //   {"Op": "Reparent", "Path": "Root/Hand", "Parent": "Root/Arm", "SiblingIndex": 0, "WorldPositionStays": false}
    //   {"Op": "SetGameObject", "Path": "Root/Hand", "Active": false, "Tag": "Player", "Layer": "UI", "Static": ["BatchingStatic"]}
    //   {"Op": "AddComponent", "Path": "Root", "Type": "Rigidbody", "Properties": {"m_Mass": 2}}
    //   {"Op": "RemoveComponent", "Path": "Root", "Type": "Rigidbody", "Index": 0}
    //   {"Op": "Set", "Path": "Root", "Component": "Rigidbody", "Index": 0, "Properties": {...}, "ArrayOps": [...]}
    //   {"Op": "RevertOverrides", "Path": "Root/Gun", "Component": "Transform"}
    //   {"Op": "UnpackPrefab", "Path": "Root/Gun", "Completely": false}
    //   {"Op": "RemoveMissingScripts", "Path": "Root", "Recursive": true}
    // AddGameObject, AddPrefabInstance and Duplicate take "Position", "Rotation" (Euler degrees) and "Scale", local.
    public sealed class HierarchyEditor
    {
        readonly RefScope scope;
        readonly Scene scene;
        readonly GameObject prefabRoot;
        readonly string prefabPath;
        readonly bool useUndo;
        // The scene is open in the editor, or this is a copy that stands in for it and has to refuse the same.
        readonly bool rootsKeepOrder;
        readonly RunLog log;

        public readonly List<string> Errors = new List<string>();
        public int Changes { get; private set; }

        // False while every op so far was a Set that found its values already there, the target needs no save.
        public bool Touched { get; private set; }

        // Set on dry runs, in the order the ops run: {Action "op", Detail} for every op but Set, and every property
        // value the ops changed, {Object, Property, Before, After}.
        public List<JObject> PlanChanges;
        internal PlanLength Shown;

        // What the current op did, in the words of its log line.
        string done;

        // A scene: roots may be added. A prefab: everything stays under its one root.
        public HierarchyEditor(Scene scene, bool useUndo, RunLog log, bool copyOfOpen = false)
        {
            this.scene = scene;
            this.useUndo = useUndo;
            rootsKeepOrder = useUndo || copyOfOpen;
            this.log = log;
            scope = new RefScope();
            Refresh();
        }

        public HierarchyEditor(GameObject prefabRoot, string prefabPath, RunLog log)
        {
            this.prefabRoot = prefabRoot;
            this.prefabPath = prefabPath;
            this.log = log;
            useUndo = false;
            scope = RefScope.ForRoot(prefabRoot);
        }

        public RefScope Scope
        {
            get { return scope; }
        }

        void Refresh()
        {
            if (prefabRoot != null)
            {
                return;
            }
            scope.Roots.Clear();
            scope.Roots.AddRange(scene.GetRootGameObjects());
        }

        public static readonly string[] OpNames =
        {
            "AddGameObject", "AddPrefabInstance", "Duplicate", "Delete", "Rename", "Reparent", "SetGameObject",
            "AddComponent", "RemoveComponent", "Set", "RevertOverrides", "UnpackPrefab", "RemoveMissingScripts",
        };

        public bool Apply(JArray ops)
        {
            for (int i = 0; i < ops.Count; i++)
            {
                JToken op = ops[i];
                string name = Json.Str(op, "Op");
                string label = "Ops[" + i + "] " + (name ?? "(no Op)");
                int before = Errors.Count;
                string[] keys;
                if (name != null && OpKeys.TryGetValue(name, out keys) && !CheckKeys(op, keys, label))
                {
                    return false;
                }
                int planned = PlanChanges != null ? PlanChanges.Count : 0;
                try
                {
                    ApplyOne(name, op, label);
                }
                catch (Exception e)
                {
                    Errors.Add(label + ": " + e.Message);
                }
                if (Errors.Count > before)
                {
                    return false;
                }
                Changes++;
                if (name != "Set")
                {
                    Touched = true;
                    if (PlanChanges != null)
                    {
                        // Before the values the op wrote, an added component's Properties.
                        PlanChanges.Insert(planned, new JObject { ["Action"] = "op", ["Detail"] = done });
                    }
                }
                Refresh();
            }
            return true;
        }

        void Done(string text)
        {
            done = text;
            log.Info(text);
        }

        void Fail(string label, string message)
        {
            Errors.Add(label + ": " + message);
        }

        static readonly string[] Placement = { "Op", "Parent", "Name", "SiblingIndex", "Position", "Rotation", "Scale", "Active", "Tag", "Layer", "Static" };

        static readonly string[] TransformKeys = { "Position", "Rotation", "Scale" };

        // Keys each op reads. A misspelt key fails the op instead of being dropped.
        static readonly Dictionary<string, string[]> OpKeys = new Dictionary<string, string[]>
        {
            { "AddGameObject", Placement.Concat(new[] { "Components", "RectTransform" }).ToArray() },
            { "AddPrefabInstance", Placement.Concat(new[] { "Prefab" }).ToArray() },
            { "Duplicate", new[] { "Op", "Path", "Parent", "Name", "SiblingIndex", "Position", "Rotation", "Scale", "Active" } },
            { "Delete", new[] { "Op", "Path" } },
            { "Rename", new[] { "Op", "Path", "NewName" } },
            { "Reparent", new[] { "Op", "Path", "Parent", "SiblingIndex", "WorldPositionStays" } },
            { "SetGameObject", new[] { "Op", "Path", "Active", "Tag", "Layer", "Static" } },
            { "AddComponent", new[] { "Op", "Path", "Type", "Properties" } },
            { "RemoveComponent", new[] { "Op", "Path", "Type", "Index" } },
            { "Set", new[] { "Op", "Path", "Component", "Index", "Properties", "ArrayOps" } },
            { "RevertOverrides", new[] { "Op", "Path", "Component", "Index" } },
            { "UnpackPrefab", new[] { "Op", "Path", "Completely" } },
            { "RemoveMissingScripts", new[] { "Op", "Path", "Recursive" } },
        };

        // Checks every op's name and keys up front, so a spec with a typo is refused before anything is touched.
        public static string ValidateOps(JArray ops, string where)
        {
            if (ops == null)
            {
                return null;
            }
            for (int i = 0; i < ops.Count; i++)
            {
                string name = Json.Str(ops[i], "Op");
                string label = where + " Ops[" + i + "]";
                string[] keys;
                if (name == null || !OpKeys.TryGetValue(name, out keys))
                {
                    return label + ": unknown op '" + (name ?? "(none)") + "'. Ops: " + string.Join(", ", OpNames);
                }
                string strays = Json.UnknownKeys(ops[i], keys);
                if (strays != null)
                {
                    return label + " " + name + ": " + strays;
                }
                string shape = Json.ShapeError(ops[i], "Components", JTokenType.Array);
                if (shape != null)
                {
                    return label + " " + name + ": " + shape;
                }
                var components = Json.Arr(ops[i], "Components");
                if (components != null)
                {
                    foreach (JToken c in components)
                    {
                        string bad = c.Type == JTokenType.Object
                            ? Json.UnknownKeys(c, "Type", "Properties") ?? Json.ShapeError(c, "Properties", JTokenType.Object)
                            : null;
                        if (bad != null)
                        {
                            return label + " Components entry: " + bad;
                        }
                    }
                }
            }
            return null;
        }

        public delegate T SessionOpener<T>(string path, out string error);

        public delegate bool TrySave<T>(T session, out string error);

        // An editor on a copy of the session's target, logging to log, or null when the target itself takes the ops. Null
        // with an error when it needs a copy and there is none.
        public delegate HierarchyEditor CopyEditor<T>(T session, RunLog log, out string error);

        // The EditPrefab and EditScene run. Every target's ops are checked before the first target is opened,
        // then each target is opened, edited and saved, all or nothing per target.
        // onCopy: for a target that cannot be put back whole. A dry run then runs on the copy alone, and -apply runs there
        // first, so ops that fail never reach the target.
        public static ExitCode RunSpec<T>(RunContext ctx, string noun, SessionOpener<T> open, Func<T, HierarchyEditor> editorFor,
            CopyEditor<T> onCopy = null, TrySave<T> canSave = null)
            where T : class, IEditSession
        {
            JArray targets = Spec.LoadTargets(ctx);
            if (targets == null)
            {
                return ExitCode.Refused;
            }
            for (int i = 0; i < targets.Count; i++)
            {
                if (!Spec.CheckKeys(ctx, targets[i], "Targets[" + i + "]", "AssetPath", "Ops"))
                {
                    return ExitCode.Refused;
                }
                string opError = ValidateOps(Json.Get(targets[i], "Ops") as JArray, "Targets[" + i + "]");
                if (opError != null)
                {
                    ctx.Log.Error(opError);
                    return ExitCode.Refused;
                }
            }

            int written = 0;
            for (int i = 0; i < targets.Count; i++)
            {
                JToken target = targets[i];
                string path = Json.Str(target, "AssetPath") ?? "(no AssetPath)";
                var ops = Json.Get(target, "Ops") as JArray;
                ctx.Progress(i, targets.Count, path);
                if (ops == null)
                {
                    ctx.FailTarget(path, "needs an \"Ops\" array");
                    continue;
                }
                string error;
                ctx.BeginTarget();
                using (T session = open(path, out error))
                {
                    if (session == null)
                    {
                        ctx.FailTarget(path, error);
                        continue;
                    }
                    RunLog aside = ctx.DryRun ? ctx.Log : RunLog.Aside();
                    HierarchyEditor trial = onCopy != null ? onCopy(session, aside, out error) : null;
                    if (error != null)
                    {
                        ctx.FailTarget(path, error);
                        continue;
                    }
                    if (trial != null && !ctx.DryRun && (!Try(ctx, trial, ops, aside) || (trial.Touched && !canSave(session, out error))))
                    {
                        ctx.FailTarget(path, UnusableScripts.Explain(error ?? (trial.Errors.Count > 0 ? trial.Errors[0] : ctx.TargetError), path));
                        continue;
                    }
                    HierarchyEditor editor = ctx.DryRun && trial != null ? trial : editorFor(session);
                    if (ctx.DryRun)
                    {
                        editor.PlanChanges = new List<JObject>();
                        editor.Shown = ctx.Shown;
                    }
                    if (!editor.Apply(ops) || ctx.TargetFailed())
                    {
                        ctx.FailTarget(path, UnusableScripts.Explain(editor.Errors.Count > 0 ? editor.Errors[0] : ctx.TargetError, path));
                        continue;
                    }
                    if (ctx.DryRun)
                    {
                        foreach (JObject entry in editor.PlanChanges)
                        {
                            if (entry["Action"] != null)
                            {
                                ctx.PlanFile("op", path, (string)entry["Detail"]);
                            }
                            else
                            {
                                ctx.PlanChanges(path, new List<JObject> { entry });
                            }
                        }
                        ctx.Log.Info(path + ": " + editor.Changes + " op(s) would apply");
                        continue;
                    }
                    if (!editor.Touched)
                    {
                        ctx.Log.Info(path + ": the values are already there, not saved");
                        continue;
                    }
                    if (!session.Save(out error))
                    {
                        ctx.FailTarget(path, UnusableScripts.Explain(error ?? ctx.TargetError, path));
                        continue;
                    }
                    ctx.WarnIfSavedWithErrors(path);
                    written++;
                    ctx.Log.Info("saved " + path + " (" + editor.Changes + " op(s))");
                }
            }
            if (!ctx.DryRun)
            {
                ctx.Log.Info("saved " + written + " " + noun + "(s)");
            }
            return ctx.FailedTargets.Count > 0 ? ExitCode.Failed : ExitCode.Success;
        }

        // Runs the ops on a copy before the target gets them. What that logs counts only when it fails: the target's own
        // pass logs the same again.
        static bool Try(RunContext ctx, HierarchyEditor trial, JArray ops, RunLog aside)
        {
            RunLog log = ctx.Log;
            ctx.Log = aside;
            RunLog.Current = aside;
            bool worked;
            try
            {
                worked = trial.Apply(ops) && aside.Errors == 0;
            }
            finally
            {
                ctx.Log = log;
                RunLog.Current = log;
            }
            if (!worked)
            {
                log.Append(aside);
            }
            return worked;
        }

        bool CheckKeys(JToken token, string[] allowed, string label)
        {
            var obj = token as JObject;
            if (obj == null)
            {
                Fail(label, "is not an object");
                return false;
            }
            string strays = Json.UnknownKeys(obj, allowed);
            if (strays != null)
            {
                Fail(label, strays);
                return false;
            }
            return true;
        }

        GameObject Find(JToken op, string key, string label)
        {
            string path = Json.Str(op, key);
            if (path == null)
            {
                Fail(label, "needs \"" + key + "\"");
                return null;
            }
            string error;
            GameObject go = HierarchyPath.Resolve(scope.Roots, path, out error);
            if (go == null)
            {
                Fail(label, error);
            }
            return go;
        }

        // A missing or empty "Parent" means a new scene root. Prefabs have one root, so they require a parent.
        bool FindParent(JToken op, string label, out Transform parent)
        {
            parent = null;
            string path = Json.Str(op, "Parent");
            if (string.IsNullOrEmpty(path))
            {
                if (prefabRoot != null)
                {
                    Fail(label, "a prefab has a single root, give \"Parent\" (\"" + HierarchyPath.Of(prefabRoot) + "\" for the root)");
                    return false;
                }
                return true;
            }
            string error;
            GameObject go = HierarchyPath.Resolve(scope.Roots, path, out error);
            if (go == null)
            {
                Fail(label, error);
                return false;
            }
            parent = go.transform;
            return true;
        }

        void ApplyOne(string name, JToken op, string label)
        {
            switch (name)
            {
                case "AddGameObject":
                    AddGameObject(op, label);
                    return;
                case "AddPrefabInstance":
                    AddPrefabInstance(op, label);
                    return;
                case "Duplicate":
                    Duplicate(op, label);
                    return;
                case "Delete":
                    Delete(op, label);
                    return;
                case "Rename":
                    Rename(op, label);
                    return;
                case "Reparent":
                    Reparent(op, label);
                    return;
                case "SetGameObject":
                {
                    GameObject go = Find(op, "Path", label);
                    if (go != null)
                    {
                        if (SetGameObjectFields(go, op, label))
                        {
                            string fields = string.Join(", ", OpKeys[name].Skip(2).Where(key => Json.Has(op, key)).ToArray());
                            Done("set " + (fields.Length > 0 ? fields : "nothing") + " on " + HierarchyPath.Of(go));
                        }
                    }
                    return;
                }
                case "AddComponent":
                    AddComponent(op, label);
                    return;
                case "RemoveComponent":
                    RemoveComponent(op, label);
                    return;
                case "Set":
                    Set(op, label);
                    return;
                case "RevertOverrides":
                    RevertOverrides(op, label);
                    return;
                case "UnpackPrefab":
                    UnpackPrefab(op, label);
                    return;
                case "RemoveMissingScripts":
                    RemoveMissingScripts(op, label);
                    return;
                default:
                    Fail(label, "unknown op. Ops: " + string.Join(", ", OpNames));
                    return;
            }
        }

        void Place(GameObject go, Transform parent, JToken op)
        {
            if (parent != null)
            {
                go.transform.SetParent(parent, false);
            }
            else
            {
                // The editor may hand new objects a default parent, a scene root has none.
                go.transform.SetParent(null, false);
                if (prefabRoot == null && go.scene != scene)
                {
                    SceneManager.MoveGameObjectToScene(go, scene);
                }
            }
            if (Json.Has(op, "SiblingIndex"))
            {
                SetSiblingIndex(go, Json.Int(op, "SiblingIndex", 0));
            }
        }

        // Undo records objects, not the order of a scene's roots. In a scene edited under undo (open in the editor)
        // a root reorder could not be rolled back, so it is refused there.
        void SetSiblingIndex(GameObject go, int index)
        {
            if (rootsKeepOrder && go.transform.parent == null)
            {
                throw new InvalidOperationException("SiblingIndex for a scene root cannot be undone in a scene open in the editor. Close the scene and rerun, or leave SiblingIndex out");
            }
            go.transform.SetSiblingIndex(index);
        }

        void AddGameObject(JToken op, string label)
        {
            string goName = Json.Str(op, "Name");
            if (string.IsNullOrEmpty(goName))
            {
                Fail(label, "needs \"Name\"");
                return;
            }
            Transform parent;
            if (!FindParent(op, label, out parent))
            {
                return;
            }
            // Straight into the target scene (the prefab's preview scene, or the edited scene).
            GameObject go = GameObjects.Spawn(goName, prefabRoot != null ? prefabRoot.scene : scene);
            if (useUndo)
            {
                // Registered before anything below can fail, so a revert removes the object again.
                Undo.RegisterCreatedObjectUndo(go, "Add " + goName);
            }
            if (Json.Bool(op, "RectTransform", false) || (parent != null && parent is RectTransform))
            {
                go.AddComponent<RectTransform>();
            }
            Place(go, parent, op);
            if (!SetTransform(go, op, label) || !SetGameObjectFields(go, op, label))
            {
                return;
            }
            var components = Json.Arr(op, "Components");
            if (components != null)
            {
                foreach (JToken entry in components)
                {
                    if (entry.Type == JTokenType.Object && !CheckKeys(entry, new[] { "Type", "Properties" }, label + " Components entry"))
                    {
                        return;
                    }
                    string type = entry.Type == JTokenType.String ? (string)entry : Json.Str(entry, "Type");
                    var props = entry.Type == JTokenType.Object ? Json.Obj(entry, "Properties") : null;
                    if (AddComponentTo(go, type, props, label) == null)
                    {
                        return;
                    }
                }
            }
            Done("added GameObject " + HierarchyPath.Of(go));
        }

        void AddPrefabInstance(JToken op, string label)
        {
            string prefabPath = Json.Str(op, "Prefab");
            var prefab = prefabPath != null ? AssetDatabase.LoadMainAssetAtPath(prefabPath) as GameObject : null;
            if (prefab == null)
            {
                Fail(label, "\"Prefab\" must name a prefab or model asset, got " + (prefabPath ?? "nothing"));
                return;
            }
            Transform parent;
            if (!FindParent(op, label, out parent))
            {
                return;
            }
            if (prefabRoot != null && prefabPath != null && string.Equals(prefabPath, this.prefabPath, StringComparison.OrdinalIgnoreCase))
            {
                Fail(label, "a prefab cannot contain an instance of itself");
                return;
            }
            GameObject instance = parent != null
                ? (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent)
                : (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
            if (instance == null)
            {
                Fail(label, "Unity could not instantiate " + prefabPath);
                return;
            }
            if (useUndo)
            {
                Undo.RegisterCreatedObjectUndo(instance, "Add " + instance.name);
            }
            string newName = Json.Str(op, "Name");
            if (!string.IsNullOrEmpty(newName))
            {
                instance.name = newName;
            }
            if (Json.Has(op, "SiblingIndex"))
            {
                SetSiblingIndex(instance, Json.Int(op, "SiblingIndex", 0));
            }
            if (!SetTransform(instance, op, label) || !SetGameObjectFields(instance, op, label))
            {
                return;
            }
            RecordOverrides(instance);
            Done("added instance of " + prefabPath + " at " + HierarchyPath.Of(instance));
        }

        void Duplicate(JToken op, string label)
        {
            GameObject original = Find(op, "Path", label);
            if (original == null)
            {
                return;
            }
            if (original == prefabRoot)
            {
                Fail(label, "cannot duplicate the prefab root");
                return;
            }
            Transform from = original.transform.parent;
            Transform parent = from;
            if (Json.Has(op, "Parent") && !FindParent(op, label, out parent))
            {
                return;
            }
            string originalPath = HierarchyPath.Of(original);
            if (parent != null && (parent == original.transform || parent.IsChildOf(original.transform)))
            {
                Fail(label, "cannot duplicate '" + originalPath + "' into itself");
                return;
            }
            GameObject copy = Copy(original);
            if (copy == null)
            {
                Fail(label, "Unity could not duplicate '" + originalPath + "'");
                return;
            }
            if (useUndo)
            {
                Undo.RegisterCreatedObjectUndo(copy, "Duplicate " + original.name);
            }
            string newName = Json.Str(op, "Name");
            if (!string.IsNullOrEmpty(newName))
            {
                copy.name = newName;
            }
            Place(copy, parent, op);
            // Right after the original. The order of an open scene's roots cannot be undone, Unity's is kept there.
            if (!Json.Has(op, "SiblingIndex") && parent == from && (parent != null || !rootsKeepOrder))
            {
                copy.transform.SetSiblingIndex(original.transform.GetSiblingIndex() + 1);
            }
            if (!SetTransform(copy, op, label) || !SetGameObjectFields(copy, op, label))
            {
                return;
            }
            RecordOverrides(copy);
            Done("duplicated " + originalPath + " as " + HierarchyPath.Of(copy));
        }

        // Ctrl+D: nested prefabs stay linked, overrides stay and references inside follow. Instantiate keeps none of that.
        static GameObject Copy(GameObject original)
        {
#if UNITY_6000_0_OR_NEWER
            return GameObjectUtility.DuplicateGameObject(original);
#else
            // 2022.3 has no such method, the Editor's own duplicate works on the selection.
            Object[] selected = Selection.objects;
            try
            {
                Selection.activeGameObject = original;
                Unsupported.DuplicateGameObjectsUsingPasteboard();
                GameObject copy = Selection.activeGameObject;
                return copy != original ? copy : null;
            }
            finally
            {
                Selection.objects = selected;
            }
#endif
        }

        bool SetTransform(GameObject go, JToken op, string label)
        {
            Transform t = go.transform;
            foreach (string key in TransformKeys)
            {
                if (!Json.Has(op, key))
                {
                    continue;
                }
                var list = Json.Get(op, key) as JArray;
                double x = 0, y = 0, z = 0;
                if (list == null || list.Count != 3 || !Json.TryDouble(list[0], out x) || !Json.TryDouble(list[1], out y) || !Json.TryDouble(list[2], out z))
                {
                    Fail(label, key + ": takes [x, y, z]");
                    return false;
                }
                var value = new Vector3((float)x, (float)y, (float)z);
                if (key == "Rotation")
                {
                    t.localEulerAngles = value;
                }
                else if (key == "Scale")
                {
                    t.localScale = value;
                }
                else if (t is RectTransform || t.parent is RectTransform)
                {
                    Fail(label, "Position: a RectTransform is placed with Set and m_AnchoredPosition");
                    return false;
                }
                else
                {
                    t.localPosition = value;
                }
            }
            return true;
        }

        // Values set directly, not through SerializedProperty, have to be recorded as overrides of an instance.
        static void RecordOverrides(GameObject go)
        {
            if (PrefabUtility.IsPartOfPrefabInstance(go))
            {
                PrefabUtility.RecordPrefabInstancePropertyModifications(go);
                PrefabUtility.RecordPrefabInstancePropertyModifications(go.transform);
            }
        }

        void Delete(JToken op, string label)
        {
            GameObject go = Find(op, "Path", label);
            if (go == null)
            {
                return;
            }
            if (go == prefabRoot)
            {
                Fail(label, "cannot delete the prefab root");
                return;
            }
            if (PrefabUtility.IsPartOfPrefabInstance(go) && !PrefabUtility.IsOutermostPrefabInstanceRoot(go) && !PrefabUtility.IsAddedGameObjectOverride(go))
            {
                Fail(label, "'" + HierarchyPath.Of(go) + "' belongs to a prefab instance. Delete the instance root, edit the source prefab, or UnpackPrefab first");
                return;
            }
            string path = HierarchyPath.Of(go);
            if (useUndo)
            {
                Undo.DestroyObjectImmediate(go);
            }
            else
            {
                Object.DestroyImmediate(go);
            }
            Done("deleted " + path);
        }

        void Rename(JToken op, string label)
        {
            GameObject go = Find(op, "Path", label);
            string newName = Json.Str(op, "NewName");
            if (go == null)
            {
                return;
            }
            if (string.IsNullOrEmpty(newName))
            {
                Fail(label, "needs \"NewName\"");
                return;
            }
            string before = HierarchyPath.Of(go);
            if (useUndo)
            {
                Undo.RecordObject(go, "Rename");
            }
            go.name = newName;
            Done("renamed " + before + " to " + HierarchyPath.Of(go));
        }

        void Reparent(JToken op, string label)
        {
            GameObject go = Find(op, "Path", label);
            if (go == null)
            {
                return;
            }
            if (go == prefabRoot)
            {
                Fail(label, "cannot reparent the prefab root");
                return;
            }
            Transform parent;
            if (!FindParent(op, label, out parent))
            {
                return;
            }
            if (parent != null && (parent == go.transform || parent.IsChildOf(go.transform)))
            {
                Fail(label, "cannot move '" + HierarchyPath.Of(go) + "' under itself");
                return;
            }
            bool stays = Json.Bool(op, "WorldPositionStays", false);
            string before = HierarchyPath.Of(go);
            if (useUndo)
            {
                Undo.SetTransformParent(go.transform, parent, stays, "Reparent");
            }
            else
            {
                go.transform.SetParent(parent, stays);
            }
            if (parent == null && prefabRoot == null && go.scene != scene)
            {
                SceneManager.MoveGameObjectToScene(go, scene);
            }
            if (Json.Has(op, "SiblingIndex"))
            {
                if (useUndo && go.transform.parent != null)
                {
                    Undo.RegisterFullObjectHierarchyUndo(go.transform.parent.gameObject, "Reorder");
                }
                SetSiblingIndex(go, Json.Int(op, "SiblingIndex", 0));
            }
            Done("moved " + before + " to " + HierarchyPath.Of(go));
        }

        bool SetGameObjectFields(GameObject go, JToken op, string label)
        {
            bool any = Json.Has(op, "Active") || Json.Has(op, "Tag") || Json.Has(op, "Layer") || Json.Has(op, "Static");
            if (!any)
            {
                return true;
            }
            if (useUndo)
            {
                Undo.RecordObject(go, "Set GameObject");
            }
            if (Json.Has(op, "Active"))
            {
                go.SetActive(Json.Bool(op, "Active", true));
            }
            if (Json.Has(op, "Tag"))
            {
                string tag = Json.Str(op, "Tag");
                if (!InternalEditorUtility.tags.Contains(tag))
                {
                    Fail(label, "tag '" + tag + "' is not defined. Tags: " + string.Join(", ", InternalEditorUtility.tags));
                    return false;
                }
                go.tag = tag;
            }
            if (Json.Has(op, "Layer"))
            {
                JToken layer = Json.Get(op, "Layer");
                int index;
                if (layer.Type == JTokenType.Integer)
                {
                    index = ValueCodec.TryInt(layer, out index) ? index : -1;
                }
                else
                {
                    index = LayerMask.NameToLayer((string)layer);
                }
                if (index < 0 || index > 31)
                {
                    Fail(label, "layer '" + layer + "' is not defined");
                    return false;
                }
                go.layer = index;
            }
            if (Json.Has(op, "Static"))
            {
                StaticEditorFlags flags;
                string error;
                if (!ParseStatic(Json.Get(op, "Static"), out flags, out error))
                {
                    Fail(label, error);
                    return false;
                }
                GameObjectUtility.SetStaticEditorFlags(go, flags);
            }
            return true;
        }

        public static bool ParseStatic(JToken value, out StaticEditorFlags flags, out string error)
        {
            flags = 0;
            error = null;
            if (value.Type == JTokenType.Boolean)
            {
                if ((bool)value)
                {
                    foreach (StaticEditorFlags f in Enum.GetValues(typeof(StaticEditorFlags)))
                    {
                        flags |= f;
                    }
                }
                return true;
            }
            var names = value as JArray;
            if (names == null)
            {
                error = "\"Static\" is true, false or a list of StaticEditorFlags names";
                return false;
            }
            foreach (JToken n in names)
            {
                StaticEditorFlags f;
                if (!EnumNames.TryParse((string)n, out f))
                {
                    error = "'" + n + "' is not a StaticEditorFlags name. Names: " + string.Join(", ", Enum.GetNames(typeof(StaticEditorFlags)));
                    return false;
                }
                flags |= f;
            }
            return true;
        }

        void AddComponent(JToken op, string label)
        {
            GameObject go = Find(op, "Path", label);
            if (go == null)
            {
                return;
            }
            AddComponentTo(go, Json.Str(op, "Type"), Json.Obj(op, "Properties"), label);
        }

        Component AddComponentTo(GameObject go, string typeName, JObject properties, string label)
        {
            string error;
            Type type = TypeResolver.Find(typeName, typeof(Component), out error);
            if (type == null)
            {
                Fail(label, error);
                return null;
            }
            if (type.IsAbstract)
            {
                Fail(label, type.Name + " is abstract");
                return null;
            }
            if (type == typeof(Transform))
            {
                Fail(label, "every GameObject already has a Transform");
                return null;
            }
            Component c = useUndo ? Undo.AddComponent(go, type) : go.AddComponent(type);
            if (c == null)
            {
                Fail(label, "Unity refused to add " + type.Name + " to '" + HierarchyPath.Of(go) + "' (DisallowMultipleComponent, a conflicting component, or a script that does not compile)");
                return null;
            }
            SetDefaultFont(c);
            if (properties != null && !WriteProperties(c, properties, null, label))
            {
                return null;
            }
            Done("added " + TypeResolver.DisplayName(type) + " to " + HierarchyPath.Of(go));
            return c;
        }

        void RemoveComponent(JToken op, string label)
        {
            GameObject go = Find(op, "Path", label);
            if (go == null)
            {
                return;
            }
            string error;
            var c = HierarchyPath.ResolveComponent(go, Json.Str(op, "Type"), Json.Int(op, "Index", 0), out error) as Component;
            if (c == null)
            {
                Fail(label, error ?? "\"Type\" must name a component");
                return;
            }
            if (c is Transform)
            {
                Fail(label, "a Transform cannot be removed");
                return;
            }
            var dependents = go.GetComponents<Component>()
                .Where(other => other != null && other != c && RequiresType(other.GetType(), c.GetType()))
                .Select(other => TypeResolver.DisplayName(other.GetType()))
                .ToList();
            if (dependents.Count > 0)
            {
                Fail(label, TypeResolver.DisplayName(c.GetType()) + " is required by " + string.Join(", ", dependents) + ". Remove those first");
                return;
            }
            string what = TypeResolver.DisplayName(c.GetType());
            if (useUndo)
            {
                Undo.DestroyObjectImmediate(c);
            }
            else
            {
                Object.DestroyImmediate(c);
            }
            Done("removed " + what + " from " + HierarchyPath.Of(go));
        }

        static bool RequiresType(Type owner, Type required)
        {
            foreach (RequireComponent rc in owner.GetCustomAttributes(typeof(RequireComponent), true))
            {
                foreach (Type t in new[] { rc.m_Type0, rc.m_Type1, rc.m_Type2 })
                {
                    if (t != null && t.IsAssignableFrom(required))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        // A TextMeshPro text takes the default font of TMP Settings when it wakes. On an inactive object it does not wake
        // here, and the file would name no font. Called before the spec's own properties are written, so a font there, or
        // null, wins. By name, TextMeshPro is not in every project. Its settings are read from the asset:
        // TMP_Settings.instance opens a window when the project has none.
        void SetDefaultFont(Component added)
        {
            Type text = added.GetType();
            while (text != null && text.FullName != "TMPro.TMP_Text")
            {
                text = text.BaseType;
            }
            if (text == null)
            {
                return;
            }
            var so = new SerializedObject(added);
            SerializedProperty font = so.FindProperty("m_fontAsset");
            Object settings = Resources.Load("TMP Settings");
            if (settings == null || font == null || font.objectReferenceValue != null)
            {
                return;
            }
            SerializedProperty byDefault = new SerializedObject(settings).FindProperty("m_defaultFontAsset");
            if (byDefault == null || byDefault.objectReferenceValue == null)
            {
                return;
            }
            font.objectReferenceValue = byDefault.objectReferenceValue;
            if (useUndo)
            {
                so.ApplyModifiedProperties();
            }
            else
            {
                so.ApplyModifiedPropertiesWithoutUndo();
            }
        }

        void Set(JToken op, string label)
        {
            GameObject go = Find(op, "Path", label);
            if (go == null)
            {
                return;
            }
            string error;
            Object target = HierarchyPath.ResolveComponent(go, Json.Str(op, "Component"), Json.Int(op, "Index", 0), out error);
            if (target == null)
            {
                Fail(label, error);
                return;
            }
            var properties = Json.Obj(op, "Properties");
            var arrayOps = Json.Arr(op, "ArrayOps");
            if (properties == null && arrayOps == null)
            {
                Fail(label, "needs \"Properties\" or \"ArrayOps\"");
                return;
            }
            if (WriteProperties(target, properties, arrayOps, label))
            {
                log.Info("set " + (properties != null ? string.Join(", ", properties.Properties().Select(p => p.Name)) : "array ops") + " on " + PropertyIO.Describe(target));
            }
        }

        bool WriteProperties(Object target, JObject properties, JArray arrayOps, string label)
        {
            var wc = new WriteContext { Scope = scope, UseUndo = useUndo, Changes = new List<JObject>(), Shown = Shown };
            if (!PropertyIO.Write(target, properties, arrayOps, wc))
            {
                foreach (string e in wc.Errors)
                {
                    Fail(label, e);
                }
                return false;
            }
            if (wc.Changes.Count > 0 || arrayOps != null)
            {
                Touched = true;
            }
            if (PlanChanges != null)
            {
                string where = PropertyIO.Describe(target);
                foreach (JObject change in wc.Changes)
                {
                    var entry = new JObject { ["Object"] = where };
                    entry.Merge(change);
                    PlanChanges.Add(entry);
                }
            }
            return true;
        }

        void RevertOverrides(JToken op, string label)
        {
            GameObject go = Find(op, "Path", label);
            if (go == null)
            {
                return;
            }
            if (!PrefabUtility.IsPartOfPrefabInstance(go))
            {
                Fail(label, "'" + HierarchyPath.Of(go) + "' is not part of a prefab instance");
                return;
            }
            InteractionMode mode = useUndo ? InteractionMode.UserAction : InteractionMode.AutomatedAction;
            string component = Json.Str(op, "Component");
            if (component != null)
            {
                string error;
                Object target = HierarchyPath.ResolveComponent(go, component, Json.Int(op, "Index", 0), out error);
                if (target == null)
                {
                    Fail(label, error);
                    return;
                }
                PrefabUtility.RevertObjectOverride(target, mode);
                Done("reverted overrides on " + PropertyIO.Describe(target));
                return;
            }
            GameObject root = PrefabUtility.GetOutermostPrefabInstanceRoot(go);
            if (root != go)
            {
                Fail(label, "give the instance root '" + HierarchyPath.Of(root) + "', or a \"Component\" to revert one object");
                return;
            }
            PrefabUtility.RevertPrefabInstance(go, mode);
            Done("reverted every override of " + HierarchyPath.Of(go));
        }

        void UnpackPrefab(JToken op, string label)
        {
            GameObject go = Find(op, "Path", label);
            if (go == null)
            {
                return;
            }
            if (!PrefabUtility.IsOutermostPrefabInstanceRoot(go))
            {
                Fail(label, "'" + HierarchyPath.Of(go) + "' is not an outermost prefab instance root");
                return;
            }
            PrefabUnpackMode unpack = Json.Bool(op, "Completely", false) ? PrefabUnpackMode.Completely : PrefabUnpackMode.OutermostRoot;
            PrefabUtility.UnpackPrefabInstance(go, unpack, useUndo ? InteractionMode.UserAction : InteractionMode.AutomatedAction);
            Done("unpacked " + HierarchyPath.Of(go));
        }

        void RemoveMissingScripts(JToken op, string label)
        {
            var targets = new List<GameObject>();
            if (Json.Has(op, "Path"))
            {
                GameObject go = Find(op, "Path", label);
                if (go == null)
                {
                    return;
                }
                targets.Add(go);
            }
            else
            {
                targets.AddRange(scope.Roots);
            }
            bool recursive = Json.Bool(op, "Recursive", true);
            int removed = 0;
            var scripts = new UnusableScripts();
            string file = prefabPath ?? scene.path;
            foreach (GameObject top in targets)
            {
                IEnumerable<GameObject> all = recursive ? HierarchyPath.DepthFirst(top) : new[] { top };
                foreach (GameObject go in all.ToList())
                {
                    UnusableScripts.Cause intact = scripts.Intact(go, file);
                    if (intact != null)
                    {
                        if (prefabRoot != null)
                        {
                            // Unity saves no prefab that keeps one, the dry run has to say so too.
                            Fail(label, UnusableScripts.Left(go, file, intact));
                            return;
                        }
                        log.Warn(UnusableScripts.Left(go, file, intact));
                        continue;
                    }
                    if (GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(go) == 0)
                    {
                        continue;
                    }
                    if (PrefabUtility.IsPartOfPrefabInstance(go) && !PrefabUtility.IsAddedGameObjectOverride(go))
                    {
                        log.Warn(HierarchyPath.Of(go) + ": its missing scripts come from the source prefab, clean that prefab");
                        continue;
                    }
                    if (useUndo)
                    {
                        // The full hierarchy record also captures the component list, a plain object record does not.
                        Undo.RegisterFullObjectHierarchyUndo(go, "Remove missing scripts");
                    }
                    removed += GameObjectUtility.RemoveMonoBehavioursWithMissingScript(go);
                }
            }
            Done("removed " + removed + " missing script component(s)" + (Json.Has(op, "Path") ? " from " + HierarchyPath.Of(targets[0]) : string.Empty));
        }
    }
}
