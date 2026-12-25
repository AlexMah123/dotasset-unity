using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
#if UNITY_6000_0_OR_NEWER
using UnityEditor.Build.Profile;
#endif
using Object = UnityEngine.Object;

namespace DotAsset
{
    // Writes serialized properties of the settings files under ProjectSettings/, on disk and in the running editor.
    // Usage: dotasset.py EditProjectSettings --args '-spec="C:/temp/settings.json" -apply'
    // Documentation~/Edit.md
    public sealed class EditProjectSettingsCommand : DotAssetCommand
    {
        const string TagManager = SettingsFile.Folder + "TagManager.asset";
        const string Physics3D = SettingsFile.Folder + "DynamicsManager.asset";
        const string Physics2D = SettingsFile.Folder + "Physics2DSettings.asset";

        // Keys that name a thing instead of a serialized property, each with the files it belongs to and its shape.
        static readonly TypedKey[] TypedKeys =
        {
            new TypedKey("AddTags", JTokenType.Array, TagManager),
            new TypedKey("RemoveTags", JTokenType.Array, TagManager),
            new TypedKey("Layers", JTokenType.Object, TagManager),
            new TypedKey("SortingLayers", JTokenType.Array, TagManager),
            new TypedKey("Collisions", JTokenType.Array, Physics3D, Physics2D),
            new TypedKey("Scenes", JTokenType.Array, SettingsFile.BuildSettings),
        };

        static readonly string[] UnityTags = { "Untagged", "Respawn", "Finish", "EditorOnly", "MainCamera", "Player", "GameController" };
        static readonly int[] UnityLayers = { 0, 1, 2, 4, 5 };

        sealed class TypedKey
        {
            public readonly string Name;
            public readonly JTokenType Shape;
            public readonly string[] Files;

            public TypedKey(string name, JTokenType shape, params string[] files)
            {
                Name = name;
                Shape = shape;
                Files = files;
            }
        }

        public override string Summary
        {
            get { return "Project settings: name, bundle id, physics, quality, input and the other files under ProjectSettings/"; }
        }

        public override bool TakesAssetList
        {
            get { return false; }
        }

        public override IEnumerable<string> Arguments
        {
            get { return new[] { "spec" }; }
        }

        public override ExitCode Execute(RunContext ctx)
        {
            JArray targets = Spec.LoadTargets(ctx, "Targets", true);
            if (targets == null)
            {
                return ExitCode.Refused;
            }
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < targets.Count; i++)
            {
                string label = "Targets[" + i + "]";
                string[] allowed = new[] { "AssetPath", "Properties", "ArrayOps" }.Concat(TypedKeys.Select(k => k.Name)).ToArray();
                if (!Spec.CheckKeys(ctx, targets[i], label, allowed))
                {
                    return ExitCode.Refused;
                }
                string shape = Json.ShapeError(targets[i], "Properties", JTokenType.Object) ?? Json.ShapeError(targets[i], "ArrayOps", JTokenType.Array);
                string path = Json.Str(targets[i], "AssetPath");
                foreach (TypedKey key in TypedKeys)
                {
                    shape = shape ?? Json.ShapeError(targets[i], key.Name, key.Shape) ?? (path == null ? null : WrongFile(targets[i], key, path));
                }
                if (shape == null && path != null && !paths.Add(DotAssetPaths.Normalize(path)))
                {
                    // Each target is written on its own, the second could fail with the first already in the file.
                    shape = path + " is in the spec twice, put its changes in one target";
                }
                if (shape != null)
                {
                    ctx.Log.Error(label + ": " + shape);
                    return ExitCode.Refused;
                }
            }

