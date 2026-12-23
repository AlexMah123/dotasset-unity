using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.Serialization;
using Object = UnityEngine.Object;

namespace DotAsset
{
    // [SerializeReference] type entries as Unity writes them in YAML, type: {class: Outer/Inner, ns: My.Game, asm: Game},
    // and the "<assembly> <namespace>.<class>" form managedReferenceFullTypename and exports use for the same type.
    // A prefab instance stores that form as the value of an override of managedReferences[<rid>]. In both a generic
    // class names its arguments, Box`1[[My.Game.Item, Game]].
    static class ManagedTypes
    {
        // The entry on its line, rid is the id the line before gives. Unity may break a long line at a space.
        public static readonly Regex Entry = new Regex(@"^(?<=(?:- rid: (?<rid>-?\d+)\r?\n)?)(?<in> *)type: \{class: (?:'(?<cls>[^']*)'|(?<cls>[^',}]*)),\s+ns: (?<ns>[^,}]*),\s+asm: (?<asm>[^,}]*)\}(?=\r?$)",
            RegexOptions.Compiled | RegexOptions.Multiline);

        // The override, a whole m_Modifications entry: only this shape says that the value is a type and not the text
        // of some field.
        public static readonly Regex Override = new Regex(@"^(?<in> *)- target: \{[^}]*\}\r?\n\k<in>  propertyPath: (?<q>'?)managedReferences\[(?<rid>-?\d+)\]\k<q>\r?\n\k<in>  value: "
            + @"(?:'(?<type>[^']+)'|(?<type>[^'""\s][^\r\n]*(?:\r?\n\k<in>   +[^\r\n]+)*))(?=\r?\n\k<in>  objectReference: )", RegexOptions.Compiled | RegexOptions.Multiline);

        static readonly Regex OverridePath = new Regex(@"^managedReferences\[(-?\d+)\]$", RegexOptions.Compiled);
        static readonly Regex Document = new Regex(@"^--- !u!\d+ &(-?\d+)", RegexOptions.Compiled | RegexOptions.Multiline);

        // What Unity logs for each piece of data it cannot load, the very thing Missing looks for.
        static readonly string[] MissingTypeLogs =
        {
            "Could not update a managed instance value at property path",
            "The serialized array of [SerializeReference] objects is missing entry",
            "Trying to update the managed reference registry with invalid propertyPath",
        };

        static readonly Dictionary<string, Type> resolved = new Dictionary<string, Type>();

        public static string Name(string asm, string ns, string cls)
        {
            return (asm.Length > 0 ? asm + " " : string.Empty) + (ns.Length > 0 ? ns + "." : string.Empty) + cls;
        }

        public static string YamlEntry(string asm, string ns, string cls)
        {
            return "type: {class: " + cls + ", ns: " + ns + ", asm: " + asm + "}";
        }

        // "Game My.Game.Outer/Inner" or "My.Game.Outer/Inner", asm is null when none is given.
        public static bool Parse(string name, out string asm, out string ns, out string cls)
        {
            asm = null;
            ns = string.Empty;
            cls = null;
            if (string.IsNullOrEmpty(name))
            {
                return false;
            }
            string full = name.Trim();
            int space = full.IndexOf(' ');
            if (space >= 0)
            {
                asm = full.Substring(0, space);
                full = full.Substring(space + 1).Trim();
            }
            if (full.Length == 0)
            {
                return false;
            }
            int slash = full.IndexOf('/');
            int dot = full.LastIndexOf('.', slash >= 0 ? slash : full.Length - 1);
            ns = dot >= 0 ? full.Substring(0, dot) : string.Empty;
            cls = dot >= 0 ? full.Substring(dot + 1) : full;
            return cls.Length > 0 && full.IndexOfAny(new[] { ' ', ',', '{', '}' }) < 0;
        }

        public static void Split(Type type, out string asm, out string ns, out string cls)
        {
            asm = type.Assembly.GetName().Name;
            ns = type.Namespace ?? string.Empty;
            cls = (ns.Length > 0 ? type.FullName.Substring(ns.Length + 1) : type.FullName).Replace('+', '/');
        }

        // The compiled type the entry names, or null. Cached per domain, types only change with a reload.
        public static Type Resolve(string asm, string ns, string cls)
        {
            string key = Name(asm, ns, cls);
            Type type;
            if (resolved.TryGetValue(key, out type))
            {
                return type;
            }
            string full = (ns.Length > 0 ? ns + "." : string.Empty) + cls.Replace('/', '+');
            // As in TypeResolver: statics reset on every domain reload, so no unloaded assembly is ever asked.
#pragma warning disable UAC0005
            type = AppDomain.CurrentDomain.GetAssemblies()
#pragma warning restore UAC0005
                .Where(a => a.GetName().Name == asm)
                .Select(a => a.GetType(full, false))
                .FirstOrDefault(t => t != null);
            resolved[key] = type;
            return type;
        }

