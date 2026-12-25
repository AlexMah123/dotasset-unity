using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DotAsset
{
    // Unity shows a component as Missing Script when no asset has the GUID of its script, and also when the script file
    // is there but Unity knows no usable class in it. The second kind has lost nothing and must not be removed. This
    // tells the two apart and says what to do. One instance per run: scripts come and go between runs.
    internal sealed class UnusableScripts
    {
        // What stops Unity from using a script reference that does point at an asset.
        public sealed class Cause
        {
            // The script file, null when the reference names an asset that is no script.
            public string Script;
            public string Text;
        }

        sealed class Seen
        {
            public int Count;
            public readonly List<string> Files = new List<string>();
        }

        sealed class YamlFile
        {
            public string Text = string.Empty;
            public List<MissingScripts.Entry> Entries = new List<MissingScripts.Entry>();
        }

        const string Reimport = "The component and its values are intact, do not remove it. Reimport the script: Reimport in the menu of the file in the "
            + "Project window, or without a window close Unity (--quit), delete everything in Library but Library/DotAsset and run again";

        static readonly Regex Stripped = new Regex(@"^--- !u!1 &(-?\d+) stripped\r?\nGameObject:\r?\n  m_CorrespondingSourceObject: \{fileID: (-?\d+),[^\n]*\n"
            + @"  m_PrefabInstance: \{fileID: (-?\d+)\}", RegexOptions.Compiled | RegexOptions.Multiline);
        static readonly Regex ComponentLine = new Regex(@"^  - component: \{fileID: (-?\d+)\}", RegexOptions.Compiled | RegexOptions.Multiline);
        static readonly Regex Comments = new Regex(@"//[^\n]*|/\*.*?\*/", RegexOptions.Compiled | RegexOptions.Singleline);

        readonly Dictionary<string, KeyValuePair<bool, Cause>> scripts = new Dictionary<string, KeyValuePair<bool, Cause>>();
        readonly Dictionary<string, YamlFile> files = new Dictionary<string, YamlFile>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Seen> noted = new Dictionary<string, Seen>();

        // Null when Unity can use the script, when no asset has its GUID, and for an empty reference.
        public Cause Of(MissingScripts.Entry entry)
        {
            Cause cause;
            Usable(entry, out cause);
            return cause;
        }

        bool Usable(MissingScripts.Entry entry, out Cause cause)
        {
            cause = null;
            if (entry.Guid == null)
            {
                return false;
            }
            string key = entry.Guid + "|" + entry.ScriptId + "|" + entry.OnGameObject;
            KeyValuePair<bool, Cause> known;
            if (!scripts.TryGetValue(key, out known))
            {
                known = new KeyValuePair<bool, Cause>(Find(entry, out cause), cause);
                scripts.Add(key, known);
            }
            cause = known.Value;
            return known.Key;
        }

        static bool Find(MissingScripts.Entry entry, out Cause cause)
        {
            cause = null;
            string path = AssetDatabase.GUIDToAssetPath(entry.Guid);
            if (string.IsNullOrEmpty(path) || AssetDatabase.GetMainAssetTypeAtPath(path) == null)
            {
                return false;
            }
            Type needed = entry.OnGameObject ? typeof(MonoBehaviour) : typeof(ScriptableObject);
            if (AssetScan.HasExtension(path, ".dll"))
            {
                MonoScript inside = AssetDatabase.LoadAllAssetsAtPath(path).OfType<MonoScript>().FirstOrDefault(s => LocalId(s) == entry.ScriptId);
                if (inside != null && Fits(inside.GetClass(), needed))
                {
                    return true;
                }
                cause = new Cause { Script = path, Text = "the script file " + path + " is there, but Unity finds no such " + needed.Name + " in it. Bring back the version of the assembly that has the class" };
                return false;
            }
            var script = AssetDatabase.LoadAssetAtPath<MonoScript>(path);
            if (script == null)
            {
                cause = new Cause { Text = "the script reference names " + path + ", which is no script. Point it at the right one with RemapScript" };
                return false;
            }
            string text = Why(path, script.text, script.GetClass(), needed, CompileErrors.Hint);
            cause = text == null ? null : new Cause { Script = path, Text = text };
            return text == null;
        }

        static long LocalId(Object o)
        {
            string guid;
            long id;
            return AssetDatabase.TryGetGUIDAndLocalFileIdentifier(o, out guid, out id) ? id : 0;
        }

        static bool Fits(Type type, Type needed)
        {
            return type != null && needed.IsAssignableFrom(type) && !type.IsAbstract && !type.IsGenericTypeDefinition;
        }

        // What is wrong with the script at path, or null. found is the class Unity knows for it, notCompiling the compile
        // error when there is one.
        internal static string Why(string path, string source, Type found, Type needed, string notCompiling)
        {
            if (Fits(found, needed))
            {
                return null;
            }
            string there = "the script file " + path + " is there, but ";
            string name = Path.GetFileNameWithoutExtension(path);
            if (notCompiling != null)
            {
                return there + notCompiling + ". Fix that first, the component and its values are intact";
            }
            if (!Regex.IsMatch(Comments.Replace(source ?? string.Empty, " "), @"\bclass\s+" + Regex.Escape(name) + @"\b"))
            {
                return there + "it has no class " + name + ". Give the class and the file the same name, a " + needed.Name
                    + ". Rename the file with its .meta. The component and its values are intact";
            }
            if (found != null)
            {
                return there + "its class " + found.Name + " is no " + needed.Name + " Unity can create. Fix the class, or point the reference at another one with RemapScript";
            }
            return there + "Unity does not know its class " + name + ". Either the class is left out of the editor's build (an #if, the platforms of its .asmdef), "
                + "or the Library does not fit the sources. " + Reimport;
        }

        // The causes of the Missing Script components of go, in their order, with null for one that is really gone. Empty
        // when the file does not tell which is which, as after an unsaved change.
        public List<Cause> On(GameObject go)
        {
            int missing = MissingScripts.Count(go);
            var causes = missing == 0 ? new List<Cause>() : In(go);
            return causes.Count == missing ? causes : new List<Cause>();
        }

        // Why the Missing Script components of go have to stay, or null when all of them are really gone. Unity removes
        // them all at once, and takes one whose assembly lacks the class for gone too. go can be new, or changed since file
        // was read: then one intact script in the file or in a prefab it is made of is enough.
        public Cause Intact(GameObject go, string file)
        {
            if (MissingScripts.Count(go) == 0)
            {
                return null;
            }
            List<Cause> causes = On(go);
            return (causes.Count > 0 ? causes : InFile(new[] { file })).FirstOrDefault(c => c != null);
        }

        // The warning for one that stays, the same in every run.
        public static string Left(GameObject go, string file, Cause cause)
        {
            return file + ": " + HierarchyPath.Of(go) + " has " + MissingScripts.Count(go) + " missing script(s), left as they are, " + cause.Text;
        }

        List<Cause> In(GameObject go)
        {
            var causes = new List<Cause>();
            GameObject source = PrefabUtility.GetCorrespondingObjectFromSource(go);
            if (source != null)
            {
                // What an instance adds comes after what its prefab has.
                causes.AddRange(In(source));
            }
            string path;
            long id;
            if (EditorUtility.IsPersistent(go))
            {
                path = AssetDatabase.GetAssetPath(go);
                id = LocalId(go);
            }
            else
            {
                // The contents of a prefab too, their scene has the path of the prefab.
                path = go.scene.path;
                GlobalObjectId global = GlobalObjectId.GetGlobalObjectIdSlow(go);
                id = unchecked((long)global.targetObjectId);
                if (global.targetPrefabId != 0)
                {
                    id = StrippedId(Read(path).Text, id, unchecked((long)global.targetPrefabId));
                }
            }
            YamlFile file = Read(path);
            List<MissingScripts.Entry> own = id == 0 ? new List<MissingScripts.Entry>() : file.Entries.Where(e => e.GameObjectId == id).ToList();
            if (own.Count > 1)
            {
                var order = ComponentLine.Matches(MissingScripts.Body(file.Text, id) ?? string.Empty).Cast<Match>()
                    .Select(m => long.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)).ToList();
                own = own.OrderBy(e => order.IndexOf(e.LocalId)).ToList();
            }
            foreach (MissingScripts.Entry entry in own)
            {
                Cause cause;
                if (!Usable(entry, out cause))
                {
                    causes.Add(cause);
                }
            }
            return causes;
        }

        // The id a file uses for an object of a prefab instance, 0 when it does not mention the object.
        static long StrippedId(string text, long source, long instance)
        {
            string wanted = source.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string holder = instance.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Match match = Stripped.Matches(text).Cast<Match>().FirstOrDefault(m => m.Groups[2].Value == wanted && m.Groups[3].Value == holder);
            return match == null ? 0 : long.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        }

        YamlFile Read(string path)
        {
            YamlFile file;
            if (!files.TryGetValue(path ?? string.Empty, out file))
            {
                file = new YamlFile();
                try
                {
                    if (AssetScan.HasExtension(path ?? string.Empty, AssetScan.YamlExtensions))
                    {
                        string text = File.ReadAllText(DotAssetPaths.Absolute(path));
                        if (text.StartsWith("%YAML", StringComparison.Ordinal))
                        {
                            file.Text = text;
                            file.Entries = MissingScripts.Entries(text);
                        }
                    }
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    // Nothing can be told about it then.
                }
                files.Add(path ?? string.Empty, file);
            }
            return file;
        }

        // Counts a component of an export, for the one warning per script that Warn logs.
        public void Note(Cause cause, string file)
        {
            if (cause == null)
            {
                return;
            }
            Seen seen;
            if (!noted.TryGetValue(cause.Text, out seen))
            {
                seen = new Seen();
                noted.Add(cause.Text, seen);
            }
            seen.Count++;
            if (!seen.Files.Contains(file))
            {
                seen.Files.Add(file);
            }
        }

        public void Warn(RunLog log)
        {
            foreach (KeyValuePair<string, Seen> n in noted)
            {
                log.Warn(n.Value.Count + (n.Value.Count == 1 ? " component reads" : " components read") + " as (Missing Script) in " + UrpSave.Names(n.Value.Files) + ": " + n.Key);
            }
            noted.Clear();
        }

        // What Unity says of a file it cannot load or save because of such a script.
        static readonly string[] ScriptErrors = { "missing script", "ExtensionOfNativeClass", "that contains the script" };

        internal static bool IsScriptError(string message)
        {
            return message != null && ScriptErrors.Any(s => message.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        // error, with the reason added when a script of the prefab or scene at path explains it.
        public static string Explain(string error, string path)
        {
            return Explain(error, new[] { path });
        }

        // The same for a hierarchy that is no asset yet: the prefabs in it bring the scripts.
        public static string Explain(string error, GameObject root)
        {
            return Explain(error, HierarchyPath.DepthFirst(root).Select(PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot));
        }

        static string Explain(string error, IEnumerable<string> paths)
        {
            if (error == null || !(IsScriptError(error)
                || (error.StartsWith("Unity refused to save ", StringComparison.Ordinal) && error.IndexOf(".prefab", StringComparison.OrdinalIgnoreCase) >= 0)))
            {
                return error;
            }
            string why = InFiles(paths);
            return why == null ? error : error.TrimEnd('.') + ". " + why;
        }

        List<Cause> InFile(IEnumerable<string> paths)
        {
            string[] given = paths.Where(p => !string.IsNullOrEmpty(p)).Distinct().ToArray();
            var all = given.Concat(AssetDatabase.GetDependencies(given, true).Where(p => AssetScan.HasExtension(p, ".prefab"))).Distinct();
            return all.SelectMany(p => Read(p).Entries).Where(e => e.OnGameObject).Select(Of).Where(c => c != null).ToList();
        }

        // What is wrong with the scripts of the components in these files and the prefabs they are made of, or null.
        public static string InFiles(IEnumerable<string> paths)
        {
            List<string> texts = new UnusableScripts().InFile(paths).Select(c => c.Text).Distinct().ToList();
            return texts.Count == 0 ? null : char.ToUpperInvariant(texts[0][0]) + texts[0].Substring(1)
                + (texts.Count > 1 ? ". " + (texts.Count - 1) + " more script(s) like it, an export names them" : string.Empty);
        }
    }
}
