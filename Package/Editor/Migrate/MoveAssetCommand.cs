using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;

namespace DotAsset
{
    // Moves or renames assets and folders through the AssetDatabase, so GUIDs and every reference survive.
    // Also flags what a GUID cannot carry: Resources.Load paths and other path strings in code.
    // Usage: dotasset.py MoveAsset --args '-from=Assets/Old/Gun.prefab -to=Assets/Weapons/Gun.prefab -apply'
    //        dotasset.py MoveAsset --args '-spec="C:/temp/moves.json" -apply'    {"Moves": [{"From": ..., "To": ...}]}
    // Refuses a move that would break a link by path in a UXML or USS file, which it cannot rewrite yet.
    // Documentation~/Migrate.md
    public sealed class MoveAssetCommand : DotAssetCommand
    {
        public override string Summary
        {
            get { return "Moves or renames assets and folders, keeping GUIDs, and flags path strings in code"; }
        }

        public override bool TakesAssetList
        {
            get { return false; }
        }

        public override IEnumerable<string> Arguments
        {
            get { return new[] { "from", "to", "spec" }; }
        }

        public override ExitCode Execute(RunContext ctx)
        {
            List<KeyValuePair<string, string>> moves;
            if (!Pairs(ctx, "Moves", out moves))
            {
                return ExitCode.Refused;
            }
            string[] scripts = null;
            int moved = 0;
            // A dry run moves nothing, so it tracks the paths earlier moves would free and fill: a chain A to B,
            // B to C checks the same way it runs.
            var plan = new DryRunPaths();
            var links = new LinkCheck(ctx, moves);
            for (int i = 0; i < moves.Count; i++)
            {
                links.Next(i);
                string from = moves[i].Key;
                string to = moves[i].Value;
                string label = from + " -> " + to;
                bool isFolder = plan.IsFolder(from);
                if (!plan.Exists(from))
                {
                    ctx.FailTarget(label, "nothing at " + from + AssetScan.Waiting(from));
                    continue;
                }
                // Unity and a file system that ignores case take both names for the same asset.
                if (from != to && string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
                {
                    ctx.FailTarget(label, "a rename that changes only the case cannot be one move, Unity takes both names for the same asset. "
                        + "Use two moves in one spec, through a temporary name: " + from + " to a temporary name, then that to " + to);
                    continue;
                }
                if (plan.Exists(to))
                {
                    ctx.FailTarget(label, to + " already exists");
                    continue;
                }
                if (plan.HoldsNotImported(to))
                {
                    ctx.FailTarget(label, to + CreateAssetCommand.NotImportedReason);
                    continue;
                }
                if (isFolder && to.StartsWith(from + "/", StringComparison.OrdinalIgnoreCase))
                {
                    ctx.FailTarget(label, "cannot move a folder into itself");
                    continue;
                }
                string readOnly = ReadOnly.Reason(from) ?? ReadOnly.Reason(to);
                if (readOnly != null)
                {
                    ctx.FailTarget(label, readOnly);
                    continue;
                }
                // A rollback puts the journal copy back, unsaved edits in the editor would be lost with the move.
                string unsaved = OpenWork.UnsavedIn(from);
                if (unsaved != null)
                {
                    ctx.FailTarget(label, unsaved);
                    continue;
                }
                string parent = Path.GetDirectoryName(to).Replace('\\', '/');
                bool newFolder = !plan.IsFolder(parent);
                if (!newFolder && !plan.Touches(from) && !plan.Touches(to))
                {
                    string problem = AssetDatabase.ValidateMoveAsset(from, to);
                    if (!string.IsNullOrEmpty(problem))
                    {
                        ctx.FailTarget(label, problem);
                        continue;
                    }
                }

                string broken = links.Reason(i);
                if (broken != null)
                {
                    ctx.FailTarget(label, broken);
                    continue;
                }

                if (newFolder)
                {
                    ctx.Log.Info((ctx.DryRun ? "would create folder " : "creating folder ") + parent);
                }

                scripts = scripts ?? AssetScan.All(new[] { "Assets" }, p => p.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)).ToArray();
                WarnPathStrings(ctx, from, to, isFolder, scripts);

                if (ctx.DryRun)
                {
                    ctx.Log.Info("would move " + label);
                    ctx.PlanFile("move", from, to);
                    plan.Move(from, to);
                    continue;
                }
                string error;
                CreateAssetCommand.BeginFolderTracking();
                if (!CreateAssetCommand.EnsureFolder(parent, out error))
                {
                    CreateAssetCommand.RemoveCreatedFolders(ctx);
                    ctx.FailTarget(label, error);
                    continue;
                }
                ctx.BeginTarget();
                if (!ctx.Keep(label, from, RunJournal.UnityWrite.Move) || !ctx.Keep(label, to))
                {
                    CreateAssetCommand.RemoveCreatedFolders(ctx);
                    continue;
                }
                string result = AssetDatabase.MoveAsset(from, to);
                if (!string.IsNullOrEmpty(result))
                {
                    CreateAssetCommand.RemoveCreatedFolders(ctx);
                    ctx.FailTarget(label, result);
                    continue;
                }
                CreateAssetCommand.BeginFolderTracking();
                ctx.WarnIfSavedWithErrors(label);
                moved++;
                ctx.Log.Info("moved " + label);
            }
            links.Next(moves.Count);
            if (!ctx.DryRun)
            {
                links.Reimport();
                ctx.Log.Info("moved " + moved + " of " + moves.Count);
            }
            return ctx.FailedTargets.Count > 0 ? ExitCode.Failed : ExitCode.Success;
        }

