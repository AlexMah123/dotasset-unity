using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;

namespace DotAsset
{
    // Deletes assets only when nothing under -scandir still references them (an .asmdef by its name too) and the project
    // does not name them in its settings, Build Settings, Build Profiles, Addressables or AssetBundles (-force
    // overrides). Assets in a Resources or StreamingAssets folder get a warning: code may load them by name, which no
    // reference shows.
    // Goes to the OS trash by default, -permanent deletes outright. -spec takes {"Assets": [...]}, the fix spec of
    // AuditUnusedAsset, in place of or beside AssetList.
    // Usage: dotasset.py DeleteAsset Assets/Old/Unused.mat[,Assets/Old/Folder] --args "-apply"
    // Documentation~/Migrate.md
    public sealed class DeleteAssetCommand : DotAssetCommand
    {
        public override string Summary
        {
            get { return "Deletes assets that nothing references, to the trash by default"; }
        }

        public override IEnumerable<string> Arguments
        {
            get { return new[] { "scandir", "force", "permanent", "spec" }; }
        }

        public override ExitCode Execute(RunContext ctx)
        {
            var given = new List<string>(ctx.Assets);
            if (ctx.Args.Has("spec"))
            {
                JObject spec;
                if (!Spec.Load(ctx, out spec))
                {
                    return ExitCode.Refused;
                }
                // AuditUnusedAsset's fix spec: {"Assets": [...]}. A misspelt key must not read as "nothing to delete".
                string strays = Json.UnknownKeys(spec, "Assets");
                if (strays != null)
                {
                    ctx.Log.Error("spec: " + strays);
                    return ExitCode.Refused;
                }
                var list = spec["Assets"] as JArray;
                if (list == null || list.Any(t => t.Type != JTokenType.String))
                {
                    ctx.Log.Error("-spec needs {\"Assets\": [\"Assets/...\", ...]}");
                    return ExitCode.Refused;
                }
                if (!Spec.SafePaths(ctx, "Assets", list.Select(t => (string)t)))
                {
                    return ExitCode.Refused;
                }
                given.AddRange(list.Select(t => (string)t));
                if (given.Count == 0)
                {
                    ctx.Log.Info("the spec lists no assets, nothing to delete");
                    return ExitCode.Success;
                }
            }
            if (given.Count == 0)
            {
                ctx.Log.Error("DeleteAsset needs the assets to delete in AssetList or -spec");
                return ExitCode.Refused;
            }
            var targets = new List<string>();
            foreach (string raw in given)
            {
                string path = DotAssetPaths.Normalize(raw).TrimEnd('/');
                // Before every other check, -force included: the journal cannot take a root back.
                if (IsRoot(path))
                {
                    ctx.FailTarget(path, path + (path.IndexOf('/') < 0 ? " is the whole project" : " is a whole package") + ", delete the folders inside it");
                    continue;
                }
                if (!AssetDatabase.IsValidFolder(path) && AssetDatabase.GetMainAssetTypeAtPath(path) == null)
                {
                    ctx.FailTarget(path, "nothing at that path" + AssetScan.Waiting(path) + AssetScan.SeveralPaths(path));
                    continue;
                }
                string refused = ReadOnly.Reason(path) ?? OpenWork.UnsavedIn(path);
                if (refused != null)
                {
                    ctx.FailTarget(path, refused);
                    continue;
                }
                targets.Add(path);
            }
            // "Assets/Old,Assets/Old/A.mat": the folder takes A.mat with it, a second delete would fail after the first.
            targets = targets.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            targets = targets.Where(t => !targets.Any(o => o != t && t.StartsWith(o + "/", StringComparison.OrdinalIgnoreCase))).ToList();
            // Without -scandir the users check also reads embedded and local packages.
            List<string> roots = ctx.Args.GetList("scandir").Count == 0 ? AssetUsers.Roots() : AssetScan.Roots(ctx.Args);
            string unknown = AssetUsers.Unknown(roots);
            if (unknown != null)
            {
                if (!ctx.Args.Has("force"))
                {
                    foreach (string path in targets)
                    {
                        ctx.FailTarget(path, unknown + ". Close that program or add -force");
                    }
                    return ExitCode.Failed;
                }
                ctx.Log.Warn(unknown);
            }
            Dictionary<string, List<string>> index = AssetUsers.Index(roots, ctx);
            bool force = ctx.Args.Has("force");
            // Unsaved work open in the editor uses what the files on disk do not show yet. A target it uses stays,
            // -force or not, the same as unsaved work in the target itself.
            var unsaved = OpenWork.UnsavedUses();
            Func<string, string> heldBy = t => (AssetDatabase.IsValidFolder(t) ? AssetScan.All(new[] { t }) : new List<string> { t }).FirstOrDefault(unsaved.ContainsKey);
            // A referencer that is itself deleted does not count, but only if it really goes: a target refused for
            // its own referencers keeps its references alive, so the set shrinks until it is stable.
            var going = targets.Where(t => heldBy(t) == null).ToList();
            if (!force)
            {
                bool shrunk = true;
                while (shrunk)
                {
                    shrunk = false;
                    foreach (string path in going.ToList())
                    {
                        if (Users(index, path, going).Count > 0)
                        {
                            going.Remove(path);
                            shrunk = true;
                        }
                    }
                }
            }
            foreach (string path in targets)
            {
                // A folder counts as referenced when anything outside it uses anything inside it.
                List<string> inside = AssetDatabase.IsValidFolder(path) ? AssetScan.All(new[] { path }) : new List<string> { path };
                string held = inside.FirstOrDefault(unsaved.ContainsKey);
                if (held != null)
                {
                    ctx.FailTarget(path, held + " is used by " + unsaved[held] + ", open in the editor with unsaved changes. Save or discard them first, -force does not override this");
                    continue;
                }
                var users = Users(index, path, force ? targets : going);
                foreach (var u in users.Take(20))
                {
                    ctx.Log.Warn(u.Key + " is referenced by " + u.Value + (targets.Contains(u.Value) ? " (a target that stays, its own references remain)" : string.Empty));
                }
                if (users.Count > 20)
                {
                    ctx.Log.Warn("... and " + (users.Count - 20) + " more reference(s)");
                }
                if (users.Count > 0 && !force)
                {
                    ctx.FailTarget(path, users.Count + " reference(s) remain, fix them or add -force");
                    continue;
                }
                string byName = inside.FirstOrDefault(LoadedByName);
                if (byName != null)
                {
                    ctx.Log.Warn(byName + " is in a Resources or StreamingAssets folder, code may load it by name, which no reference shows");
                }
                if (ctx.DryRun)
                {
                    ctx.Log.Info("would delete " + path + (inside.Count > 1 ? " (" + inside.Count + " assets)" : string.Empty));
                    ctx.PlanFile("delete", path, inside.Count > 1 ? inside.Count + " assets" : null);
                    continue;
                }
                if (!ctx.Keep(path, path, RunJournal.UnityWrite.None))
                {
                    continue;
                }
                bool ok = ctx.Args.Has("permanent") ? AssetDatabase.DeleteAsset(path) : AssetDatabase.MoveAssetToTrash(path);
                if (!ok)
                {
                    ctx.FailTarget(path, "Unity refused the delete");
                    continue;
                }
                string left = Left(path);
                if (left != null)
                {
                    ctx.FailTarget(path, left);
                    continue;
                }
                ctx.Log.Info((ctx.Args.Has("permanent") ? "deleted " : "moved to trash ") + path);
            }
            return ctx.FailedTargets.Count > 0 ? ExitCode.Failed : ExitCode.Success;
        }

