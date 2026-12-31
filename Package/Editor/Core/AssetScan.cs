using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace DotAsset
{
    // Finding assets, and the reverse dependency index Unity does not keep.
    public static class AssetScan
    {
        public static readonly string[] YamlExtensions =
        {
            ".prefab", ".unity", ".asset", ".mat", ".controller", ".overrideController", ".anim", ".playable",
            ".mask", ".physicMaterial", ".physicsMaterial2D", ".lighting", ".renderTexture", ".spriteatlas",
            ".flare", ".guiskin", ".fontsettings", ".signal", ".terrainlayer", ".brush", ".mixer",
        };

        // -scandir=Assets/A,Assets/B, default Assets
        public static List<string> Roots(RunArgs args)
        {
            var roots = args.GetList("scandir").Select(r => DotAssetPaths.Normalize(r).TrimEnd('/')).ToList();
            if (roots.Count == 0)
            {
                roots.Add("Assets");
            }
            return roots;
        }

        // "Packages/<name>" of every embedded or local package. Their assets are the project's own work and can use an
        // asset under Assets/, a package from the registry, git or a tarball is left out.
        public static List<string> WritablePackages()
        {
            var roots = new HashSet<string>(StringComparer.Ordinal);
            foreach (string path in AssetDatabase.GetAllAssetPaths())
            {
                if (!path.StartsWith("Packages/", StringComparison.Ordinal))
                {
                    continue;
                }
                int slash = path.IndexOf('/', "Packages/".Length);
                roots.Add(slash < 0 ? path : path.Substring(0, slash));
            }
            return roots.Where(r =>
            {
                var info = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(r);
                return info != null && (info.source == UnityEditor.PackageManager.PackageSource.Embedded
                    || info.source == UnityEditor.PackageManager.PackageSource.Local);
            }).OrderBy(r => r, StringComparer.Ordinal).ToList();
        }

        public static bool Under(string path, IEnumerable<string> roots)
        {
            foreach (string root in roots)
            {
                if (path.Equals(root, StringComparison.OrdinalIgnoreCase) || path.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        // Every asset file under the roots, folders excluded.
        public static List<string> All(IEnumerable<string> roots, Func<string, bool> filter = null)
        {
            var list = roots.ToList();
            return AssetDatabase.GetAllAssetPaths()
                .Where(p => Under(p, list) && !AssetDatabase.IsValidFolder(p) && (filter == null || filter(p)))
                .OrderBy(p => p, StringComparer.Ordinal)
                .ToList();
        }

        // The files under the roots nothing can read now, another program holds them. Unity then knows no dependencies of
        // theirs, so an index from Referencers misses what they use.
        internal static List<string> Unreadable(IEnumerable<string> roots)
        {
            var wait = new DotAssetPaths.HeldWait();
            return All(roots, p =>
            {
                string abs = DotAssetPaths.Absolute(p);
                try
                {
                    DotAssetPaths.RetryWhileHeld(() =>
                    {
                        using (new FileStream(abs, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                        {
                        }
                    }, null, wait);
                    return false;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    // A path Unity still lists but nobody has on disk uses nothing.
                    return File.Exists(abs);
                }
            });
        }

        // Why a file rewritten on disk would be undone by the editor, or null. A loaded scene, a prefab in Prefab Mode
        // or an asset with unsaved changes keeps its old copy in memory and writes it back on its next save. A --serve
        // host holds such copies too: a scene from --open-scene stays loaded, the scenes a run opens itself are closed.
        public static string OpenInEditor(string path)
        {
            if (path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
            {
                Scene scene = SceneManager.GetSceneByPath(path);
                if (!scene.IsValid() || !scene.isLoaded)
                {
                    return null;
                }
                return Application.isBatchMode
                    ? "the scene is open in the --serve host. Open another one with --open-scene, or close the host with --quit, then run it again"
                    : "the scene is open in the editor, close it first";
            }
            PrefabStage stage = PrefabStageUtility.GetCurrentPrefabStage();
            if (stage != null && stage.assetPath == path)
            {
                return "the prefab is open in Prefab Mode, close it first";
            }
            // Not loaded just to be checked, as in OpenWork: an OnValidate that marks its object dirty would refuse the file.
            if (!AssetDatabase.IsMainAssetAtPathLoaded(path))
            {
                return null;
            }
            foreach (Object o in AssetDatabase.LoadAllAssetsAtPath(path))
            {
                if (o != null && EditorUtility.IsDirty(o))
                {
                    return "it has unsaved changes in the editor, save or discard them first";
                }
            }
            return null;
        }

        public static bool HasExtension(string path, params string[] extensions)
        {
            string ext = Path.GetExtension(path);
            return extensions.Any(e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase));
        }

        internal const string RefreshHow = "Rerun dotasset.py with --refresh always, or run unity recompile before unity command dotasset run";
        const string RefreshHint = "Unity has not imported it. " + RefreshHow;

        // The error for a path Unity has no asset at, with the reason when the file is there.
        public static string Missing(string path)
        {
            return "no asset at " + path + Waiting(path) + SeveralPaths(path);
        }

        static readonly Regex JoinedPaths = new Regex(@"[;|]|\s(Assets|Packages)/");

        // What such an error adds when the text reads like several paths, an AssetList is split at commas only.
        internal static string SeveralPaths(string path)
        {
            return !string.IsNullOrEmpty(path) && JoinedPaths.IsMatch(path) ? ". Several paths are separated by a comma, not by ';', '|' or a space" : string.Empty;
        }

        // What an error adds when it finds nothing at path, but the file is there. Empty when it is not.
        internal static string Waiting(string path)
        {
            return !string.IsNullOrEmpty(path) && WaitsForImport(path) ? ", the file is on disk but " + RefreshHint : string.Empty;
        }

        // On disk, unknown to Unity, and a file a refresh would import. Unity never imports hidden files, backups
        // ("name~"), .tmp and .meta files.
        static bool WaitsForImport(string path)
        {
            path = DotAssetPaths.Normalize(path);
            // .NET Framework throws for these when asked for the extension.
            return path.IndexOfAny(Path.GetInvalidPathChars()) < 0
                && (path.StartsWith("Assets/", StringComparison.Ordinal) || path.StartsWith("Packages/", StringComparison.Ordinal))
                && !path.Split('/').Any(p => p.StartsWith(".", StringComparison.Ordinal) || p.EndsWith("~", StringComparison.Ordinal))
                && !HasExtension(path, ".tmp", ".meta")
                && CreateAssetCommand.OnDiskNotImported(path);
        }

        // Why the type is not there: a script of its name waits for its import. Null when none does.
        public static string ScriptNotImported(string typeName)
        {
            string path = typeName;
            if (!typeName.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                if (!typeName.All(c => char.IsLetterOrDigit(c) || c == '_'))
                {
                    return null;
                }
                try
                {
                    path = Directory.GetFiles(DotAssetPaths.Absolute("Assets"), typeName + ".cs", SearchOption.AllDirectories)
                        .Select(DotAssetPaths.ToProjectRelative).FirstOrDefault(WaitsForImport);
                }
                catch (Exception)
                {
                    // A folder that cannot be read, only the hint is lost.
                    return null;
                }
            }
            return path != null && WaitsForImport(path) ? path + " is on disk but " + RefreshHint : null;
        }

        // Entry assets as given, folders expanded to the assets beneath them that pass the filter.
        public static List<string> Expand(IEnumerable<string> assetsOrFolders, Func<string, bool> filter, RunLog log)
        {
            var result = new List<string>();
            foreach (string raw in assetsOrFolders)
            {
                string path = DotAssetPaths.Normalize(raw).TrimEnd('/');
                if (AssetDatabase.IsValidFolder(path))
                {
                    result.AddRange(All(new[] { path }, filter));
                    continue;
                }
                if (AssetDatabase.GetMainAssetTypeAtPath(path) == null)
                {
                    log.Error(Missing(path));
                    continue;
                }
                result.Add(path);
            }
            return result.Distinct().ToList();
        }

        // dependency path -> assets under the roots that reference it directly
        public static Dictionary<string, List<string>> Referencers(IEnumerable<string> roots, RunContext ctx)
        {
            return Referencers(roots, ctx, null);
        }

        // A run that counts its own progress gives step, called in place of the count of the indexing.
        internal static Dictionary<string, List<string>> Referencers(IEnumerable<string> roots, RunContext ctx, Action step)
        {
            var map = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            List<string> candidates = All(roots);
            for (int i = 0; i < candidates.Count; i++)
            {
                if (i % 200 == 0)
                {
                    if (step != null)
                    {
                        step();
                    }
                    else
                    {
                        ctx.Progress(i, candidates.Count, "indexing references");
                    }
                }
                string path = candidates[i];
                foreach (string dep in AssetDatabase.GetDependencies(path, false))
                {
                    if (dep == path)
                    {
                        continue;
                    }
                    List<string> list;
                    if (!map.TryGetValue(dep, out list))
                    {
                        list = new List<string>();
                        map.Add(dep, list);
                    }
                    list.Add(path);
                }
            }
            return map;
        }

        public static List<string> ReferencersOf(Dictionary<string, List<string>> index, string path)
        {
            List<string> list;
            return index.TryGetValue(path, out list) ? list : new List<string>();
        }

        // Importers of Unity's own formats (.mat, .prefab, .asset, scripts). They hold no import settings worth
        // reading or writing, so folder expansion for importer runs skips them.
        static readonly HashSet<string> NativeImporters = new HashSet<string>
        {
            "NativeFormatImporter", "PrefabImporter", "DefaultImporter", "MonoImporter", "AssemblyDefinitionImporter",
            "AssemblyDefinitionReferenceImporter", "PackageManifestImporter", "TextScriptImporter",
        };

        public static bool HasSourceImporter(string path)
        {
            AssetImporter importer = AssetImporter.GetAtPath(path);
            return importer != null && !NativeImporters.Contains(importer.GetType().Name);
        }

        // True for a file a ScriptedImporter reads (.uss, .uxml, .shadergraph, .shadersubgraph, .vfx). Its loaded
        // objects are the import result, saving them writes nothing back.
        public static bool IsImportedText(string path)
        {
            return AssetImporter.GetAtPath(path) is ScriptedImporter;
        }

        // The prefab a Missing Script in the prefab at path belongs to: path itself, or the base or nested prefab it is
        // inherited from. Null when it has none, or path is no prefab.
        public static string MissingScriptHolder(string path)
        {
            if (!HasExtension(path, ".prefab"))
            {
                return null;
            }
            string inherited = null;
            // Loading one logs a warning per missing script, which says nothing about the run.
            using (RunDispatcher.MuteEngineLog())
            {
                var root = AssetDatabase.LoadMainAssetAtPath(path) as GameObject;
                if (root == null)
                {
                    return null;
                }
                foreach (GameObject go in HierarchyPath.DepthFirst(root))
                {
                    GameObject holder = go;
                    int missing = MissingScripts.Count(go);
                    if (missing == 0)
                    {
                        continue;
                    }
                    GameObject source = PrefabUtility.GetCorrespondingObjectFromSource(holder);
                    while (source != null && MissingScripts.Count(source) >= missing)
                    {
                        holder = source;
                        source = PrefabUtility.GetCorrespondingObjectFromSource(holder);
                    }
                    if (holder == go)
                    {
                        return path;
                    }
                    inherited = inherited ?? AssetDatabase.GetAssetPath(holder);
                }
            }
            return inherited;
        }

        // Whether a message Unity logged names this path, and not a longer one that contains it (A.mat in A.mat.asset).
        internal static bool Names(string message, string path)
        {
            for (int at = message.IndexOf(path, StringComparison.OrdinalIgnoreCase); at >= 0; at = message.IndexOf(path, at + 1, StringComparison.OrdinalIgnoreCase))
            {
                int end = at + path.Length;
                bool starts = at == 0 || !PartOfName(message[at - 1]);
                // A dot goes on with the name only when a letter follows, otherwise it ends the sentence.
                bool ends = end == message.Length || !(PartOfName(message[end]) || message[end] == '/'
                    || (message[end] == '.' && end + 1 < message.Length && PartOfName(message[end + 1])));
                if (starts && ends)
                {
                    return true;
                }
            }
            return false;
        }

        static bool PartOfName(char c)
        {
            return char.IsLetterOrDigit(c) || c == '_' || c == '-';
        }

        public static bool IsForceText()
        {
            return EditorSettings.serializationMode == SerializationMode.ForceText;
        }
    }

    public static class Spec
    {
        // -spec=<path>, absolute or relative to the project root
        public static bool Load(RunContext ctx, out JObject spec)
        {
            spec = null;
            string path = ctx.Args.Get("spec");
            if (string.IsNullOrEmpty(path))
            {
                ctx.Log.Error(ctx.RunName + " needs -spec=<path to a JSON spec>, see Documentation~/" + ctx.Group + ".md in the DotAsset package");
                return false;
            }
            string error;
            if (!Json.TryReadFile(DotAssetPaths.Absolute(path), out spec, out error))
            {
                ctx.Log.Error(error);
                return false;
            }
            return true;
        }

        // The spec's one top-level array, the targets of a spec-driven run. Null after logging why. With settings its
        // paths are those of settings files, see SafePaths.
        public static JArray LoadTargets(RunContext ctx, string key = "Targets", bool settings = false)
        {
            JObject spec;
            return Load(ctx, out spec) ? Targets(ctx, spec, key, settings) : null;
        }

        public static JArray Targets(RunContext ctx, JObject spec, string key = "Targets", bool settings = false)
        {
            string strays = Json.UnknownKeys(spec, key);
            if (strays != null)
            {
                ctx.Log.Error("spec: " + strays);
                return null;
            }
            var targets = Json.Get(spec, key) as JArray;
            if (targets == null || targets.Count == 0)
            {
                ctx.Log.Error("the spec has no \"" + key + "\" array");
                return null;
            }
            for (int i = 0; i < targets.Count; i++)
            {
                foreach (string pathKey in PathKeys)
                {
                    JToken value = Json.Get(targets[i], pathKey);
                    IEnumerable<JToken> values = value as JArray ?? (IEnumerable<JToken>)new[] { value };
                    var paths = values.Where(v => v != null && v.Type == JTokenType.String).Select(v => (string)v);
                    if (!SafePaths(ctx, key + "[" + i + "]." + pathKey, paths, settings))
                    {
                        return null;
                    }
                }
            }
            return targets;
        }

        // Target keys that hold an asset path, in any spec run.
        static readonly string[] PathKeys = { "AssetPath", "AssetPaths", "Path", "From", "To" };

        // Paths a run will read or write, checked while its arguments are read so the dry run refuses a "." or ".."
        // segment or a wrong-case root with exit 2 too. Without it the journal finds the path only at -apply. A writing
        // run is refused a path under ProjectSettings/ as well, and with settings every path that is not under it. False
        // after logging the first bad one.
        public static bool SafePaths(RunContext ctx, string label, IEnumerable<string> paths, bool settings = false)
        {
            foreach (string path in paths)
            {
                string reason = DotAssetPaths.Unsafe(path)
                    ?? (settings ? NotUnderProjectSettings(ctx, path) : ctx.Writes ? DotAssetPaths.UnderProjectSettings(path) : null);
                if (reason != null)
                {
                    ctx.Log.Error(label + ": " + reason);
                    return false;
                }
            }
            return true;
        }

        static string NotUnderProjectSettings(RunContext ctx, string path)
        {
            return DotAssetPaths.Normalize(path).StartsWith(SettingsFile.Folder, StringComparison.Ordinal) ? null
                : path + " does not start with " + SettingsFile.Folder + ", " + ctx.RunName + " writes only settings files. EditAsset writes assets";
        }

        // Spec keys a target may carry. Anything else is refused, a misspelt key must not be silently ignored.
        public static bool CheckKeys(RunContext ctx, JToken target, string label, params string[] allowed)
        {
            var obj = target as JObject;
            if (obj == null)
            {
                ctx.Log.Error(label + " is not an object");
                return false;
            }
            string strays = Json.UnknownKeys(obj, allowed);
            if (strays != null)
            {
                ctx.Log.Error(label + ": " + strays);
                return false;
            }
            return true;
        }
    }
}