        // The types in name, "<assembly> <type>", that no compiled class is: the type itself and those among its generic
        // arguments.
        static IEnumerable<string> Unresolved(string name)
        {
            var found = new List<string>();
            name = Regex.Replace(name, @"\s+", " ");
            int open = name.IndexOf('[');
            int space = name.LastIndexOf(' ', open >= 0 ? open : name.Length - 1);
            if (space > 0)
            {
                AddUnresolved(name.Substring(space + 1), name.Substring(0, space), found);
            }
            return found;
        }

        static void AddUnresolved(string full, string asm, List<string> found)
        {
            int open = full.IndexOf('[');
            string parsedAsm, ns, cls;
            if (Parse(open >= 0 ? full.Substring(0, open) : full, out parsedAsm, out ns, out cls) && Resolve(asm, ns, cls) == null)
            {
                found.Add(Name(asm, ns, cls));
            }
            // [[<type>, <assembly>],[<type>, <assembly>]], an array's [] has nothing at the second level.
            int depth = 0;
            int start = 0;
            for (int i = open; i >= 0 && i < full.Length; i++)
            {
                if (full[i] == '[' && ++depth == 2)
                {
                    start = i + 1;
                }
                else if (full[i] == ']' && depth-- == 2)
                {
                    string argument = full.Substring(start, i - start);
                    int comma = argument.LastIndexOf(',');
                    if (comma > 0)
                    {
                        AddUnresolved(argument.Substring(0, comma), argument.Substring(comma + 1).Trim(), found);
                    }
                }
            }
        }

        // The types no compiled class is that the [SerializeReference] data in the file at path is saved under, text is
        // its YAML. A resave of the file deletes the data of those in lost and leaves the data of those in kept: Unity
        // drops what it cannot load from a prefab's own objects, not from overrides, scenes and other assets.
        // Unity confirms each type, as it also honours [MovedFrom]. Scenes would need opening, so theirs are as the
        // text has them. A prefab is only opened when its text names such a type.
        public static void Missing(string path, string text, RunLog log, out SortedSet<string> lost, out SortedSet<string> kept)
        {
            lost = new SortedSet<string>(StringComparer.Ordinal);
            kept = new SortedSet<string>(StringComparer.Ordinal);
            var entries = new List<Match>();
            var named = new SortedSet<string>(StringComparer.Ordinal);
            if (text.IndexOf("type: {class: ", StringComparison.Ordinal) >= 0)
            {
                foreach (Match m in Entry.Matches(text))
                {
                    // {class: , ns: , asm: } marks the null reference.
                    if (m.Groups["cls"].Length > 0 && AddTo(named, Name(m.Groups["asm"].Value, m.Groups["ns"].Value, m.Groups["cls"].Value)))
                    {
                        entries.Add(m);
                    }
                }
            }
            if (text.IndexOf("managedReferences[", StringComparison.Ordinal) >= 0)
            {
                foreach (Match m in Override.Matches(text))
                {
                    AddTo(named, m.Groups["type"].Value);
                }
            }
            if (named.Count == 0)
            {
                return;
            }
            if (AssetScan.HasExtension(path, ".unity"))
            {
                kept.UnionWith(named);
                return;
            }
            bool prefab = AssetScan.HasExtension(path, ".prefab");
            Application.LogCallback hook = (message, stack, type) =>
            {
                if (type != LogType.Log && !MissingTypeLogs.Any(l => message.StartsWith(l, StringComparison.Ordinal)))
                {
                    log.EngineWarning(message.Split('\n')[0].TrimEnd('\r'));
                }
            };
            Application.logMessageReceived += hook;
            try
            {
                using (RunDispatcher.MuteEngineLog())
                {
                    // Unity does not write a prefab whose base is gone, so a resave loses nothing there.
                    SortedSet<string> own = prefab && AssetDatabase.LoadMainAssetAtPath(path) is GameObject ? lost : kept;
                    foreach (Object o in AssetDatabase.LoadAllAssetsAtPath(path))
                    {
                        if (o is ScriptableObject)
                        {
                            AddMissing(o, own);
                            if (prefab)
                            {
                                AddMissingInPrefab(o, text, entries, own);
                            }
                        }
                    }
                    if (prefab)
                    {
                        AddMissingInContents(path, own, kept);
                    }
                }
            }
            catch (Exception e)
            {
                log.Warn("Unity could not load " + path + ", the [SerializeReference] types it names are not confirmed: " + e.Message);
                // Unconfirmed data of a prefab's own objects counts as lost, a resave must not find out.
                (prefab && entries.Count > 0 ? lost : kept).UnionWith(named);
            }
            finally
            {
                Application.logMessageReceived -= hook;
            }
        }