        // GUIDs keep serialized references intact. Strings do not: a Resources.Load("Weapons/Gun") call,
        // or an asset path in code, breaks silently when the file moves.
        static void WarnPathStrings(RunContext ctx, string from, string to, bool isFolder, string[] scripts)
        {
            var needles = new List<string> { from };
            string resourcesPath = ResourcesRelative(from, isFolder);
            if (resourcesPath != null && resourcesPath != ResourcesRelative(to, isFolder))
            {
                needles.Add("\"" + resourcesPath + "\"");
                needles.Add("\"" + resourcesPath + "/");
            }
            foreach (string script in scripts)
            {
                string text;
                try
                {
                    text = File.ReadAllText(DotAssetPaths.Absolute(script));
                }
                catch (Exception)
                {
                    continue;
                }
                foreach (string needle in needles)
                {
                    if (text.IndexOf(needle, StringComparison.Ordinal) >= 0)
                    {
                        ctx.Log.Warn(script + " mentions " + needle + " as a string, it will not follow the move");
                        break;
                    }
                }
            }
        }

        // "Assets/Art/Resources/Weapons/Gun.prefab" -> "Weapons/Gun"
        static string ResourcesRelative(string path, bool isFolder)
        {
            int index = path.LastIndexOf("/Resources/", StringComparison.Ordinal);
            if (index < 0)
            {
                return null;
            }
            string rest = path.Substring(index + "/Resources/".Length);
            if (!isFolder)
            {
                string ext = Path.GetExtension(rest);
                rest = rest.Substring(0, rest.Length - ext.Length);
            }
            return rest;
        }

        // The project as a dry run's earlier moves would leave it, contents of moved folders included. In a real run
        // nothing is recorded and every question goes straight to the AssetDatabase.
        sealed class DryRunPaths
        {
            readonly List<KeyValuePair<string, string>> moves = new List<KeyValuePair<string, string>>();

            public void Move(string from, string to)
            {
                moves.Add(new KeyValuePair<string, string>(from, to));
            }

            public static bool Within(string path, string root, out string rest)
            {
                rest = null;
                if (string.Equals(path, root, StringComparison.OrdinalIgnoreCase))
                {
                    rest = string.Empty;
                    return true;
                }
                if (path.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase))
                {
                    rest = path.Substring(root.Length);
                    return true;
                }
                return false;
            }

            // Where path's content sits in the real project now, or null when an earlier move took it away.
            string Original(string path)
            {
                for (int i = moves.Count - 1; i >= 0; i--)
                {
                    string rest;
                    if (Within(path, moves[i].Value, out rest))
                    {
                        path = moves[i].Key + rest;
                    }
                    else if (Within(path, moves[i].Key, out rest))
                    {
                        return null;
                    }
                }
                return path;
            }

