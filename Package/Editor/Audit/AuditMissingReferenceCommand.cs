using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DotAsset
{
    // Finds references that point at nothing.
    //   R1  a GUID that no asset in the project has (the asset was deleted, or its .meta lost)
    //   R2  a script GUID that no script has, or an empty script reference on an object Unity cannot load: a Missing
    //       Script component or ScriptableObject. Also one whose script file is there without a class Unity can use, with
    //       "Script" and its own message. RemoveMissingScripts leaves it, its values are not lost
    //   R3  a reference that loads as nothing: a deleted or renamed sub-object inside an existing asset. Without
    //       -deep only parts of imported files (a mesh in a model, a sprite) are looked up. -deep loads every
    //       asset, which also finds parts of YAML assets, and repeats R1 hits
    //   R4  a prefab instance whose source prefab is missing (-deep)
    //   R5  [SerializeReference] data whose type no compiled class has, read as null until RenameSerializeReferenceType
    //       repoints it. Hits outside scenes are confirmed by Unity, which also honours [MovedFrom]
    //   R6  a curve of an animation clip whose path no object that plays the clip has (-deep), see ClipPaths
    //   R7  a UnityEvent call whose target has no such method, see EventCalls
    // The text pass reads YAML (Force Text) and loads, or opens, only the files where R2, R3, R5 or R7 needs Unity
    // to confirm what the text says, and each imported file that others name a part of. The -deep pass loads each
    // asset.
    // Fix spec: R2 entries grouped by GUID, for RemapScript or RemoveMissingScripts.
    // Usage: dotasset.py AuditMissingReference [Assets/Prefabs,...] --args "-scandir=Assets -deep"
    // Documentation~/Audit.md
    public sealed class AuditMissingReferenceCommand : DotAssetCommand
    {
        static readonly Regex Reference = new Regex(@"\{fileID:\s*(-?\d+),\s*guid:\s*([0-9a-f]{32}),\s*type:\s*(\d+)\}", RegexOptions.Compiled);
        static readonly Regex DocHeader = new Regex(@"^--- !u!(\d+) &(-?\d+)", RegexOptions.Compiled | RegexOptions.Multiline);

        public override string Summary
        {
            get { return "Missing assets, missing scripts, missing sub-objects and missing prefab sources"; }
        }

        public override IEnumerable<string> Arguments
        {
            get { return new[] { "scandir", "deep" }; }
        }

        public override ExitCode Execute(RunContext ctx)
        {
            var report = new AuditReport(ctx);
            report.Rule("R1", "reference to a GUID no asset has");
            report.Rule("R2", "Missing Script: script GUID no script has, an empty script reference on an object Unity cannot load, or a script file that is there without a class Unity can use");
            report.Rule("R3", "reference that loads as nothing: a deleted sub-object, or the R1 cases again when both passes run");
            report.Rule("R4", "prefab instance whose source prefab is missing");
            report.Rule("R5", "[SerializeReference] data whose type no compiled class has");
            report.Rule("R6", "animation curve whose path no object that plays the clip has");
            report.Rule("R7", "UnityEvent call to a method its target does not have");

            Func<string, bool> yaml = p => AssetScan.HasExtension(p, AssetScan.YamlExtensions);
            List<string> files = ctx.Assets.Count > 0 ? MissingScripts.Expand(ctx.Assets, yaml, ctx.Log) : AssetScan.All(AssetScan.Roots(ctx.Args), yaml);
            report.Checked = files.Count;
            var missingScripts = new Dictionary<string, List<string>>();
            var missingTypes = new Dictionary<string, List<string>>();
            var emptyScripts = new List<string>();
            var scanned = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
            // Per run: in the editor the class outlives the run, and assets come and go between runs.
            guidExists.Clear();
            parts.Clear();
            scripts = new UnusableScripts();
            intact.Clear();
            var lostParts = new List<string>();
            bool deep = ctx.Args.Has("deep");
            bool textPass = AssetScan.IsForceText();
            bool deepPass = deep || !textPass;
            // One count over both passes, "progress done/total" tells how far the run is.
            int total = files.Count * (textPass && deepPass ? 2 : 1);
            int before = textPass ? files.Count : 0;

            if (textPass)
            {
                for (int i = 0; i < files.Count; i++)
                {
                    if (i % 100 == 0)
                    {
                        ctx.Progress(i, total, files[i]);
                    }
                    TextPass(ctx, files[i], report, missingScripts, missingTypes, emptyScripts, scanned, lostParts);
                }
            }
            else
            {
                ctx.Log.Warn("Asset Serialization Mode is not Force Text, the GUID pass is skipped and -deep is on");
            }

            if (deepPass)
            {
                for (int i = 0; i < files.Count; i++)
                {
                    ctx.Progress(before + i, total, "deep: " + files[i]);
                    DeepPass(ctx, files[i], report);
                }
                new ClipPaths(ctx, report, () => ctx.Progress(total, total, "indexing references")).Check(files);
            }
            // -deep has loaded every file but the scenes.
            foreach (string file in lostParts)
            {
                if (file.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
                {
                    ComponentAudit.WithScene(ctx, file, roots => CheckReferences(SceneObjects(roots), file, report));
                }
                else if (!deep)
                {
                    CheckReferences(Load(file), file, report);
                }
            }

            if (missingTypes.Count > 0)
            {
                var groups = new JArray();
                foreach (var kv in missingTypes.OrderByDescending(kv => kv.Value.Count))
                {
                    string asm, ns, cls;
                    ManagedTypes.Parse(kv.Key, out asm, out ns, out cls);
                    groups.Add(new JObject
                    {
                        ["Type"] = kv.Key,
                        ["Files"] = new JArray(kv.Value.Distinct().OrderBy(f => f).Select(f => (object)f).ToArray()),
                        ["Candidates"] = new JArray(ManagedTypes.Candidates(cls).Select(c => (object)c).ToArray()),
                        ["RenameSerializeReferenceType"] = "-from=\"" + kv.Key + "\" -to=<the type that should be there> -apply",
                    });
                }
                report.Extra["MissingTypes"] = groups;
            }

            if (missingScripts.Count > 0)
            {
                var groups = new JArray();
                foreach (var kv in missingScripts.OrderByDescending(kv => kv.Value.Count))
                {
                    groups.Add(new JObject
                    {
                        ["Guid"] = kv.Key,
                        ["Files"] = new JArray(kv.Value.Distinct().OrderBy(f => f).Select(f => (object)f).ToArray()),
                        ["RemapScript"] = "-from=" + kv.Key + " -to=<the script that should be there> -apply",
                    });
                }
                report.Extra["MissingScripts"] = groups;
            }
            if (missingScripts.Count > 0 || emptyScripts.Count > 0)
            {
                var fixFiles = missingScripts.Values.SelectMany(v => v).Concat(emptyScripts).Distinct()
                    .Where(f => AssetScan.HasExtension(f, ".unity") || (AssetScan.HasExtension(f, ".prefab") && !intact.Contains(f)) || Removable(f)).OrderBy(f => f).Select(f => (object)f).ToArray();
                if (fixFiles.Length > 0)
                {
                    // Only main objects or controllers affected: nothing for RemoveMissingScripts, RemapScript is the fix.
                    report.FixSpec = new JObject
                    {
                        ["// note"] = "Prefabs and scenes with Missing Script components and .asset files with sub-objects whose script is missing, for RemoveMissingScripts. It cannot remove the main object of an .asset or anything from a controller, RemapScript their GUIDs (MissingScripts in the report).",
                        ["Files"] = new JArray(fixFiles),
                    };
                    report.FixRun = "RemoveMissingScripts";
                }
            }
            return report.Finish();
        }

        // Per run: the scripts looked at, and the files with a component whose script is there. RemoveMissingScripts leaves
        // such a prefab as it is, so it is not in the fix spec. In a scene it still removes the others.
        static UnusableScripts scripts = new UnusableScripts();
        static readonly HashSet<string> intact = new HashSet<string>();

        static bool Removable(string path)
        {
            if (!AssetScan.HasExtension(path, ".asset"))
            {
                return false;
            }
            List<MissingScripts.Entry> missing = MissingScripts.InAsset(path);
            return missing.Count > 0 && MissingScripts.NotRemovable(path, missing) == null;
        }

        static void TextPass(RunContext ctx, string path, AuditReport report, Dictionary<string, List<string>> missingScripts, Dictionary<string, List<string>> missingTypes,
            List<string> emptyScripts, HashSet<string> scanned, List<string> lostParts)
        {
            string text;
            try
            {
                text = File.ReadAllText(DotAssetPaths.Absolute(path));
            }
            catch (Exception e)
            {
                ctx.Log.Warn("cannot read " + path + ": " + e.Message);
                return;
            }
            if (!text.StartsWith("%YAML", StringComparison.Ordinal))
            {
                return;
            }
            var reported = new HashSet<string>();
            MissingTypes(ctx, path, text, report, missingTypes);
            Confirm(ctx, path, text, report, emptyScripts, scanned);
            var headers = DocHeader.Matches(text).Cast<Match>().ToList();
            foreach (Match m in Reference.Matches(text))
            {
                string guid = m.Groups[2].Value;
                if (guid.StartsWith("0000000000000000", StringComparison.Ordinal))
                {
                    // Built-in resources.
                    continue;
                }
                if (GuidExists(guid))
                {
                    // Type 3 is an imported file, or a prefab or a script.
                    if (m.Groups[3].Value == "3" && !lostParts.Contains(path) && !PartExists(guid, m.Groups[1].Value))
                    {
                        lostParts.Add(path);
                    }
                    continue;
                }
                int lineStart = text.LastIndexOf('\n', m.Index) + 1;
                string line = text.Substring(lineStart, m.Index - lineStart).Trim();
                bool isScript = line.StartsWith("m_Script:", StringComparison.Ordinal);
                string field = line.TrimEnd(':', ' ', '-');
                string doc = headers.LastOrDefault(h => h.Index < m.Index)?.Groups[2].Value;
                string key = guid + "|" + (isScript ? doc : field);
                if (!reported.Add(key))
                {
                    continue;
                }
                if (isScript)
                {
                    List<string> list;
                    if (!missingScripts.TryGetValue(guid, out list))
                    {
                        list = new List<string>();
                        missingScripts.Add(guid, list);
                    }
                    list.Add(path);
                    JObject issue = report.Add("R2", "Error", path, "Missing Script (GUID " + guid + ")");
                    issue["Guid"] = guid;
                    issue["LocalId"] = doc;
                }
                else
                {
                    JObject issue = report.Add("R1", "Error", path, (field.Length > 0 ? field : "a field") + " references GUID " + guid + ", which no asset has");
                    issue["Guid"] = guid;
                    issue["FileID"] = m.Groups[1].Value;
                    issue["Field"] = field;
                    issue["LocalId"] = doc;
                }
            }
        }

        // R2 for an empty script reference or a script Unity cannot use, and R7: the text only tells which files to ask Unity about.
        static void Confirm(RunContext ctx, string path, string text, AuditReport report, List<string> emptyScripts, HashSet<string> scanned)
        {
            var empty = MissingScripts.Entries(text).Where(e => e.Guid == null || scripts.Of(e) != null).ToList();
            bool calls = EventCalls.Suspicious(text);
            if (empty.Count == 0 && !calls)
            {
                return;
            }
            if (path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
            {
                ComponentAudit.WithScene(ctx, path, roots =>
                {
                    empty = MissingScripts.NotLoaded(roots, empty);
                    if (calls)
                    {
                        EventCalls.Check(path, roots.SelectMany(r => r.GetComponentsInChildren<MonoBehaviour>(true)), scanned, report);
                    }
                });
            }
            else
            {
                empty = MissingScripts.NotLoaded(path, empty);
                if (calls)
                {
                    Object[] objects;
                    using (RunDispatcher.MuteEngineLog())
                    {
                        objects = AssetDatabase.LoadAllAssetsAtPath(path);
                    }
                    EventCalls.Check(path, objects, scanned, report);
                }
            }
            foreach (MissingScripts.Entry entry in empty)
            {
                UnusableScripts.Cause cause = scripts.Of(entry);
                if (cause != null)
                {
                    JObject there = report.Add("R2", "Error", path, "Missing Script on " + entry.Label + ": " + cause.Text);
                    there["Guid"] = entry.Guid;
                    there["LocalId"] = entry.LocalId.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    if (cause.Script != null)
                    {
                        there["Script"] = cause.Script;
                    }
                    intact.Add(path);
                    continue;
                }
                JObject issue = report.Add("R2", "Error", path, "Missing Script (empty script reference) on " + entry.Label
                    + (entry.Class.Length > 0 ? ", its class was " + entry.Class : ", the file does not name its class"));
                issue["LocalId"] = entry.LocalId.ToString(System.Globalization.CultureInfo.InvariantCulture);
                issue["Class"] = entry.Class;
                emptyScripts.Add(path);
            }
        }

        static void MissingTypes(RunContext ctx, string path, string text, AuditReport report, Dictionary<string, List<string>> missingTypes)
        {
            SortedSet<string> lost, kept;
            ManagedTypes.Missing(path, text, ctx.Log, out lost, out kept);
            foreach (string name in lost.Union(kept).OrderBy(n => n, StringComparer.Ordinal))
            {
                List<string> list;
                if (!missingTypes.TryGetValue(name, out list))
                {
                    list = new List<string>();
                    missingTypes.Add(name, list);
                }
                list.Add(path);
                JObject issue = report.Add("R5", "Error", path, "[SerializeReference] data of type " + name + ", which no compiled class has, reads as null");
                issue["Type"] = name;
            }
        }

        // GUIDToAssetPath alone is not enough: in an open editor it keeps answering with the old path of an asset
        // deleted earlier in the session. The path must still hold an asset.
        static readonly Dictionary<string, bool> guidExists = new Dictionary<string, bool>();

        static bool GuidExists(string guid)
        {
            bool exists;
            if (!guidExists.TryGetValue(guid, out exists))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                exists = !string.IsNullOrEmpty(path) && AssetDatabase.GetMainAssetTypeAtPath(path) != null;
                guidExists[guid] = exists;
            }
            return exists;
        }

        // The local IDs of an imported file, per run.
        static readonly Dictionary<string, HashSet<long>> parts = new Dictionary<string, HashSet<long>>();

        // Whether the imported file with this GUID holds an object with this local ID. A YAML file is not looked
        // into, its parts are what -deep checks: a prefab variant's IDs are not in its text.
        static bool PartExists(string guid, string fileId)
        {
            long id;
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (!long.TryParse(fileId, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out id)
                // The handle of a model or prefab, and scripts, which R2 checks.
                || id == 100100000 || AssetScan.HasExtension(path, AssetScan.YamlExtensions)
                || AssetScan.HasExtension(path, ".cs", ".dll"))
            {
                return true;
            }
            // The main object of the plain kinds, without loading the file.
            Type main = AssetDatabase.GetMainAssetTypeAtPath(path);
            if ((id == 2800000 && main == typeof(Texture2D)) || (id == 8300000 && main == typeof(AudioClip))
                || (id == 4900000 && main == typeof(TextAsset)) || (id == 12800000 && main == typeof(Font)))
            {
                return true;
            }
            // The one sprite of a picture, its import settings tell.
            var picture = id == 21300000 ? AssetImporter.GetAtPath(path) as TextureImporter : null;
            if (picture != null && picture.textureType == TextureImporterType.Sprite && picture.spriteImportMode == SpriteImportMode.Single)
            {
                return true;
            }
            HashSet<long> ids;
            if (!parts.TryGetValue(guid, out ids))
            {
                ids = new HashSet<long>();
                foreach (Object o in Load(path))
                {
                    string owner;
                    long local;
                    if (o != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(o, out owner, out local))
                    {
                        ids.Add(local);
                    }
                }
                parts[guid] = ids;
            }
            return ids.Contains(id);
        }

        static Object[] Load(string path)
        {
            using (RunDispatcher.MuteEngineLog())
            {
                return AssetDatabase.LoadAllAssetsAtPath(path);
            }
        }

        static IEnumerable<Object> SceneObjects(GameObject[] roots)
        {
            foreach (GameObject root in roots)
            {
                foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
                {
                    yield return t.gameObject;
                    foreach (Component c in t.gameObject.GetComponents<Component>())
                    {
                        yield return c;
                    }
                }
            }
        }

        static void DeepPass(RunContext ctx, string path, AuditReport report)
        {
            if (path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
            {
                // Scenes need opening, the text pass covers their GUIDs and the parts of imported files they name.
                return;
            }
            Object[] objects = Load(path);
            foreach (Object o in objects)
            {
                var go = o as GameObject;
                if (go != null && PrefabUtility.IsAnyPrefabInstanceRoot(go) && PrefabUtility.IsPrefabAssetMissing(go))
                {
                    report.Add("R4", "Error", path, HierarchyPath.Of(go) + " is an instance of a prefab that no longer exists");
                }
            }
            CheckReferences(objects, path, report);
        }

        static void CheckReferences(IEnumerable<Object> objects, string path, AuditReport report)
        {
            foreach (Object o in objects)
            {
                if (o == null)
                {
                    continue;
                }
                var so = new SerializedObject(o);
                SerializedProperty it = so.GetIterator();
                while (it.Next(true))
                {
                    if (it.propertyType != SerializedPropertyType.ObjectReference)
                    {
                        continue;
                    }
                    if (ObjectRefs.IsMissing(it))
                    {
                        JObject issue = report.Add("R3", "Error", path, PropertyIO.Describe(o) + "." + it.propertyPath + " points at an object that is gone");
                        issue["Property"] = it.propertyPath;
                    }
                }
            }
        }
    }
}
