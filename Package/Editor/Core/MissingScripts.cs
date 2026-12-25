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
    // MonoBehaviour and ScriptableObject documents of a YAML file that Unity cannot load, for AuditMissingReference R2
    // and RemoveMissingScripts. The text only names the candidates, Unity decides: its own editor classes are saved with
    // an empty m_Script too and load by their class name.
    static class MissingScripts
    {
        public const string EmptyScript = "m_Script: {fileID: 0}";

        static readonly Regex Document = new Regex(@"^--- !u!114 &(-?\d+)[ \t]*\r?$", RegexOptions.Compiled | RegexOptions.Multiline);
        static readonly Regex Script = new Regex(@"^  m_Script: \{fileID: (-?\d+)(?:, guid: ([0-9a-f]{32}))?", RegexOptions.Compiled | RegexOptions.Multiline);
        static readonly Regex NameLine = new Regex(@"^  m_Name: *(.*?)\r?$", RegexOptions.Compiled | RegexOptions.Multiline);
        static readonly Regex ClassLine = new Regex(@"^  m_EditorClassIdentifier: *(.*?)\r?$", RegexOptions.Compiled | RegexOptions.Multiline);
        static readonly Regex GameObjectLine = new Regex(@"^  m_GameObject: \{fileID: (?!0\})(-?\d+)", RegexOptions.Compiled | RegexOptions.Multiline);
        static readonly Regex MainId = new Regex(@"^  mainObjectFileID: (-?\d+)", RegexOptions.Compiled | RegexOptions.Multiline);

        public sealed class Entry
        {
            public long LocalId;

            // Null when the script reference is empty.
            public string Guid;

            // The fileID of the script reference, which picks the class in an assembly.
            public long ScriptId;
            public string Name;

            // m_EditorClassIdentifier, the only trace of the class when the reference is empty. Often empty itself.
            public string Class;

            // False for a ScriptableObject.
            public bool OnGameObject;

            // The GameObject in the same file, 0 without one.
            public long GameObjectId;

            public string Label
            {
                get { return Name.Length > 0 ? Name : "object " + LocalId; }
            }
        }

        // The script objects the text holds. Stripped ones belong to another prefab and are left out.
        public static List<Entry> Entries(string text)
        {
            var entries = new List<Entry>();
            foreach (Match m in Document.Matches(text))
            {
                int end = text.IndexOf("\n--- ", m.Index + m.Length, StringComparison.Ordinal);
                string body = text.Substring(m.Index, (end < 0 ? text.Length : end + 1) - m.Index);
                Match script = Script.Match(body);
                if (!script.Success)
                {
                    continue;
                }
                Match owner = GameObjectLine.Match(body);
                entries.Add(new Entry
                {
                    LocalId = long.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture),
                    Guid = script.Groups[2].Success ? script.Groups[2].Value : null,
                    ScriptId = long.Parse(script.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture),
                    Name = NameLine.Match(body).Groups[1].Value,
                    Class = ClassLine.Match(body).Groups[1].Value,
                    OnGameObject = owner.Success,
                    GameObjectId = owner.Success ? long.Parse(owner.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 0,
                });
            }
            return entries;
        }

        // The document of the object with this id as the text has it, or null.
        public static string Body(string text, long id)
        {
            string header = "--- !u!114 &" + id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            int at = text.IndexOf(header, StringComparison.Ordinal);
            // 12 also starts the header of 123, the id has to end there.
            while (at >= 0 && at + header.Length < text.Length && char.IsDigit(text[at + header.Length]))
            {
                at = text.IndexOf(header, at + header.Length, StringComparison.Ordinal);
            }
            if (at < 0)
            {
                return null;
            }
            int end = text.IndexOf("\n--- ", at, StringComparison.Ordinal);
            return text.Substring(at, (end < 0 ? text.Length : end) - at).TrimEnd();
        }

        // The entries Unity loads as nothing from a prefab, .asset or other non-scene file.
        public static List<Entry> NotLoaded(string path, List<Entry> entries)
        {
            if (entries.Count == 0)
            {
                return entries;
            }
            var loaded = new HashSet<long>();
            using (RunDispatcher.MuteEngineLog())
            {
                foreach (Object o in AssetDatabase.LoadAllAssetsAtPath(path))
                {
                    string guid;
                    long id;
                    if (o != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(o, out guid, out id))
                    {
                        loaded.Add(id);
                    }
                }
            }
            return entries.Where(e => !loaded.Contains(e.LocalId)).ToList();
        }

        // The components of go that do not load. Unity's own count leaves out those whose script is there with a class that
        // is no component.
        public static int Count(GameObject go)
        {
            return go.GetComponents<Component>().Count(c => c == null);
        }

        // The same for the components of an open scene. Objects a scene holds without a GameObject cannot be asked for,
        // so they are never listed.
        public static List<Entry> NotLoaded(GameObject[] roots, List<Entry> entries)
        {
            var loaded = new HashSet<long>();
            int missing = 0;
            foreach (GameObject go in roots.SelectMany(HierarchyPath.DepthFirst))
            {
                missing += Count(go);
                foreach (MonoBehaviour c in go.GetComponents<MonoBehaviour>())
                {
                    if (c != null)
                    {
                        loaded.Add(unchecked((long)GlobalObjectId.GetGlobalObjectIdSlow(c).targetObjectId));
                    }
                }
            }
            return missing == 0 ? new List<Entry>() : entries.Where(e => e.OnGameObject && !loaded.Contains(e.LocalId)).ToList();
        }

        // The objects with a missing script in a text .asset file. Empty for a file that is not YAML.
        public static List<Entry> InAsset(string path)
        {
            string text = File.ReadAllText(DotAssetPaths.Absolute(path));
            return text.StartsWith("%YAML", StringComparison.Ordinal) ? NotLoaded(path, Entries(text)) : new List<Entry>();
        }

        // AssetScan.Expand, but an .asset whose main object has a missing script is kept: Unity knows no type for it, so
        // it would read as a file that is not imported.
        public static List<string> Expand(IEnumerable<string> assetsOrFolders, Func<string, bool> filter, RunLog log)
        {
            var given = assetsOrFolders.Select(a => DotAssetPaths.Normalize(a).TrimEnd('/')).ToList();
            var headless = given.Where(a => AssetScan.HasExtension(a, ".asset") && AssetDatabase.GetMainAssetTypeAtPath(a) == null
                && !string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(a, AssetPathToGUIDOptions.OnlyExistingAssets))
                && File.Exists(DotAssetPaths.Absolute(a)) && MayMiss(a)).ToList();
            return AssetScan.Expand(given.Except(headless), filter, log).Concat(headless).Distinct().ToList();
        }

        // A file nothing can read now is kept as well, the caller reads it again and says so for that file alone.
        static bool MayMiss(string path)
        {
            try
            {
                return InAsset(path).Count > 0;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return true;
            }
        }

        // Why RemoveMissingScripts leaves these objects of a .asset file alone, or null when it can remove them.
        public static string NotRemovable(string path, List<Entry> missing)
        {
            string meta = DotAssetPaths.Absolute(path) + ".meta";
            Match main = File.Exists(meta) ? MainId.Match(File.ReadAllText(meta)) : Match.Empty;
            string mainId = main.Success && main.Groups[1].Value != "0" ? main.Groups[1].Value : "11400000";
            if (missing.Any(e => e.LocalId.ToString(System.Globalization.CultureInfo.InvariantCulture) == mainId))
            {
                return "the missing script is the main object's, removing it would leave no asset. RemapScript its GUID, or delete the file";
            }
            var scripts = new UnusableScripts();
            foreach (Entry e in missing.Where(e => e.Guid != null))
            {
                string script = AssetDatabase.GUIDToAssetPath(e.Guid);
                if (!string.IsNullOrEmpty(script) && AssetDatabase.GetMainAssetTypeAtPath(script) != null)
                {
                    UnusableScripts.Cause cause = scripts.Of(e);
                    return "the script of " + e.Label + " is still there (" + script + "), but Unity finds no class for it. Fix the script, its data is intact"
                        + (cause == null ? string.Empty : ": " + cause.Text);
                }
            }
#if UNITY_6000_0_OR_NEWER
            return null;
#else
            return "Unity " + Application.unityVersion + " cannot remove objects with a missing script from an .asset file, that needs Unity 6";
#endif
        }

        // Removes every sub-object with a missing script, in memory only, and returns how many.
        public static int Remove(string path)
        {
#if UNITY_6000_0_OR_NEWER
            return AssetDatabase.RemoveScriptableObjectsWithMissingScript(path);
#else
            throw new NotSupportedException("needs Unity 6");
#endif
        }
    }
}