            public bool Touches(string path)
            {
                return Original(path) != path;
            }

            public bool Exists(string path)
            {
                string original = Original(path);
                return original != null && (AssetDatabase.IsValidFolder(original) || AssetDatabase.GetMainAssetTypeAtPath(original) != null);
            }

            public bool HoldsNotImported(string path)
            {
                string original = Original(path);
                return original != null && CreateAssetCommand.OnDiskNotImported(original);
            }

            public bool IsFolder(string path)
            {
                string original = Original(path);
                return original != null && AssetDatabase.IsValidFolder(original);
            }
        }

        // The links by path in UXML and USS files that the moves of one spec would break. A link holds when, after all of
        // them, it still names the asset it names now, so a sheet and its icon can move in two pairs. A link with a GUID
        // follows its asset, Unity goes by the GUID and only warns about the old path. A link broken before stays out.
        sealed class LinkCheck
        {
            readonly RunContext ctx;
            readonly List<KeyValuePair<string, string>> moves;
            readonly List<TextLinks.Link> links;
            // Moves that failed or will be refused, which the others cannot count on.
            readonly bool[] off;
            readonly string[] reasons;
            readonly bool atomic;
            int failures;

            // Reads the text files once, before the first move.
            public LinkCheck(RunContext ctx, List<KeyValuePair<string, string>> moves)
            {
                this.ctx = ctx;
                this.moves = moves;
                atomic = ctx.Args.Has("atomic") || !ctx.Args.Off("atomic");
                off = new bool[moves.Count];
                reasons = new string[moves.Count];
                failures = ctx.FailedTargets.Count;
                links = TextLinks.All(ctx.Log).Where(l => l.Path != null && (Moves(l.Path) || Moves(l.File))
                    && TextLinks.OnDisk(l.Path) && TextLinks.ByGuid(l) == null).ToList();
                Check(0);
            }

            bool Moves(string path)
            {
                string rest;
                return moves.Any(m => DryRunPaths.Within(path, m.Key, out rest));
            }

            // Why move i would break a link, or null.
            public string Reason(int i)
            {
                return reasons[i];
            }

            // Call before move i, and with the number of moves at the end. A move that failed in between can break links
            // the others counted on. With -atomic they are all rolled back, so only -atomic=false looks again.
            public void Next(int i)
            {
                if (ctx.FailedTargets.Count == failures)
                {
                    return;
                }
                failures = ctx.FailedTargets.Count;
                off[i - 1] = true;
                if (!atomic)
                {
                    Check(i);
                }
            }