            int written = 0;
            // The layer names as this spec leaves them: a dry run has them in no file and no memory.
            string[] layers = null;
            foreach (JToken target in targets)
            {
                string path = DotAssetPaths.Normalize(Json.Str(target, "AssetPath"));
                Object copy = null;
                try
                {
                    ctx.BeginTarget();
                    Object live = SettingsFile.Live(path);
                    string refused = string.IsNullOrEmpty(path) ? "needs \"AssetPath\""
                        : live == null ? path + " is not a settings file Unity loads as an asset"
                        : OpenWork.UnsavedIn(path);
                    if (refused != null)
                    {
                        ctx.FailTarget(path, refused);
                        continue;
                    }
                    copy = SettingsFile.Load(path);
                    if (layers == null)
                    {
                        layers = LayerNames(SettingsFile.Live(TagManager));
                    }
                    int failed = ctx.FailedTargets.Count;
                    if (Write(ctx, target, path, copy, live, layers))
                    {
                        written++;
                    }
                    if (string.Equals(path, TagManager, StringComparison.OrdinalIgnoreCase) && ctx.FailedTargets.Count == failed)
                    {
                        // After -apply the copy is gone and the live object has the names.
                        layers = LayerNames(copy) ?? LayerNames(SettingsFile.Live(TagManager));
                    }
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is InvalidOperationException)
                {
                    ctx.FailTarget(path, e.Message);
                }
                finally
                {
                    SettingsFile.Drop(copy);
                }
            }
            if (!ctx.DryRun)
            {
                ctx.Log.Info("wrote " + written + " settings file(s)");
            }
            return ctx.FailedTargets.Count > 0 ? ExitCode.Failed : ExitCode.Success;
        }

        // Edits the copy, and with -apply puts it in the place of the file and of live. True when the file was written.
        static bool Write(RunContext ctx, JToken target, string path, Object copy, Object live, string[] layers)
        {
            var changes = new List<JObject>();
            var verify = new List<JObject>();
            string error = Edit(ctx, target, copy, layers, changes, verify) ?? (ctx.TargetFailed() ? ctx.TargetError : null);
            if (error != null)
            {
                ctx.FailTarget(path, error);
                return false;
            }
            if (changes.Count == 0)
            {
                ctx.Log.Info(path + ": the values are already there, not saved");
                return false;
            }
            string names = string.Join(", ", changes.Select(c => (string)c["Property"]).Distinct().ToArray());
            ctx.PlanChanges(path, changes);
            if (!ctx.DryRun)
            {
                if (!ctx.KeepSettings(path, path))
                {
                    return false;
                }
                SettingsFile.Apply(copy, live, path, changes.Concat(verify).ToList());
                ctx.WarnIfSavedWithErrors(path);
            }
            ctx.Log.Info((ctx.DryRun ? "would set " : "set ") + names + " on " + path);
            if (changes.Any(c => (string)c["Property"] == "activeInputHandler"))
            {
                ctx.Log.Warn(SettingsFile.InputHandlerNote);
            }
            return !ctx.DryRun;
        }

        // Everything the target asks for, on the loaded copy only. Adds what changed, returns why it failed or null.
        static string Edit(RunContext ctx, JToken target, Object copy, string[] layers, List<JObject> changes, List<JObject> verify)
        {
            var properties = Json.Obj(target, "Properties");
            var arrayOps = Json.Arr(target, "ArrayOps");
            bool typed = TypedKeys.Any(k => Json.Has(target, k.Name));
            if (!typed && properties == null && arrayOps == null)
            {
                return "needs \"Properties\", \"ArrayOps\" or one of " + string.Join(", ", TypedKeys.Select(k => k.Name).ToArray());
            }
            if (typed)
            {
                string error = EditTyped(ctx, target, copy, layers, changes, verify);
                if (error != null)
                {
                    return error;
                }
            }
            if (properties == null && arrayOps == null)
            {
                return null;
            }
            var wc = new WriteContext { Scope = RefScope.None, UseUndo = false, Changes = changes, Shown = ctx.Shown };
            return PropertyIO.Write(copy, properties, arrayOps, wc) ? null : wc.Errors[0];
        }

