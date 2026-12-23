using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;

namespace DotAsset
{
    // What an undo would break although none of its own files changed since: an asset it deletes that others use by now,
    // and a reference it brings back to an asset that was deleted later.
    internal static class UndoCheck
    {
        const int MaxListed = 20;

        // In the journal folder: the GUIDs the run's files referenced before it and no asset had after it, one per line.
        // Not there when there are none. Those references were broken already, the undo does not break them.
        const string BrokenName = "broken";

        static readonly Regex Yaml = new Regex(@"\{fileID:\s*-?\d+,\s*guid:\s*([0-9a-f]{32}),\s*type:\s*\d+\}", RegexOptions.Compiled);
        static readonly Regex Link = new Regex(@"[?&;]guid=([0-9a-f]{32})", RegexOptions.Compiled);
        static readonly Regex Assembly = new Regex(@"""GUID:([0-9a-fA-F]{32})""", RegexOptions.Compiled);
        static readonly Regex OwnGuid = new Regex(@"^guid: ([0-9a-f]{32})", RegexOptions.Compiled | RegexOptions.Multiline);

        // Adds what the file at path references now, before the run writes it. Read here and not from the journal's copy
        // at the end: the first read of a new file waits for the virus scanner, 3 ms each.
        public static void AddReferences(string path, bool metaOnly, HashSet<string> guids)
        {
            try
            {
                guids.UnionWith(References(DotAssetPaths.Absolute(path), path, !metaOnly, true));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // Without the note the undo asks for -force, no more.
            }
        }

        // Called when a run's journal closes, with what its files referenced before.
        public static void NoteBroken(string dir, IEnumerable<string> before)
        {
            string[] broken = before.Where(g => !Exists(g)).ToArray();
            if (broken.Length == 0)
            {
                return;
            }
            try
            {
                File.WriteAllLines(DotAssetPaths.Combine(dir, BrokenName), broken);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
            }
        }

        // Fails each path of the run whose undo would break something, or only warns with warnOnly.
        public static void Run(RunContext ctx, string dir, List<RunJournal.Entry> entries, bool warnOnly)
        {
            List<RunJournal.Entry> files = entries.Where(e => IsAsset(e) || SettingsFile.Is(e.Path)).ToList();
            var back = new HashSet<string>(files.Where(e => e.Existed && e.HadMeta).Select(e => GuidIn(DotAssetPaths.Combine(dir, e.Backup + ".meta")))
                .Where(g => g != null), StringComparer.Ordinal);
            // GUID -> path of each asset the undo deletes, except those whose GUID it gives back at another path.
            var lost = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string path in files.Where(IsAsset).SelectMany(Replaced))
            {
                string guid = AssetDatabase.AssetPathToGUID(path);
                if (!string.IsNullOrEmpty(guid) && !back.Contains(guid))
                {
                    lost[guid] = path;
                }
            }
            if (lost.Count > 0)
            {
                CheckUsers(ctx, entries, lost.Values.OrderBy(p => p, StringComparer.Ordinal).ToList(), warnOnly);
            }
            CheckReferences(ctx, dir, files, back, lost, warnOnly);
        }

        static bool IsAsset(RunJournal.Entry e)
        {
            return !SettingsFile.Is(e.Path) && !e.Path.StartsWith(RunJournal.BuildScenePrefix, StringComparison.Ordinal);
        }

        // The files at the entry's path now whose GUID the undo may take away.
        static IEnumerable<string> Replaced(RunJournal.Entry e)
        {
            string abs = DotAssetPaths.Absolute(e.Path);
            if (!e.Existed && Directory.Exists(abs))
            {
                return AssetScan.All(new[] { e.Path });
            }
            return File.Exists(abs) && (!e.Existed || e.HadMeta) ? new[] { e.Path } : new string[0];
        }

        static void CheckUsers(RunContext ctx, List<RunJournal.Entry> entries, List<string> lost, bool warnOnly)
        {
            List<string> roots = AssetUsers.Roots();
            string unknown = AssetUsers.Unknown(roots);
            if (unknown != null)
            {
                ctx.Log.Warn(unknown);
            }
            Dictionary<string, List<string>> index = AssetUsers.Index(roots, ctx);
            Dictionary<string, string> unsaved = OpenWork.UnsavedUses();
            // Whatever the undo puts back or deletes itself is checked by its content before the run.
            var own = new HashSet<string>(entries.Where(e => !e.MetaOnly).Select(e => e.Path), StringComparer.OrdinalIgnoreCase);
            List<string> folders = entries.Where(e => e.Folder || AssetDatabase.IsValidFolder(e.Path)).Select(e => e.Path).ToList();
            bool sceneList = entries.Any(e => e.Path.StartsWith(RunJournal.BuildScenePrefix, StringComparison.Ordinal));
            int listed = 0;
            foreach (string path in lost)
            {
                List<string> users = AssetScan.ReferencersOf(index, path)
                    .Where(u => !own.Contains(u) && !AssetScan.Under(u, folders) && !NoUse(u, sceneList, folders)).ToList();
                string holder;
                if (unsaved.TryGetValue(path, out holder))
                {
                    users.Add(holder + ", open in the editor with unsaved changes");
                }
                foreach (string user in users)
                {
                    if (++listed <= MaxListed)
                    {
                        ctx.Log.Warn(path + " is used by " + user);
                    }
                }
                if (warnOnly)
                {
                    continue;
                }
                if (users.Count > 0)
                {
                    ctx.FailTarget(path, "the undo would delete it and " + users.Count + " other(s) use it by now. Repoint them first or add -force");
                }
                else if (unknown != null)
                {
                    ctx.FailTarget(path, "the undo would delete it, and whether something uses it is unknown. Close the program that holds the file or add -force");
                }
            }
            if (listed > MaxListed)
            {
                ctx.Log.Warn("... and " + (listed - MaxListed) + " more use(s)");
            }
        }