            // Gives every move from first on that breaks a link its reason, and again without those until the rest hold.
            void Check(int first)
            {
                bool again = links.Count > 0;
                while (again)
                {
                    var found = new Dictionary<int, TextLinks.Link>();
                    var more = new Dictionary<int, int>();
                    foreach (TextLinks.Link link in links)
                    {
                        int byTarget, byFile;
                        string target = After(link.Path, first, out byTarget);
                        string file = After(link.File, first, out byFile);
                        if (string.Equals(link.PathFrom(file), target, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                        int move = byTarget >= 0 ? byTarget : byFile;
                        if (move < 0)
                        {
                            // Only moves already made are left to blame.
                            if (first == moves.Count)
                            {
                                ctx.Log.Warn(file + " lost its link to " + target + ", line " + link.Line + ": another move of this run failed. Change the link by hand");
                            }
                            continue;
                        }
                        if (found.ContainsKey(move))
                        {
                            more[move]++;
                            continue;
                        }
                        found[move] = link;
                        more[move] = 0;
                        reasons[move] = byTarget >= 0
                            ? link.File + " links to " + (Same(link.Path, moves[move].Key) ? "it" : link.Path) + " by path, line " + link.Line
                            : (Same(link.File, moves[move].Key) ? "its" : link.File + " has a") + " relative link to " + link.Path
                                + (Same(link.File, moves[move].Key) ? string.Empty : " that") + " would break, line " + link.Line;
                    }
                    foreach (var pair in found)
                    {
                        off[pair.Key] = true;
                        reasons[pair.Key] += (more[pair.Key] > 0 ? " (and " + more[pair.Key] + " more)" : string.Empty)
                            + ". MoveAsset cannot rewrite UXML and USS yet: change the link by hand"
                            + (pair.Value.Relative != null ? ", or move both" : string.Empty);
                    }
                    again = found.Count > 0;
                }
            }

            // Call after the last move. Between two moves Unity can import a file while its link names nothing, and a link
            // that is right again at the end does not bring the asset back by itself.
            public void Reimport()
            {
                if (atomic && ctx.FailedTargets.Count > 0)
                {
                    return;
                }
                var files = new HashSet<string>(StringComparer.Ordinal);
                foreach (TextLinks.Link link in links)
                {
                    int byTarget, byFile;
                    string target = After(link.Path, 0, out byTarget);
                    string file = After(link.File, 0, out byFile);
                    if ((byTarget >= 0 || byFile >= 0) && Same(link.PathFrom(file), target))
                    {
                        files.Add(file);
                    }
                }
                TextLinks.Reimport(files, "its links moved along", ctx.Log);
            }

            static bool Same(string a, string b)
            {
                return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
            }

            // Where path is after the moves that go through. by is the first of them, from first on, that takes it, or -1.
            string After(string path, int first, out int by)
            {
                by = -1;
                for (int i = 0; i < moves.Count; i++)
                {
                    string rest;
                    if (off[i] || !DryRunPaths.Within(path, moves[i].Key, out rest))
                    {
                        continue;
                    }
                    path = moves[i].Value + rest;
                    if (by < 0 && i >= first)
                    {
                        by = i;
                    }
                }
                return path;
            }
        }

        // -from/-to, or a spec array of {"From", "To"}. Both ends must be under Assets/ or Packages/.
        public static bool Pairs(RunContext ctx, string specKey, out List<KeyValuePair<string, string>> pairs)
        {
            if (!PairsRaw(ctx, specKey, out pairs))
            {
                return false;
            }
            foreach (var pair in pairs)
            {
                if (!Spec.SafePaths(ctx, specKey, new[] { pair.Key, pair.Value }))
                {
                    return false;
                }
                foreach (string end in new[] { pair.Key, pair.Value })
                {
                    if (!end.StartsWith("Assets/", StringComparison.Ordinal) && !end.StartsWith("Packages/", StringComparison.Ordinal))
                    {
                        ctx.Log.Error("'" + end + "' is not a path under Assets/ or Packages/");
                        return false;
                    }
                }
            }
            return true;
        }

        static bool PairsRaw(RunContext ctx, string specKey, out List<KeyValuePair<string, string>> pairs)
        {
            pairs = new List<KeyValuePair<string, string>>();
            string from = ctx.Args.Get("from");
            string to = ctx.Args.Get("to");
            if (from != null || to != null)
            {
                if (from == null || to == null)
                {
                    ctx.Log.Error("give both -from and -to");
                    return false;
                }
                pairs.Add(new KeyValuePair<string, string>(DotAssetPaths.Normalize(from).TrimEnd('/'), DotAssetPaths.Normalize(to).TrimEnd('/')));
            }
            if (ctx.Args.Has("spec"))
            {
                JArray list = Spec.LoadTargets(ctx, specKey);
                if (list == null)
                {
                    return false;
                }
                foreach (JToken entry in list)
                {
                    if (!Spec.CheckKeys(ctx, entry, specKey + " entry", "From", "To"))
                    {
                        return false;
                    }
                    string f = Json.Str(entry, "From");
                    string t = Json.Str(entry, "To");
                    if (f == null || t == null)
                    {
                        ctx.Log.Error("every " + specKey + " entry needs \"From\" and \"To\"");
                        return false;
                    }
                    pairs.Add(new KeyValuePair<string, string>(DotAssetPaths.Normalize(f).TrimEnd('/'), DotAssetPaths.Normalize(t).TrimEnd('/')));
                }
            }
            if (pairs.Count == 0)
            {
                ctx.Log.Error(ctx.RunName + " needs -from and -to, or -spec with a \"" + specKey + "\" array");
                return false;
            }
            return true;
        }
    }
}