        static bool AddTo(SortedSet<string> names, string name)
        {
            List<string> unresolved = Unresolved(name).ToList();
            names.UnionWith(unresolved);
            return unresolved.Count > 0;
        }

        static void AddMissing(Object o, SortedSet<string> names)
        {
            if (SerializationUtility.HasManagedReferencesWithMissingTypes(o))
            {
                foreach (ManagedReferenceMissingType missing in SerializationUtility.GetManagedReferencesWithMissingTypes(o))
                {
                    AddTo(names, Name(missing.assemblyName, missing.namespaceName, missing.className));
                }
            }
        }

        // A ScriptableObject stored in a prefab. Its imported copy no longer knows of the data it could not load, so
        // the entries come from the file.
        static void AddMissingInPrefab(Object o, string text, List<Match> entries, SortedSet<string> names)
        {
            string guid;
            long id;
            if (entries.Count == 0 || !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(o, out guid, out id))
            {
                return;
            }
            Match document = Document.Matches(text).Cast<Match>().FirstOrDefault(d => d.Groups[1].Value == id.ToString());
            if (document == null)
            {
                return;
            }
            int end = text.IndexOf("\n--- ", document.Index, StringComparison.Ordinal);
            foreach (Match m in entries.Where(e => e.Index > document.Index && (end < 0 || e.Index < end)))
            {
                if (IsNull(o, m.Groups["rid"].Value))
                {
                    AddTo(names, Name(m.Groups["asm"].Value, m.Groups["ns"].Value, m.Groups["cls"].Value));
                }
            }
        }

        // The components of a prefab. Only the opened prefab tells, its import replaced the data with null.
        static void AddMissingInContents(string path, SortedSet<string> own, SortedSet<string> overridden)
        {
            GameObject root = PrefabUtility.LoadPrefabContents(path);
            try
            {
                var overrides = new Dictionary<GameObject, List<PropertyModification>>();
                foreach (MonoBehaviour c in root.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (c == null)
                    {
                        continue;
                    }
                    AddMissing(c, own);
                    GameObject instance = PrefabUtility.GetOutermostPrefabInstanceRoot(c);
                    if (instance == null)
                    {
                        continue;
                    }
                    List<PropertyModification> types;
                    if (!overrides.TryGetValue(instance, out types))
                    {
                        types = (PrefabUtility.GetPropertyModifications(instance) ?? new PropertyModification[0])
                            .Where(p => p.target != null && !string.IsNullOrEmpty(p.value) && OverridePath.IsMatch(p.propertyPath)).ToList();
                        overrides.Add(instance, types);
                    }
                    foreach (PropertyModification p in types)
                    {
                        if (IsNull(c, OverridePath.Match(p.propertyPath).Groups[1].Value) && ComesFrom(c, p.target))
                        {
                            AddTo(overridden, p.value);
                        }
                    }
                }
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
        }

        static bool IsNull(Object o, string rid)
        {
            long id;
            return long.TryParse(rid, out id) && ManagedReferenceUtility.GetManagedReference(o, id) == null;
        }

        static bool ComesFrom(Object o, Object source)
        {
            for (o = PrefabUtility.GetCorrespondingObjectFromSource(o); o != null; o = PrefabUtility.GetCorrespondingObjectFromSource(o))
            {
                if (o == source)
                {
                    return true;
                }
            }
            return false;
        }

        // Compiled types with the same class name, for a renamed or moved type. At most a few.
        public static List<string> Candidates(string cls)
        {
            string simple = cls.Substring(cls.LastIndexOf('/') + 1);
            var found = new List<string>();
#pragma warning disable UAC0005
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
#pragma warning restore UAC0005
            {
                if (a.IsDynamic)
                {
                    continue;
                }
                Type[] types;
                try
                {
                    types = a.GetTypes();
                }
                catch (System.Reflection.ReflectionTypeLoadException e)
                {
                    types = e.Types.Where(t => t != null).ToArray();
                }
                foreach (Type t in types)
                {
                    if (t.Name == simple && t.IsSerializable && !t.IsAbstract && !typeof(UnityEngine.Object).IsAssignableFrom(t))
                    {
                        string tAsm, tNs, tCls;
                        Split(t, out tAsm, out tNs, out tCls);
                        found.Add(Name(tAsm, tNs, tCls));
                        if (found.Count == 5)
                        {
                            return found;
                        }
                    }
                }
            }
            return found;
        }
    }
}