        // Where ProjectRoots names an asset without a use the undo would break: a copy carries the AssetBundle name of
        // its original, a build profile is named for being one, the scene list is put back by the undo itself, and an
        // Addressables entry of a folder that stays names whatever a run creates in there.
        static bool NoUse(string user, bool sceneList, List<string> folders)
        {
            string folder = ProjectRoots.FolderOf(user);
            return (folder != null && !AssetScan.Under(folder, folders)) || user.StartsWith("AssetBundle ", StringComparison.Ordinal)
                || user == "Build Profiles" || (sceneList && user == "Build Settings");
        }

        static void CheckReferences(RunContext ctx, string dir, List<RunJournal.Entry> files, HashSet<string> back, Dictionary<string, string> lost, bool warnOnly)
        {
            HashSet<string> broken = null;
            int listed = 0;
            foreach (RunJournal.Entry e in files)
            {
                List<string> gone = ReferencesBefore(dir, e).Where(g => !back.Contains(g) && (lost.ContainsKey(g) || !Exists(g))).ToList();
                if (gone.Count == 0)
                {
                    continue;
                }
                if (broken == null)
                {
                    string note = DotAssetPaths.Combine(dir, BrokenName);
                    broken = new HashSet<string>(File.Exists(note) ? File.ReadAllLines(note) : new string[0], StringComparer.Ordinal);
                }
                HashSet<string> now = References(DotAssetPaths.Absolute(e.Path), e.Path, true, true);
                gone.RemoveAll(g => !lost.ContainsKey(g) && (broken.Contains(g) || now.Contains(g)));
                foreach (string guid in gone)
                {
                    if (++listed <= MaxListed)
                    {
                        string was;
                        if (!lost.TryGetValue(guid, out was))
                        {
                            // Unity still knows the path of an asset deleted in this session.
                            was = AssetDatabase.GUIDToAssetPath(guid);
                        }
                        ctx.Log.Warn(e.Path + " would reference GUID " + guid + (string.IsNullOrEmpty(was) ? string.Empty : " (" + was + ")") + " again, which no asset has then");
                    }
                }
                if (gone.Count > 0 && !warnOnly)
                {
                    ctx.FailTarget(e.Path, "the undo would bring back " + gone.Count + " reference(s) to deleted assets. Bring those back first (UndoRun of the run that deleted them) or add -force");
                }
            }
            if (listed > MaxListed)
            {
                ctx.Log.Warn("... and " + (listed - MaxListed) + " more reference(s)");
            }
        }

        // The GUIDs in what the journal keeps of the entry.
        static HashSet<string> ReferencesBefore(string dir, RunJournal.Entry e)
        {
            return !e.Existed || e.Backup == null ? new HashSet<string>()
                : References(DotAssetPaths.Combine(dir, e.Backup), e.Path, !e.Folder && !e.MetaOnly, e.HadMeta);
        }

        // The GUIDs of other assets in the file at abs, or in its .meta when an importer reads the file (its remaps).
        // path says which it is.
        static HashSet<string> References(string abs, string path, bool content, bool meta)
        {
            var guids = new HashSet<string>(StringComparer.Ordinal);
            Regex pattern = AssetScan.HasExtension(path, AssetScan.YamlExtensions) ? Yaml
                : AssetScan.HasExtension(path, ".asmdef", ".asmref") ? Assembly
                : TextLinks.Holds(path) ? Link : null;
            if (pattern == null)
            {
                if (meta)
                {
                    Collect(Yaml, abs + ".meta", guids);
                }
            }
            else if (content)
            {
                Collect(pattern, abs, guids);
            }
            return guids;
        }

        static void Collect(Regex pattern, string abs, HashSet<string> guids)
        {
            foreach (Match m in pattern.Matches(TextOf(abs)))
            {
                string guid = m.Groups[1].Value.ToLowerInvariant();
                // Unity's built-in resources.
                if (!guid.StartsWith("0000000000000000", StringComparison.Ordinal))
                {
                    guids.Add(guid);
                }
            }
        }

        // Empty for no file, and for a binary asset: lighting data or a terrain can be large and has no GUID to read.
        static string TextOf(string abs)
        {
            if (!File.Exists(abs))
            {
                return string.Empty;
            }
            // Shares the file: one another program still holds for writing reads too.
            using (var reader = new StreamReader(new FileStream(abs, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)))
            {
                var start = new char[256];
                int read = reader.Read(start, 0, start.Length);
                return Array.IndexOf(start, '\0', 0, read) >= 0 ? string.Empty : new string(start, 0, read) + reader.ReadToEnd();
            }
        }

        static string GuidIn(string meta)
        {
            Match m = OwnGuid.Match(TextOf(meta));
            return m.Success ? m.Groups[1].Value : null;
        }

        // Unity keeps answering with the old path of an asset deleted earlier in the session, so the path must still
        // hold an asset with that GUID.
        static bool Exists(string guid)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            return !string.IsNullOrEmpty(path) && AssetDatabase.GetMainAssetTypeAtPath(path) != null && AssetDatabase.AssetPathToGUID(path) == guid;
        }
    }
}
