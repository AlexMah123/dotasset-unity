using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DotAsset
{
    // Reads a whole object into {"<property>": value}, and writes such a map back.
    // Keys are SerializedProperty paths: script field names ("speed", "loadout.primary"), or the m_ names
    // of built-in components ("m_Mass", "m_LocalPosition"). Array elements: "items[2]" or "items.Array.data[2]".
    // A key without its m_ prefix is tried with it, so "mass" finds "m_Mass".
    public static class PropertyIO
    {
        // Bookkeeping fields every object carries, never interesting to read or write.
        public static readonly HashSet<string> Skip = new HashSet<string>
        {
            "m_ObjectHideFlags",
            "m_CorrespondingSourceObject",
            "m_PrefabInstance",
            "m_PrefabAsset",
            "m_GameObject",
            "m_Script",
            "m_EditorHideFlags",
            "m_EditorClassIdentifier",
            "m_Name",
        };

        // Hierarchy fields expressed by the export's structure instead.
        static readonly HashSet<string> SkipOnHierarchy = new HashSet<string>
        {
            "m_Children",
            "m_Father",
            "m_Component",
            "m_RootOrder",
        };

        public static JObject Read(Object target, ReadOptions opt, JObject defaults = null, bool hierarchy = false)
        {
            var result = new JObject();
            var so = new SerializedObject(target);
            SerializedProperty it = so.GetIterator();
            bool enter = true;
            while (it.Next(enter))
            {
                enter = false;
                if (Skip.Contains(it.name) || (hierarchy && SkipOnHierarchy.Contains(it.name)))
                {
                    continue;
                }
                JToken value = ValueCodec.Read(it, opt);
                if (defaults != null)
                {
                    JToken d = defaults[it.name];
                    if (d != null && JToken.DeepEquals(d, value))
                    {
                        continue;
                    }
                }
                result[it.name] = value;
            }
            return result;
        }

        static readonly Regex Bracket = new Regex(@"(?<!\.Array\.data)\[(\d+)\]", RegexOptions.Compiled);

        public static string NormalizePath(string path)
        {
            return Bracket.Replace(path, ".Array.data[$1]");
        }

        // Fields of built-in components Unity 6 gave another name: component, old, new. An audio source still lists the old
        // one and empties it again after a write.
        static readonly string[][] Renamed =
        {
            new[] { "AudioSource", "m_audioClip", "m_Resource" },
            new[] { "Rigidbody2D", "m_LinearDrag", "m_LinearDamping" },
            new[] { "Rigidbody2D", "m_AngularDrag", "m_AngularDamping" },
        };

        // The name of today for an old one, so a spec written for Unity 2022.3 works. An export lists both names of an
        // audio source, the old one empty: beside the new name in one block the old one stays what it is.
        static string NameNow(SerializedObject so, string name, JObject block)
        {
            string type = so.targetObject == null ? null : so.targetObject.GetType().Name;
            string[] renamed = Renamed.FirstOrDefault(r => r[0] == type && r[1] == name);
            if (renamed == null || so.FindProperty(renamed[2]) == null
                || (block != null && block.Properties().Any(p => p.Name == renamed[2] || "m_" + p.Name == renamed[2])))
            {
                return name;
            }
            return renamed[2];
        }

        // block is the "Properties" the key stands in, null for a key of its own.
        public static SerializedProperty Find(SerializedObject so, string key, WriteContext wc, JObject block = null)
        {
            string path = NameNow(so, NormalizePath(key), block);
            string head = path.IndexOf('.') < 0 ? path : path.Substring(0, path.IndexOf('.'));
            string prefixed = head.Length > 0 && !head.StartsWith("m_", StringComparison.Ordinal)
                ? "m_" + char.ToUpperInvariant(head[0]) + head.Substring(1)
                : head;
            if (IsBookkeeping(head))
            {
                // Prefab links, the owning GameObject and the hierarchy lists are Unity's bookkeeping.
                wc.Fail(null, "'" + key + "' is bookkeeping Unity maintains itself and is not written. Use the hierarchy ops to change structure");
                return null;
            }
            SerializedProperty prop = so.FindProperty(path);
            if (prop != null)
            {
                return prop;
            }
            // "mass" -> "m_Mass", "settings.range" -> "m_Settings.range"
            int dot = path.IndexOf('.');
            string rest = dot < 0 ? string.Empty : path.Substring(dot);
            if (prefixed != head)
            {
                if (IsBookkeeping(prefixed))
                {
                    // "gameObject" is not a field of this object, and its m_ form is Unity's bookkeeping.
                    wc.Fail(null, "'" + key + "' would be " + prefixed + ", which is bookkeeping Unity maintains itself and is not written");
                    return null;
                }
                string alt = NameNow(so, prefixed + rest, block);
                prop = so.FindProperty(alt);
                if (prop != null)
                {
                    return prop;
                }
            }
            wc.Fail(null, "'" + key + "' is not a property of " + Describe(so.targetObject) + ". Top-level properties: " + string.Join(", ", TopLevelNames(so).Take(40)));
            return null;
        }

        static bool IsBookkeeping(string name)
        {
            return (Skip.Contains(name) && name != "m_Name") || SkipOnHierarchy.Contains(name);
        }

        public static IEnumerable<string> TopLevelNames(SerializedObject so)
        {
            SerializedProperty it = so.GetIterator();
            bool enter = true;
            while (it.Next(enter))
            {
                enter = false;
                if (!Skip.Contains(it.name))
                {
                    yield return it.name;
                }
            }
        }

        public static string Describe(Object o)
        {
            if (o == null)
            {
                return "(null)";
            }
            var c = o as Component;
            if (c != null)
            {
                return TypeResolver.DisplayName(o.GetType()) + " on '" + HierarchyPath.Of(c.gameObject) + "'";
            }
            return TypeResolver.DisplayName(o.GetType()) + " '" + o.name + "'";
        }

        public static void Commit(SerializedObject so, bool useUndo)
        {
            if (useUndo)
            {
                so.ApplyModifiedProperties();
            }
            else
            {
                so.ApplyModifiedPropertiesWithoutUndo();
            }
        }

        // Writes {"path": value} and, when given, ArrayOps. Returns false with the reasons in wc.Errors.
        public static bool Write(Object target, JObject properties, JArray arrayOps, WriteContext wc)
        {
            int before = wc.Errors.Count;
            var so = new SerializedObject(target);
            // The values before the write, only when the caller records changes. Never updated, so it keeps them.
            SerializedObject old = wc.Changes != null ? new SerializedObject(target) : null;
            var touched = new List<string>();
            var written = new List<string>();
            if (properties != null)
            {
                foreach (var kv in properties)
                {
                    SerializedProperty prop = Find(so, kv.Key, wc, properties);
                    if (prop == null)
                    {
                        break;
                    }
                    Remember(touched, prop);
                    if (!ValueCodec.Write(prop, kv.Value, wc))
                    {
                        break;
                    }
                    written.Add(MapPath(so, prop.propertyPath) ?? prop.propertyPath);
                }
            }
            if (wc.Errors.Count == before && arrayOps != null)
            {
                if (old != null)
                {
                    var scratch = new WriteContext();
                    foreach (JToken op in arrayOps)
                    {
                        string key = Json.Str(op, "Property");
                        SerializedProperty array = key != null ? Find(so, key, scratch) : null;
                        Remember(touched, array);
                    }
                }
                try
                {
                    ApplyArrayOps(so, arrayOps, written, wc);
                }
                catch (SpecValueException e)
                {
                    wc.Fail(null, "ArrayOps entry: " + e.Message);
                }
            }
            if (wc.Errors.Count != before)
            {
                // A failed write is not applied. The one exception is a new [SerializeReference] instance, applied
                // early so its fields can be written, which the caller's session or snapshot rolls back.
                return false;
            }
            if (old != null)
            {
                foreach (string path in touched)
                {
                    JObject change = Change(old, so, path, wc);
                    if (change != null)
                    {
                        wc.Changes.Add(change);
                    }
                }
            }
            Commit(so, wc.UseUndo);
            // Applying runs Unity's consistency checks and OnValidate, which can clamp or replace a value. Saving what
            // Unity made of it instead of what the spec asked for would be a silent change, so the target fails.
            // Without an Update, so still holds what was written.
            var applied = new SerializedObject(target);
            foreach (string path in written)
            {
                JObject change = Change(so, applied, path, wc);
                if (change != null)
                {
                    wc.Fail(null, "Unity changed " + (string)change["Property"] + " on " + Describe(target) + " after the write (OnValidate or a range check): wrote "
                        + change["Before"].ToString(Newtonsoft.Json.Formatting.None) + ", now " + change["After"].ToString(Newtonsoft.Json.Formatting.None));
                }
            }
            return wc.Errors.Count == before;
        }

        static void Remember(List<string> touched, SerializedProperty prop)
        {
            string path = prop == null ? null : MapPath(prop.serializedObject, prop.propertyPath) ?? prop.propertyPath;
            if (path != null && !touched.Contains(path))
            {
                touched.Add(path);
            }
        }

        // The map path lies in or is, null when there is none. Unity sorts a map by key when it is applied
        // (applicationIdentifier in the player settings), so an entry's index says nothing and maps are compared whole.
        static string MapPath(SerializedObject so, string path)
        {
            for (int end = path.IndexOf('.'); ; end = path.IndexOf('.', end + 1))
            {
                string head = end < 0 ? path : path.Substring(0, end);
                SerializedProperty prop = so.FindProperty(head);
                if (IsMap(prop))
                {
                    return head;
                }
                if (end < 0)
                {
                    return null;
                }
            }
        }

        static bool IsMap(SerializedProperty prop)
        {
            return prop != null && prop.isArray && prop.propertyType == SerializedPropertyType.Generic && prop.type == "map";
        }

        // The same entries in any order.
        static bool SameEntries(SerializedProperty a, SerializedProperty b)
        {
            return a.arraySize == b.arraySize && Entries(a).SequenceEqual(Entries(b));
        }

        static IEnumerable<string> Entries(SerializedProperty map)
        {
            return ValueCodec.Read(map, ReadOptions.Unbounded).Select(e => e.ToString(Newtonsoft.Json.Formatting.None)).OrderBy(e => e, StringComparer.Ordinal);
        }

        // {"Property", "Before", "After"} when the value at path differs between two SerializedObjects of one target,
        // or null. The values are shortened. When the difference is past what they show, the entry is about the first
        // value that differs, by its own path, and a long string is shown from there.
        static JObject Change(SerializedObject was, SerializedObject now, string path, WriteContext wc)
        {
            SerializedProperty a = was.FindProperty(path);
            SerializedProperty b = now.FindProperty(path);
            if ((a == null && b == null) || (IsMap(a) && IsMap(b) && SameEntries(a, b)))
            {
                return null;
            }
            string first = a != null && b != null ? ValueCodec.FirstDifference(a, b) : path;
            if (first == null)
            {
                return null;
            }
            ReadOptions opt = ReadOptions.ForPlan(wc.Scope, wc.Shown);
            JToken before = a != null ? ValueCodec.Read(a, opt) : JValue.CreateNull();
            JToken after = b != null ? ValueCodec.Read(b, opt) : JValue.CreateNull();
            if (a != null && b != null && JToken.DeepEquals(before, after))
            {
                path = first;
                a = was.FindProperty(path);
                b = now.FindProperty(path);
                before = ValueCodec.Read(a, opt);
                after = ValueCodec.Read(b, opt);
                if (a.propertyType == SerializedPropertyType.String && JToken.DeepEquals(before, after))
                {
                    string x = a.stringValue;
                    string y = b.stringValue;
                    int at = 0;
                    while (at < x.Length && at < y.Length && x[at] == y[at])
                    {
                        at++;
                    }
                    before = ValueCodec.Excerpt(x, at, opt.MaxString);
                    after = ValueCodec.Excerpt(y, at, opt.MaxString);
                }
            }
            return new JObject { ["Property"] = path, ["Before"] = before, ["After"] = after };
        }

        // [{"Property": "items", "Insert": 2, "Value": {...}}, {"Property": "items", "Append": {...}}, {"Property": "items", "Remove": 3}]
        // Adds to written what has to hold after the write: how long each array is and the values the ops gave.
        static void ApplyArrayOps(SerializedObject so, JArray ops, List<string> written, WriteContext wc)
        {
            // Array path -> what each entry was given, null for one that was there. Kept in step with the array, a later
            // op moves the entries behind its own.
            var given = new Dictionary<string, List<JToken>>();
            foreach (JToken op in ops)
            {
                string strays = Json.UnknownKeys(op, "Property", "Insert", "Value", "Append", "Remove");
                if (strays != null)
                {
                    wc.Fail(null, "ArrayOps entry: " + strays);
                    return;
                }
                int actions = (Json.Get(op, "Insert") != null ? 1 : 0) + (Json.Get(op, "Append") != null ? 1 : 0) + (Json.Get(op, "Remove") != null ? 1 : 0);
                if (actions != 1)
                {
                    wc.Fail(null, "an ArrayOps entry does exactly one of Insert (with Value), Append or Remove");
                    return;
                }
                if (Json.Get(op, "Insert") != null && Json.Get(op, "Value") == null)
                {
                    wc.Fail(null, "an ArrayOps Insert needs \"Value\", the new entry would otherwise copy its neighbour");
                    return;
                }
                string key = Json.Str(op, "Property");
                if (key == null)
                {
                    wc.Fail(null, "an ArrayOps entry needs \"Property\"");
                    return;
                }
                SerializedProperty array = Find(so, key, wc);
                if (array == null)
                {
                    return;
                }
                if (!array.isArray || array.propertyType == SerializedPropertyType.String)
                {
                    wc.Fail(array, "is not an array");
                    return;
                }
                List<JToken> entries;
                if (!given.TryGetValue(array.propertyPath, out entries))
                {
                    given[array.propertyPath] = entries = new List<JToken>(new JToken[array.arraySize]);
                }
                if (Json.Has(op, "Remove"))
                {
                    int index = Json.Int(op, "Remove", -1);
                    if (index < 0 || index >= array.arraySize)
                    {
                        wc.Fail(array, "Remove index " + index + " is out of range, size " + array.arraySize);
                        return;
                    }
                    // An object reference element first clears to null on delete, a second delete removes it.
                    int size = array.arraySize;
                    array.DeleteArrayElementAtIndex(index);
                    if (array.arraySize == size)
                    {
                        array.DeleteArrayElementAtIndex(index);
                    }
                    entries.RemoveAt(index);
                    continue;
                }
                int at;
                JToken value;
                if (Json.Has(op, "Append"))
                {
                    at = array.arraySize;
                    value = Json.Get(op, "Append");
                }
                else if (Json.Has(op, "Insert"))
                {
                    at = Json.Int(op, "Insert", -1);
                    value = Json.Get(op, "Value");
                    if (at < 0 || at > array.arraySize)
                    {
                        wc.Fail(array, "Insert index " + at + " is out of range, size " + array.arraySize);
                        return;
                    }
                }
                else
                {
                    wc.Fail(array, "an ArrayOps entry needs Insert + Value, Append, or Remove");
                    return;
                }
                // Unity fills a new entry with a copy of its neighbour. Growing the array is the safe way to add at
                // the end, inserting is for positions inside it.
                if (at == array.arraySize)
                {
                    array.arraySize = at + 1;
                }
                else
                {
                    array.InsertArrayElementAtIndex(at);
                }
                SerializedProperty slot = array.GetArrayElementAtIndex(at);
                if (slot.propertyType == SerializedPropertyType.ManagedReference)
                {
                    // The copy of a [SerializeReference] neighbour is the same instance, start the new entry empty.
                    slot.managedReferenceValue = null;
                }
                bool fresh = wc.Fresh;
                wc.Fresh = true;
                bool ok = value == null || ValueCodec.Write(array.GetArrayElementAtIndex(at), value, wc);
                wc.Fresh = fresh;
                if (!ok)
                {
                    return;
                }
                entries.Insert(at, value);
            }
            foreach (var kv in given)
            {
                SerializedProperty array = so.FindProperty(kv.Key);
                if (IsMap(array))
                {
                    Remember(written, array);
                    continue;
                }
                written.Add(kv.Key + ".Array.size");
                for (int i = 0; i < kv.Value.Count; i++)
                {
                    if (kv.Value[i] != null)
                    {
                        Given(array.GetArrayElementAtIndex(i), kv.Value[i], written);
                    }
                }
            }
        }

        // The fields value names in prop. The others are OnValidate's to fill, an id for one.
        static void Given(SerializedProperty prop, JToken value, List<string> written)
        {
            var fields = value as JObject;
            if (fields == null || fields.Count == 0 || prop.propertyType != SerializedPropertyType.Generic || prop.isArray
                || fields.Properties().Any(f => prop.FindPropertyRelative(f.Name) == null))
            {
                Remember(written, prop);
                return;
            }
            foreach (var field in fields)
            {
                Given(prop.FindPropertyRelative(field.Key), field.Value, written);
            }
        }
    }

    // Default values of a type, read once per run from a fresh instance, so exports carry only what differs.
    public sealed class DefaultValues : IDisposable
    {
        readonly Dictionary<Type, JObject> cache = new Dictionary<Type, JObject>();

        public JObject For(Type type)
        {
            if (type == null)
            {
                return null;
            }
            JObject cached;
            if (cache.TryGetValue(type, out cached))
            {
                return cached;
            }
            JObject result = null;
            // A component may log while it is added to the scratch object, that is not the run's error.
            using (RunDispatcher.MuteEngineLog())
            {
                try
                {
                    result = Create(type);
                }
                catch (Exception)
                {
                    result = null;
                }
            }
            cache[type] = result;
            return result;
        }

        JObject Create(Type type)
        {
            if (typeof(ScriptableObject).IsAssignableFrom(type) && !type.IsAbstract)
            {
                var instance = ScriptableObject.CreateInstance(type);
                if (instance == null)
                {
                    return null;
                }
                instance.hideFlags = HideFlags.HideAndDontSave;
                try
                {
                    return PropertyIO.Read(instance, ReadOptions.Unbounded);
                }
                finally
                {
                    Object.DestroyImmediate(instance);
                }
            }
            if (typeof(Component).IsAssignableFrom(type) && !type.IsAbstract)
            {
                // Inactive, so Awake and OnEnable of the added component do not run.
                GameObject go = EditorUtility.CreateGameObjectWithHideFlags("DotAsset.Defaults", HideFlags.HideAndDontSave);
                go.SetActive(false);
                try
                {
                    Component c;
                    if (type == typeof(Transform))
                    {
                        c = go.transform;
                    }
                    else if (type == typeof(RectTransform))
                    {
                        c = go.AddComponent<RectTransform>();
                    }
                    else
                    {
                        c = go.AddComponent(type);
                    }
                    if (c == null)
                    {
                        return null;
                    }
                    return PropertyIO.Read(c, ReadOptions.Unbounded, null, true);
                }
                finally
                {
                    Object.DestroyImmediate(go);
                }
            }
            return null;
        }

        public void Dispose()
        {
            cache.Clear();
        }
    }
}