        // The typed keys, on the loaded copy. changes get the names the plan and the log show, verify the serialized
        // arrays behind them, which the live object must have after the write.
        static string EditTyped(RunContext ctx, JToken target, Object copy, string[] layers, List<JObject> changes, List<JObject> verify)
        {
            var so = new SerializedObject(copy);
            var touched = new List<string>();
            string error;
            try
            {
                error = EditTags(ctx, target, so, changes, touched)
                    ?? EditLayers(ctx, target, so, changes, touched)
                    ?? EditSortingLayers(ctx, target, so, changes, touched)
                    ?? EditCollisions(ctx, target, so, layers, changes, touched)
                    ?? EditScenes(target, so, changes, touched);
            }
            catch (SpecValueException e)
            {
                return e.Message;
            }
            if (error != null)
            {
                return error;
            }
            so.ApplyModifiedPropertiesWithoutUndo();
            var applied = new SerializedObject(copy);
            foreach (string path in touched)
            {
                if (ValueCodec.FirstDifference(so.FindProperty(path), applied.FindProperty(path)) != null)
                {
                    return "Unity changed " + path + " after the write (OnValidate or a range check)";
                }
                verify.Add(new JObject { ["Property"] = path });
            }
            return null;
        }

        static string WrongFile(JToken target, TypedKey key, string path)
        {
            if (!Json.Has(target, key.Name) || key.Files.Any(f => string.Equals(f, DotAssetPaths.Normalize(path), StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }
            return key.Name + " is a key of " + string.Join(" or ", key.Files) + " targets, not of " + path;
        }

        static string[] LayerNames(Object tagManager)
        {
            SerializedProperty layers = tagManager == null ? null : new SerializedObject(tagManager).FindProperty("layers");
            return layers == null ? null : Enumerable.Range(0, layers.arraySize).Select(i => layers.GetArrayElementAtIndex(i).stringValue).ToArray();
        }

        static string Missing(string property)
        {
            return "this Unity version has no " + property + " in the file";
        }

        // Non-empty JSON strings, null with error when one is something else.
        static List<string> Names(JToken target, string key, out string error)
        {
            error = null;
            var names = new List<string>();
            foreach (JToken item in Json.Arr(target, key))
            {
                if (item.Type != JTokenType.String || ((string)item).Length == 0)
                {
                    error = key + ": " + ValueCodec.Show(item) + " is not a name";
                    return null;
                }
                names.Add((string)item);
            }
            return names;
        }

        static void SetStrings(SerializedProperty array, List<string> values)
        {
            array.arraySize = values.Count;
            for (int i = 0; i < values.Count; i++)
            {
                array.GetArrayElementAtIndex(i).stringValue = values[i];
            }
        }

        static string EditTags(RunContext ctx, JToken target, SerializedObject so, List<JObject> changes, List<string> touched)
        {
            bool add = Json.Has(target, "AddTags");
            bool remove = Json.Has(target, "RemoveTags");
            if (!add && !remove)
            {
                return null;
            }
            SerializedProperty tags = so.FindProperty("tags");
            if (tags == null)
            {
                return Missing("tags");
            }
            var before = Enumerable.Range(0, tags.arraySize).Select(i => tags.GetArrayElementAtIndex(i).stringValue).ToList();
            var after = before.ToList();
            string error;
            if (remove)
            {
                List<string> names = Names(target, "RemoveTags", out error);
                if (names == null)
                {
                    return error;
                }
                string builtIn = names.FirstOrDefault(n => UnityTags.Contains(n));
                if (builtIn != null)
                {
                    return "RemoveTags: " + builtIn + " is Unity's own tag and cannot be removed";
                }
                foreach (string name in names.Where(n => !before.Contains(n)))
                {
                    ctx.Log.Warn("RemoveTags: there is no tag '" + name + "'");
                }
                after.RemoveAll(names.Contains);
            }
            if (add)
            {
                List<string> names = Names(target, "AddTags", out error);
                if (names == null)
                {
                    return error;
                }
                foreach (string name in names)
                {
                    if (!UnityTags.Contains(name) && !after.Contains(name))
                    {
                        after.Add(name);
                    }
                }
            }
            if (before.SequenceEqual(after))
            {
                return null;
            }
            SetStrings(tags, after);
            touched.Add("tags");
            changes.Add(new JObject { ["Property"] = "Tags", ["Before"] = new JArray(before), ["After"] = new JArray(after) });
            return null;
        }

        static string EditLayers(RunContext ctx, JToken target, SerializedObject so, List<JObject> changes, List<string> touched)
        {
            JObject wanted = Json.Obj(target, "Layers");
            if (wanted == null)
            {
                return null;
            }
            SerializedProperty layers = so.FindProperty("layers");
            if (layers == null)
            {
                return Missing("layers");
            }
            var set = new Dictionary<int, string>();
            foreach (var entry in wanted)
            {
                int index;
                if (!int.TryParse(entry.Key, NumberStyles.None, CultureInfo.InvariantCulture, out index) || index >= layers.arraySize)
                {
                    return "Layers: " + entry.Key + " is not a layer index, 0 to " + (layers.arraySize - 1);
                }
                if (UnityLayers.Contains(index))
                {
                    return "Layers: layer " + index + " is Unity's and cannot be changed";
                }
                if (entry.Value.Type != JTokenType.String || set.ContainsKey(index))
                {
                    return "Layers." + entry.Key + ": " + ValueCodec.Show(entry.Value) + " is not a name, or the layer is given twice";
                }
                set[index] = (string)entry.Value;
            }
            foreach (var entry in set)
            {
                SerializedProperty layer = layers.GetArrayElementAtIndex(entry.Key);
                if (layer.stringValue != entry.Value)
                {
                    changes.Add(new JObject { ["Property"] = "Layers." + entry.Key, ["Before"] = layer.stringValue, ["After"] = entry.Value });
                    layer.stringValue = entry.Value;
                    if (!touched.Contains("layers"))
                    {
                        touched.Add("layers");
                    }
                }
            }
            string[] names = Enumerable.Range(0, layers.arraySize).Select(i => layers.GetArrayElementAtIndex(i).stringValue).ToArray();
            string twice = set.Values.FirstOrDefault(n => n.Length > 0 && names.Count(o => o == n) > 1);
            if (twice != null)
            {
                return "Layers: " + twice + " would be the name of two layers";
            }
            ctx.Log.Info("layers: " + string.Join(", ", names.Select((n, i) => i + " " + n).Where((n, i) => names[i].Length > 0).ToArray()));
            return null;
        }

        static string EditSortingLayers(RunContext ctx, JToken target, SerializedObject so, List<JObject> changes, List<string> touched)
        {
            if (!Json.Has(target, "SortingLayers"))
            {
                return null;
            }
            string error;
            List<string> wanted = Names(target, "SortingLayers", out error);
            if (wanted == null)
            {
                return error;
            }
            if (!wanted.Contains("Default") || wanted.Distinct().Count() != wanted.Count)
            {
                return "SortingLayers: the whole list, with Default in it and each name once";
            }
            SerializedProperty array = so.FindProperty("m_SortingLayers");
            if (array == null)
            {
                return Missing("m_SortingLayers");
            }
            var names = new List<string>();
            var ids = new List<long>();
            var locked = new List<bool>();
            for (int i = 0; i < array.arraySize; i++)
            {
                SerializedProperty entry = array.GetArrayElementAtIndex(i);
                names.Add(entry.FindPropertyRelative("name").stringValue);
                ids.Add(entry.FindPropertyRelative("uniqueID").longValue);
                SerializedProperty l = entry.FindPropertyRelative("locked");
                locked.Add(l != null && l.boolValue);
            }
            if (names.SequenceEqual(wanted))
            {
                return null;
            }
            var used = new HashSet<long>(ids);
            array.arraySize = wanted.Count;
            for (int i = 0; i < wanted.Count; i++)
            {
                int was = names.IndexOf(wanted[i]);
                long id = was >= 0 ? ids[was] : NewId(used);
                SerializedProperty entry = array.GetArrayElementAtIndex(i);
                entry.FindPropertyRelative("name").stringValue = wanted[i];
                entry.FindPropertyRelative("uniqueID").longValue = id;
                SerializedProperty l = entry.FindPropertyRelative("locked");
                if (l != null)
                {
                    l.boolValue = was >= 0 && locked[was];
                }
            }
            foreach (string name in names.Where(n => !wanted.Contains(n)))
            {
                ctx.Log.Warn("sorting layer '" + name + "' is left out, renderers on it lose it");
            }
            touched.Add("m_SortingLayers");
            changes.Add(new JObject { ["Property"] = "SortingLayers", ["Before"] = new JArray(names), ["After"] = new JArray(wanted) });
            return null;
        }

        static long NewId(HashSet<long> used)
        {
            long id;
            do
            {
                id = BitConverter.ToUInt32(Guid.NewGuid().ToByteArray(), 0);
            }
            while (id == 0 || !used.Add(id));
            return id;
        }

        static string EditCollisions(RunContext ctx, JToken target, SerializedObject so, string[] layers, List<JObject> changes, List<string> touched)
        {
            JArray pairs = Json.Arr(target, "Collisions");
            if (pairs == null)
            {
                return null;
            }
            SerializedProperty matrix = so.FindProperty("m_LayerCollisionMatrix");
            if (matrix == null || !matrix.isArray || matrix.arraySize != 32)
            {
                return Missing("m_LayerCollisionMatrix");
            }
            foreach (JToken pair in pairs)
            {
                if (pair.Type != JTokenType.Object)
                {
                    return "Collisions: " + ValueCodec.Show(pair) + " is not an object";
                }
                string strays = Json.UnknownKeys(pair, "A", "B", "Collide");
                if (strays != null || !Json.Has(pair, "Collide"))
                {
                    return "Collisions: " + (strays ?? "an entry needs A, B and Collide");
                }
                bool collide = Json.Bool(pair, "Collide", true);
                string error;
                int a = Layer(pair, "A", layers, out error);
                if (error != null)
                {
                    return error;
                }
                int b = Layer(pair, "B", layers, out error);
                if (error != null)
                {
                    return error;
                }
                bool was = (matrix.GetArrayElementAtIndex(a).longValue & (1L << b)) != 0;
                SetBit(matrix.GetArrayElementAtIndex(a), b, collide);
                SetBit(matrix.GetArrayElementAtIndex(b), a, collide);
                string name = LayerName(layers, a) + "/" + LayerName(layers, b);
                ctx.Log.Info(name + ": " + (collide ? "collide" : "no collision"));
                if (was != collide)
                {
                    changes.Add(new JObject { ["Property"] = "Collisions." + name, ["Before"] = was, ["After"] = collide });
                    if (!touched.Contains("m_LayerCollisionMatrix"))
                    {
                        touched.Add("m_LayerCollisionMatrix");
                    }
                }
            }
            return null;
        }

        static void SetBit(SerializedProperty row, int bit, bool on)
        {
            long bits = row.longValue;
            row.longValue = on ? bits | (1L << bit) : bits & ~(1L << bit);
        }

        static string LayerName(string[] layers, int index)
        {
            return layers != null && index < layers.Length && layers[index].Length > 0 ? layers[index] : index.ToString(CultureInfo.InvariantCulture);
        }

        // A layer name, or 0 to 31.
        static int Layer(JToken pair, string key, string[] layers, out string error)
        {
            error = null;
            JToken value = Json.Get(pair, key);
            if (value != null && value.Type == JTokenType.String && layers != null)
            {
                int named = Array.IndexOf(layers, (string)value);
                if (named >= 0 && ((string)value).Length > 0)
                {
                    return named;
                }
            }
            int index;
            if (value != null && (value.Type == JTokenType.Integer || value.Type == JTokenType.String)
                && int.TryParse(value.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out index) && index < 32)
            {
                return index;
            }
            error = "Collisions: " + key + " " + (value == null ? "is missing" : ValueCodec.Show(value) + " is not a layer name or 0 to 31");
            return -1;
        }

        static string EditScenes(JToken target, SerializedObject so, List<JObject> changes, List<string> touched)
        {
            JArray wanted = Json.Arr(target, "Scenes");
            if (wanted == null)
            {
                return null;
            }
#if UNITY_6000_0_OR_NEWER
            BuildProfile profile = BuildProfile.GetActiveBuildProfile();
            if (profile != null && profile.overrideGlobalScenes)
            {
                return "the active build profile has its own scene list";
            }
#endif
            var scenes = new List<JObject>();
            foreach (JToken item in wanted)
            {
                bool entry = item.Type == JTokenType.Object;
                string strays = entry ? Json.UnknownKeys(item, "Path", "Enabled") : null;
                JToken at = entry ? Json.Get(item, "Path") : item;
                if (strays != null || at == null || at.Type != JTokenType.String)
                {
                    return "Scenes: " + (strays ?? ValueCodec.Show(item) + " is not a path or {\"Path\", \"Enabled\"}");
                }
                string path = DotAssetPaths.Normalize((string)at);
                if (DotAssetPaths.Unsafe(path) != null || AssetDatabase.GetMainAssetTypeAtPath(path) != typeof(SceneAsset))
                {
                    return "Scenes: there is no scene at " + (string)at + (DotAssetPaths.Unsafe(path) == null ? AssetScan.Waiting(path) : string.Empty);
                }
                path = AssetDatabase.GUIDToAssetPath(AssetDatabase.AssetPathToGUID(path));
                if (scenes.Any(s => (string)s["Path"] == path))
                {
                    return "Scenes: " + path + " is listed twice";
                }
                scenes.Add(new JObject { ["Path"] = path, ["Enabled"] = !entry || Json.Bool(item, "Enabled", true) });
            }
            SerializedProperty array = so.FindProperty("m_Scenes");
            if (array == null)
            {
                return Missing("m_Scenes");
            }
            var before = new JArray();
            for (int i = 0; i < array.arraySize; i++)
            {
                SerializedProperty scene = array.GetArrayElementAtIndex(i);
                before.Add(new JObject { ["Path"] = scene.FindPropertyRelative("path").stringValue, ["Enabled"] = scene.FindPropertyRelative("enabled").boolValue });
            }
            var after = new JArray(scenes.Cast<object>().ToArray());
            if (JToken.DeepEquals(before, after))
            {
                return null;
            }
            array.arraySize = scenes.Count;
            for (int i = 0; i < scenes.Count; i++)
            {
                SerializedProperty scene = array.GetArrayElementAtIndex(i);
                string path = (string)scenes[i]["Path"];
                scene.FindPropertyRelative("path").stringValue = path;
                scene.FindPropertyRelative("enabled").boolValue = (bool)scenes[i]["Enabled"];
                SetGuid(scene.FindPropertyRelative("guid"), AssetDatabase.AssetPathToGUID(path));
            }
            touched.Add("m_Scenes");
            changes.Add(new JObject { ["Property"] = "Scenes", ["Before"] = before, ["After"] = after });
            return null;
        }

        // A GUID is four unsigned numbers, its text writes each from the lowest hex digit up.
        static void SetGuid(SerializedProperty guid, string text)
        {
            SerializedProperty part = guid.Copy();
            for (int i = 0; i < 4; i++)
            {
                part.Next(i == 0);
                char[] digits = text.Substring(i * 8, 8).ToCharArray();
                Array.Reverse(digits);
                part.longValue = long.Parse(new string(digits), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            }
        }
    }
}