        // Why path is not gone after a delete Unity calls done, or null. It deletes an asset whose .meta another program
        // holds, and only warns about the .meta. That one is deleted here once it is free.
        static string Left(string path)
        {
            string absolute = DotAssetPaths.Absolute(path);
            if (File.Exists(absolute) || Directory.Exists(absolute))
            {
                return "Unity did not delete it, another program may hold it";
            }
            try
            {
                DotAssetPaths.RetryWhileHeld(() => File.Delete(absolute + ".meta"), null);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return path + ".meta is still there, another program holds it: " + e.Message;
            }
            return null;
        }

        // Assets, Packages or one package's folder, which for a file: package is a source folder outside the project.
        static bool IsRoot(string path)
        {
            string[] parts = path.Split('/');
            bool packages = string.Equals(parts[0], "Packages", StringComparison.OrdinalIgnoreCase);
            return parts.Length == 1 ? packages || string.Equals(parts[0], "Assets", StringComparison.OrdinalIgnoreCase)
                : parts.Length == 2 && packages;
        }

        static bool LoadedByName(string path)
        {
            string[] parts = path.Split('/');
            return parts.Take(parts.Length - 1).Any(p => p == "Resources" || p == "StreamingAssets");
        }

        // Who uses path (or anything inside a folder path), not counting users inside the assets that go.
        static List<KeyValuePair<string, string>> Users(Dictionary<string, List<string>> index, string path, List<string> going)
        {
            List<string> inside = AssetDatabase.IsValidFolder(path) ? AssetScan.All(new[] { path }) : new List<string> { path };
            return inside
                .SelectMany(p => AssetScan.ReferencersOf(index, p).Select(r => new KeyValuePair<string, string>(p, r)))
                .Where(u => !AssetScan.Under(u.Value, going))
                .ToList();
        }
    }
}
