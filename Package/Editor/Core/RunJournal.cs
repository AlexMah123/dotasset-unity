using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;

namespace DotAsset
{
    // The files a writing run touched, kept as they were before the run, so the whole run can be rolled back (-atomic)
    // or undone later (UndoRun). Lives in Library/DotAsset/Journal/<id>, the newest KeepJournals are kept, fewer
    // (never under MinJournals) while the folder is larger than MaxBytes, and past that those with work left to undo
    // (WorkLeft).
    // A file reaches the journal before it is written: through JournalHook for writes that go through the
    // AssetDatabase, through an explicit Keep for those that do not (text rewrites, reserialization, importers).
    // A path the journal cannot copy leaves no entry and Keep throws, so it is not written and the rest can still be
    // put back.
    // Each entry is also appended to journal.log once its copies are made. A run that dies before Close leaves only the
    // log, and the next run finalizes it into journal.json marked Interrupted, so UndoRun can restore it.
    public sealed class RunJournal
    {
        const int KeepJournals = 200;
        const int MinJournals = 30;
        const long MaxBytes = 2L << 30;
        // Each finished journal's size in bytes, written the first time Prune measures it.
        const string SizeName = "size";
        public const string FileName = "journal.json";
        const string LogName = "journal.log";

        // The journal of the run executing now. Null outside a writing run and while a rollback restores files.
        public static RunJournal Current { get; internal set; }

        // The folder of the journal closed last, so a save Unity makes after the run (SceneSettle) updates it.
        // Reset at each run start, a run that closes no journal must not update an earlier run's.
        static string lastClosed;

        internal static void BeginRun()
        {
            lastClosed = null;
        }

        // The log of the Edit or Migrate dry run executing now, null otherwise. JournalHook and DotAssetPaths.ReplaceText
        // refuse its writes to Assets/ and Packages/, so a command that forgets to check ctx.DryRun still writes nothing.
        static RunLog dryRun;
        // Assets a dry run created anyway: OnWillCreateAsset cannot stop a create, EndDryRun deletes them.
        static readonly List<string> dryRunCreated = new List<string>();

        // With a second's slack for file system timestamps.
        static DateTime dryRunStarted;

        internal static void BeginDryRun(RunLog log)
        {
            dryRun = log;
            dryRunStarted = DateTime.UtcNow.AddSeconds(-1);
            dryRunCreated.Clear();
        }

        internal static void EndDryRun()
        {
            dryRun = null;
            foreach (string path in dryRunCreated)
            {
                if (AssetDatabase.DeleteAsset(path))
                {
                    continue;
                }
                if (File.Exists(DotAssetPaths.Absolute(path)))
                {
                    UnityEngine.Debug.LogWarning("[DotAsset] a dry run created " + path + " and it could not be removed");
                }
            }
            dryRunCreated.Clear();
        }

        // True, with an error in the dry run's log, when a dry run is executing and path is a project file it must not
        // write. Library/, Temp/ and anything outside the project stay writable (exports, logs, the queue).
        // ProjectSettings/ counts only with settings, for a write of our own: Unity saves its settings by itself.
        internal static bool RefusedInDryRun(string path, string action, bool settings = false)
        {
            if (dryRun == null || string.IsNullOrEmpty(path))
            {
                return false;
            }
            string rel = DotAssetPaths.ToProjectRelative(DotAssetPaths.Absolute(path));
            if (!rel.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) && !rel.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase)
                && !(settings && rel.StartsWith(SettingsFile.Folder, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
            dryRun.Error("the dry run tried to " + action + " " + rel + ", refused. A dry run writes nothing, add -apply to write");
            return true;
        }

        static void ThrowIfRefused(string path)
        {
            string target = BuildSceneOf(path ?? string.Empty) ?? path;
            if (RefusedInDryRun(target, "write"))
            {
                throw new InvalidOperationException("a dry run writes nothing, " + target + " was not written");
            }
            // The backstop for a run that does not check ReadOnly itself: a write into a registry, git or tarball
            // package cannot be kept, so it is not made. Only during a run: a save the user makes outside one passes
            // through JournalHook too, and Unity filters those itself.
            if (Current == null)
            {
                return;
            }
            string readOnly = ReadOnly.Reason(target);
            if (readOnly != null)
            {
                throw new InvalidOperationException(readOnly);
            }
        }

        internal static bool InDryRun
        {
            get { return dryRun != null; }
        }

        // A save during a dry run: refused and logged. A .meta Unity created during the run, importing a new file, is
        // let through: that is Unity importing, not the run writing, and refusing it only fails the run.
        internal static bool SaveRefusedInDryRun(string path)
        {
            if (path != null && path.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
            {
                string meta = DotAssetPaths.Absolute(path);
                if (File.Exists(meta) && File.GetCreationTimeUtc(meta) >= dryRunStarted)
                {
                    return false;
                }
            }
            return RefusedInDryRun(path, "save");
        }

        // A create during a dry run: refused, logged, and deleted again by EndDryRun. Unity calls OnWillCreateAsset before
        // a created asset is written, but also when it imports a file already on disk (a refresh, ImportAsset) and only
        // its .meta is new. That file is not the run's to delete, so it is let through.
        internal static void CreateInDryRun(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return;
            }
            string asset = path.EndsWith(".meta", StringComparison.OrdinalIgnoreCase) ? path.Substring(0, path.Length - ".meta".Length) : path;
            string absolute = DotAssetPaths.Absolute(asset);
            if (dryRunCreated.Contains(asset) || File.Exists(absolute) || Directory.Exists(absolute))
            {
                return;
            }
            if (RefusedInDryRun(asset, "create"))
            {
                dryRunCreated.Add(asset);
            }
        }

        public sealed class Entry
        {
            public string Path;
            public bool Existed;
            public bool Folder;
            // File name of the copy in the journal folder (a folder keeps only its .meta there), null when absent.
            public string Backup;
            public bool HadMeta;
            // Only the .meta was kept, for a write that changes nothing else (import settings).
            public bool MetaOnly;
            public string After;
        }

        public string Id { get; private set; }
        readonly string runName;
        readonly string caller;
        readonly List<Entry> entries = new List<Entry>();
        // Set when an -atomic rollback left files it could not put back, written to journal.json so Prune keeps it.
        bool rollbackIncomplete;
        readonly HashSet<string> kept = new HashSet<string>(StringComparer.Ordinal);
        // Numbers the backups. Not the entry count: a dropped path must not hand its name to the next one.
        int backups;
        // The GUIDs in the files the run kept, as they were before it, for UndoCheck.
        readonly HashSet<string> referencedBefore = new HashSet<string>(StringComparer.Ordinal);
        // The length of journal.log after the last entry that was written whole.
        long logLength;

        // Whether the Build Settings had unsaved changes before the run, which are not the run's to write.
        readonly bool buildSettingsWereDirty = SettingsFile.IsDirty(SettingsFile.BuildSettings);

        // What the Keeps and project text writes of this run may wait for held files, together.
        readonly DotAssetPaths.HeldWait heldWait = new DotAssetPaths.HeldWait();

        // The wait of the run executing now for a write to path, null outside a run and for files under Library/.
        internal static DotAssetPaths.HeldWait WaitFor(string path)
        {
            if (Current == null)
            {
                return null;
            }
            string rel = DotAssetPaths.ToProjectRelative(DotAssetPaths.Absolute(path));
            return UnderRoots(rel) ? Current.heldWait : null;
        }

        public RunJournal(string runName)
        {
            this.runName = runName;
            caller = Caller;
            // UTC to the millisecond for a readable id. The order comes from Seq, a clock set back or a DST change
            // would turn a name order around.
            Id = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture);
            while (Directory.Exists(Dir))
            {
                Id += "x";
            }
            RecoverInterrupted();
            Seq = Directory.Exists(Root) ? Directory.GetDirectories(Root).Select(SeqOf).DefaultIfEmpty(0).Max() + 1 : 1;
        }

        // Counts up across runs, newest highest. Journals written before 0.9.5 have none and count as 0, the oldest.
        public long Seq { get; private set; }

        public static string Root
        {
            get { return DotAssetPaths.Combine(DotAssetPaths.Root, "Journal"); }
        }

        public int Count
        {
            get { return entries.Count; }
        }

        string Dir
        {
            get { return DotAssetPaths.Combine(Root, Id); }
        }

        // Call before path is written, created, moved or deleted. Calling it again for the same path does nothing.
        // During a dry run, or during a run for a file in a read-only package, it throws instead, so the write that
        // follows never happens: SaveAssetIfDirty does not pass through JournalHook on every Unity version, this call does.
        // It throws too when the journal cannot copy the file, or for a folder anything in it. The journal then holds
        // nothing new for path, and the caller must not write it.
        // In an open editor it throws as well when another program holds the file: Unity's save would stop the run with
        // a dialog, "Moving file failed", until someone answers it.
        public static void Keep(string path)
        {
            Keep(path, UnityWrite.Save);
        }

        // What Unity does to the file next, as far as a file held by another program brings up the dialog. None: a
        // delete and our own text writes fail by themselves.
        internal enum UnityWrite
        {
            None,
            Save,
            Move,
        }

        internal static void Keep(string path, UnityWrite write)
        {
            ThrowIfRefused(path);
            if (Current != null)
            {
                Current.Add(path, false, SceneSession.Headless ? UnityWrite.None : write);
            }
        }

        // Throws when Unity could not save the file at path now. A file that is as it was at the last check of this run
        // is not opened again.
        internal static void ThrowIfHeld(string path)
        {
            if (Current == null)
            {
                DotAssetPaths.WhenFree(path, "save", () => DotAssetPaths.OpenAlone(path).Dispose());
                return;
            }
            Current.OnceFree(path, "save", () => DotAssetPaths.OpenAlone(path).Dispose());
        }

        // The size and write time of each file found free, by path.
        readonly Dictionary<string, string> free = new Dictionary<string, string>(StringComparer.Ordinal);

        void OnceFree(string path, string action, Action use)
        {
            var info = new FileInfo(DotAssetPaths.Absolute(path));
            string state = info.Length + " " + info.LastWriteTimeUtc.Ticks;
            string earlier;
            if (free.TryGetValue(path, out earlier) && earlier == state)
            {
                return;
            }
            DotAssetPaths.WhenFree(path, action, use);
            free[path] = state;
        }

        // Unity moves the .meta with a file or folder, which a reader that shares deletes does not stop. Moving it to
        // its own name asks just that. The name comes from the disk, another case would rename it.
        void ThrowIfMetaStays(string path)
        {
            string abs = DotAssetPaths.Absolute(path + ".meta");
            string real = Directory.GetFiles(Path.GetDirectoryName(abs), Path.GetFileName(abs)).FirstOrDefault();
            if (real != null)
            {
                OnceFree(path + ".meta", "move", () => File.Move(real, real));
            }
        }

        // An entry for a scene's place in the Build Settings scene list, which is not a file under Assets/. Existed says
        // whether the scene was in the list before, its state is the whole list, so an undo is refused once the list
        // changed (another edit, or on Unity 6 another active build profile).
        public const string BuildScenePrefix = "BuildSettings:";

        // The entry for the whole scene list, kept before a run's first write: moving or deleting a scene changes the
        // list as a side effect, and putting the file back does not put its place in the list back. Its backup is the
        // list as JSON. Dropped at Close when the run left the list as it was, so a later list change never blocks an
        // undo of a run that did not touch it.
        public const string BuildSceneList = BuildScenePrefix;

        static string BuildSceneOf(string path)
        {
            return path.StartsWith(BuildScenePrefix, StringComparison.Ordinal) ? path.Substring(BuildScenePrefix.Length) : null;
        }

        // Set around a write that changes only the .meta of the paths kept with KeepMeta. ForceReserializeAssets hands
        // the save hook the asset path, not the .meta, and that full Keep must not copy the file after all.
        public static bool MetaOnlySaves;

        // Keep for a write that changes only the .meta (import settings): the asset file itself is not copied.
        public static void KeepMeta(string path)
        {
            ThrowIfRefused(path);
            if (Current != null)
            {
                Current.Add(path, true);
            }
        }

        // Keep for a settings file, directly under ProjectSettings/. Its own call, not Keep and so not the save hook:
        // Unity saves settings by itself, and those saves are not the run's.
        public static void KeepSettings(string path)
        {
            if (!SettingsFile.Is(path))
            {
                throw new InvalidOperationException(path + " is not a settings file");
            }
            if (RefusedInDryRun(path, "write", true))
            {
                throw new InvalidOperationException("a dry run writes nothing, " + path + " was not written");
            }
            if (Current != null && !Current.kept.Contains(path))
            {
                Current.Commit(path, staged =>
                {
                    var entry = new Entry { Path = path, Existed = true, Backup = (++Current.backups).ToString() };
                    staged.Add(entry);
                    Current.CopyIn(DotAssetPaths.Absolute(path), entry.Backup);
                    UndoCheck.AddReferences(path, false, Current.referencedBefore);
                });
            }
        }

        // The folders whose files the journal keeps, and so the only ones a restore may write or delete in, next to the
        // settings files KeepSettings takes, which a restore only overwrites (see NoSettingsEntry).
        static readonly string[] Roots = { "Assets/", "Packages/" };

        static bool UnderRoots(string path)
        {
            return Roots.Any(r => path.StartsWith(r, StringComparison.Ordinal));
        }

        // Why a journal entry's path is not one a run could have kept, or null. journal.json is a plain file: an edited
        // one must not make an undo delete or overwrite a file anywhere else.
        internal static string Foreign(string path)
        {
            if (path != null && (BuildSceneOf(path) != null || SettingsFile.Is(path)
                || (UnderRoots(path) && !Path.IsPathRooted(path) && DotAssetPaths.Unsafe(path) == null)))
            {
                return null;
            }
            return ForeignPath;
        }

        const string ForeignPath = "not a project asset path, the journal was changed by something else";

        // Why an entry for a settings file is not one KeepSettings made, or null. A restore must never delete one, nor
        // write a file Unity does not load.
        static string NoSettingsEntry(Entry e)
        {
            return SettingsFile.Is(e.Path) && (!e.Existed || e.Folder || e.HadMeta || e.MetaOnly || SettingsFile.Live(e.Path) == null) ? ForeignPath : null;
        }

        void Add(string path, bool metaOnly, UnityWrite write = UnityWrite.None)
        {
            if (string.IsNullOrEmpty(path))
            {
                return;
            }
            if (path == BuildSceneList)
            {
                KeepSceneList();
                return;
            }
            string buildScene = BuildSceneOf(path);
            if (buildScene != null)
            {
                if (!kept.Contains(path))
                {
                    KeepSceneList();
                    Commit(path, staged => staged.Add(new Entry { Path = path, Existed = EditorBuildSettings.scenes.Any(s => s.path == buildScene) }));
                }
                return;
            }
            path = DotAssetPaths.Normalize(path).TrimEnd('/');
            if (path.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
            {
                path = path.Substring(0, path.Length - 5);
                write = UnityWrite.None;
            }
            if (UnderRoots(path) && DotAssetPaths.Unsafe(path) == null)
            {
                if (write == UnityWrite.Save && !MetaOnlySaves && File.Exists(DotAssetPaths.Absolute(path)))
                {
                    ThrowIfHeld(path);
                }
                else if (write == UnityWrite.Move)
                {
                    ThrowIfMetaStays(path);
                }
                KeepSceneList();
            }
            Commit(path, staged => Stage(path, metaOnly, staged, write == UnityWrite.Move));
        }

        // Makes the copies for path and adds its entries to staged, a folder before what is in it. Changes nothing else.
        // move: Unity moves path next, and a folder only while no file in it is open.
        void Stage(string path, bool metaOnly, List<Entry> staged, bool move = false, bool inMoved = false)
        {
            // Refused, not skipped: a write the journal cannot keep must not happen. Runs check this while planning.
            string unsafePath = DotAssetPaths.Unsafe(path);
            if (unsafePath != null)
            {
                throw new InvalidOperationException(unsafePath);
            }
            if (!UnderRoots(path))
            {
                return;
            }
            string abs = DotAssetPaths.Absolute(path);
            if (kept.Contains(path))
            {
                // A full Keep after a .meta-only one adds the file, still as it was: only the .meta was written since.
                Entry earlier = metaOnly || MetaOnlySaves ? null : entries.Find(e => e.Path == path && e.MetaOnly);
                if (earlier != null)
                {
                    staged.Add(new Entry { Path = path, Existed = true, Backup = earlier.Backup, HadMeta = earlier.HadMeta });
                    CopyIn(abs, earlier.Backup);
                    UndoCheck.AddReferences(path, false, referencedBefore);
                }
                return;
            }
            var entry = new Entry { Path = path };
            staged.Add(entry);
            if (Directory.Exists(abs))
            {
                entry.Existed = true;
                entry.Folder = true;
                entry.Backup = (++backups).ToString();
                entry.HadMeta = CopyMeta(abs, entry.Backup, inMoved);
                // A folder about to be moved or deleted takes everything in it along.
                foreach (string child in Directory.GetFileSystemEntries(abs).OrderBy(c => c, StringComparer.Ordinal))
                {
                    if (!child.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
                    {
                        Stage(path + "/" + System.IO.Path.GetFileName(child), false, staged, move, move);
                    }
                }
                return;
            }
            if (File.Exists(abs))
            {
                entry.Existed = true;
                entry.Backup = (++backups).ToString();
                entry.MetaOnly = metaOnly;
                if (!metaOnly)
                {
                    CopyIn(abs, entry.Backup, inMoved);
                }
                entry.HadMeta = CopyMeta(abs, entry.Backup, inMoved);
                UndoCheck.AddReferences(path, metaOnly, referencedBefore);
            }
        }

        // Runs stage and takes its entries into the journal, all or none: a folder with one file that cannot be copied
        // gets no entry at all. With an entry it would count as kept, and the next Keep would let its delete or move
        // through with that file in no journal. Entries from before stay, also those of files in the folder.
        void Commit(string path, Action<List<Entry>> stage)
        {
            var staged = new List<Entry>();
            try
            {
                stage(staged);
                Append(staged);
            }
            catch (Exception e)
            {
                foreach (Entry s in staged.Where(s => s.Backup != null))
                {
                    DeleteBackup(s.Backup);
                    // The upgrade of a .meta-only entry shares the .meta copy with that entry, which stays.
                    if (!kept.Contains(s.Path))
                    {
                        DeleteBackup(s.Backup + ".meta");
                    }
                }
                if (entries.Count == 0)
                {
                    // The run sees an empty journal and never closes or discards it.
                    Discard();
                }
                if (!(e is DotAssetPaths.HeldException) && (e is IOException || e is UnauthorizedAccessException))
                {
                    throw new IOException((path == BuildSceneList ? "the Build Settings scene list" : path)
                        + " could not be copied into the journal (" + e.Message + "), nothing of it was written", e);
                }
                throw;
            }
            foreach (Entry s in staged)
            {
                if (kept.Add(s.Path))
                {
                    entries.Add(s);
                }
                else
                {
                    entries[entries.FindIndex(x => x.Path == s.Path)] = s;
                }
            }
        }

        // A copy left behind does no harm: no entry names it and its number is not used again.
        void DeleteBackup(string name)
        {
            string file = DotAssetPaths.Combine(Dir, name);
            try
            {
                if (File.Exists(file))
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                    File.Delete(file);
                }
            }
            catch (Exception)
            {
            }
        }

        // First in the journal, so Restore, newest first, sets the list last, once the scene files are back.
        void KeepSceneList()
        {
            if (kept.Contains(BuildSceneList))
            {
                return;
            }
            Commit(BuildSceneList, staged =>
            {
                var entry = new Entry { Path = BuildSceneList, Existed = true, Backup = (++backups).ToString() };
                staged.Add(entry);
                Directory.CreateDirectory(Dir);
                string file = DotAssetPaths.Combine(Dir, entry.Backup);
                DotAssetPaths.RetryWhileHeld(() => File.WriteAllText(file, SceneList().ToString(Newtonsoft.Json.Formatting.None)), null, heldWait);
            });
        }

        static JArray SceneList()
        {
            return new JArray(EditorBuildSettings.scenes.Select(s => (object)new JObject { ["Path"] = s.path, ["Enabled"] = s.enabled }).ToArray());
        }

        static string SceneListHash(JArray list)
        {
            string scenes = string.Join("\n", list.Select(s => (string)s["Path"] + ((bool)s["Enabled"] ? "" : " (disabled)")).ToArray());
            using (var sha = SHA1.Create())
            {
                return "scenes " + Hex(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(scenes)));
            }
        }

        // The scene list entry of a run that left the list as it was, which needs no undo.
        static bool SceneListUnchanged(string dir, string path, string backup, string now)
        {
            if (path != BuildSceneList)
            {
                return false;
            }
            try
            {
                return SceneListHash(JArray.Parse(File.ReadAllText(DotAssetPaths.Combine(dir, backup)))) == now;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // One line per entry, written after its copies, so a line always has its backup. A folder's line comes before
        // its children's, which Restore handles newest first. An entry written again replaces its earlier line.
        // A write that fails is cut off again: a recovery must not find an entry the journal dropped, nor the next line
        // glued to half of this one.
        void Append(List<Entry> added)
        {
            if (added.Count == 0)
            {
                return;
            }
            Directory.CreateDirectory(Dir);
            var text = new System.Text.StringBuilder();
            if (logLength == 0)
            {
                var header = new JObject { ["Id"] = Id, ["Seq"] = Seq, ["RunName"] = runName };
                if (TaskId != null)
                {
                    header["Task"] = TaskId;
                }
                if (caller != null)
                {
                    header["Caller"] = caller;
                }
                text.Append(header.ToString(Newtonsoft.Json.Formatting.None)).Append('\n');
            }
            foreach (Entry entry in added)
            {
                text.Append(JObject.FromObject(entry).ToString(Newtonsoft.Json.Formatting.None)).Append('\n');
            }
            byte[] bytes = new System.Text.UTF8Encoding(false).GetBytes(text.ToString());
            DotAssetPaths.RetryWhileHeld(() =>
            {
                using (var stream = new FileStream(DotAssetPaths.Combine(Dir, LogName), FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read))
                {
                    try
                    {
                        // Also what an earlier failure could not cut off.
                        stream.SetLength(logLength);
                        stream.Seek(0, SeekOrigin.End);
                        stream.Write(bytes, 0, bytes.Length);
                        stream.Flush();
                    }
                    catch (Exception)
                    {
                        stream.SetLength(logLength);
                        throw;
                    }
                }
            }, null, heldWait);
            logLength += bytes.Length;
        }

        // The queue task the run executing now serves, "headless" for a run Cli.Run started, null for a run from the
        // window. journal.log's header keeps it, so a recovered journal names the task that died.
        public static string TaskId;

        // Who started the run executing now, the wrapper's --caller (DOTASSET_CALLER), or null. The journal keeps it,
        // so UndoRun -run=last never takes another caller's run.
        public static string Caller;

        // Finalizes the journals of runs that died before Close: journal.json from the log, each path's state now as
        // After, marked Interrupted. The journal of the run executing now is left alone. Called when the queue starts
        // and before every run, so the state is taken before anyone edits those files. Returns the ids finalized.
        public static List<string> RecoverInterrupted()
        {
            var finalized = new List<string>();
            if (!Directory.Exists(Root))
            {
                return finalized;
            }
            string current = Current == null ? null : DotAssetPaths.Normalize(Current.Dir);
            var wait = new DotAssetPaths.HeldWait();
            foreach (string dir in Directory.GetDirectories(Root).Select(DotAssetPaths.Normalize))
            {
                string log = DotAssetPaths.Combine(dir, LogName);
                if (dir == current || !File.Exists(log) || File.Exists(DotAssetPaths.Combine(dir, FileName)))
                {
                    continue;
                }
                try
                {
                    string[] lines = File.ReadAllLines(log);
                    JObject header = JObject.Parse(lines[0]);
                    var list = new JArray();
                    var at = new Dictionary<string, int>(StringComparer.Ordinal);
                    for (int i = 1; i < lines.Length; i++)
                    {
                        JObject e;
                        try
                        {
                            e = JObject.Parse(lines[i]);
                        }
                        catch (Exception)
                        {
                            // The last line, cut off by the crash: its file was not written yet.
                            continue;
                        }
                        string path = (string)e["Path"];
                        e["After"] = HashToKeep(path, wait);
                        if (SceneListUnchanged(dir, path, (string)e["Backup"], (string)e["After"]))
                        {
                            continue;
                        }
                        int index;
                        if (at.TryGetValue(path, out index))
                        {
                            list[index] = e;
                        }
                        else
                        {
                            at[path] = list.Count;
                            list.Add(e);
                        }
                    }
                    var json = new JObject
                    {
                        ["Id"] = header["Id"],
                        ["Seq"] = header["Seq"] ?? 0,
                        ["RunName"] = header["RunName"],
                        ["Interrupted"] = true,
                        ["Entries"] = list,
                    };
                    if (header["Task"] != null)
                    {
                        json["Task"] = header["Task"];
                    }
                    if (header["Caller"] != null)
                    {
                        json["Caller"] = header["Caller"];
                    }
                    Json.WriteFile(DotAssetPaths.Combine(dir, FileName), json);
                    File.Delete(log);
                    finalized.Add((string)header["Id"]);
                }
                catch (Exception)
                {
                    // An unreadable log stays, pruned with its folder later.
                }
            }
            return finalized;
        }

        // alone: only while no other program has the file open, seen by the open the copy needs anyway. A folder can hold
        // thousands of files.
        void CopyIn(string abs, string name, bool alone = false)
        {
            Directory.CreateDirectory(Dir);
            if (alone)
            {
                string copy = DotAssetPaths.Combine(Dir, name);
                FileStream from = null;
                string path = DotAssetPaths.ToProjectRelative(abs);
                DotAssetPaths.WhenFree(path, "move", () => from = DotAssetPaths.OpenAlone(path));
                using (from)
                using (var to = new FileStream(copy, FileMode.Create, FileAccess.Write))
                {
                    from.CopyTo(to);
                }
                // As File.Copy leaves them, a folder's state is told by its write times.
                File.SetLastWriteTimeUtc(copy, File.GetLastWriteTimeUtc(abs));
                File.SetAttributes(copy, File.GetAttributes(abs));
                return;
            }
            DotAssetPaths.RetryWhileHeld(() => File.Copy(abs, DotAssetPaths.Combine(Dir, name), true), null, heldWait);
        }

        bool CopyMeta(string abs, string name, bool alone = false)
        {
            if (!File.Exists(abs + ".meta"))
            {
                return false;
            }
            CopyIn(abs + ".meta", name + ".meta", alone);
            return true;
        }

        // Writes journal.json with each file's state after the run and returns its path.
        public string Close()
        {
            Directory.CreateDirectory(Dir);
            var wait = new DotAssetPaths.HeldWait();
            foreach (Entry e in entries)
            {
                e.After = HashToKeep(e.Path, wait);
            }
            entries.RemoveAll(e => SceneListUnchanged(Dir, e.Path, e.Backup, e.After));
            UndoCheck.NoteBroken(Dir, referencedBefore);
            string file = DotAssetPaths.Combine(Dir, FileName);
            var json = new JObject
            {
                ["Id"] = Id,
                ["Seq"] = Seq,
                ["RunName"] = runName,
                ["Entries"] = new JArray(entries.Select(e => (object)JObject.FromObject(e)).ToArray()),
            };
            if (caller != null)
            {
                json["Caller"] = caller;
            }
            if (rollbackIncomplete)
            {
                json["RollbackIncomplete"] = true;
            }
            Json.WriteFile(file, json);
            File.Delete(DotAssetPaths.Combine(Dir, LogName));
            lastClosed = Dir;
            Prune(Root, MaxBytes);
            return file;
        }

        // Close, with a warning instead of an exception: the journal.log stays then, and the next run finishes it as
        // interrupted. The path of journal.json, or null.
        public string TryClose(RunLog log)
        {
            SaveSceneList(log);
            try
            {
                return Close();
            }
            catch (Exception e)
            {
                log.Warn("the journal could not be closed (" + e.Message + "), the next run finishes it as interrupted");
                return null;
            }
        }

        // EditorBuildSettings.scenes, a moved or deleted scene and an undo change the Build Settings in memory only.
        // Writes them once the run is over, unless they held unsaved changes before it. Not a file entry of its own: the
        // journal has the scene list, and an undo sets that and comes through here too.
        void SaveSceneList(RunLog log)
        {
            if (!SettingsFile.IsDirty(SettingsFile.BuildSettings))
            {
                return;
            }
            if (buildSettingsWereDirty)
            {
                if (log != null)
                {
                    log.Info("the Build Settings had unsaved changes before the run and are left unsaved. " + OpenWork.SaveHow(SettingsFile.BuildSettings));
                }
                return;
            }
            try
            {
                SettingsFile.SaveLive(SettingsFile.BuildSettings);
            }
            catch (Exception e)
            {
                if (log != null)
                {
                    log.Warn("the Build Settings changed in the editor but could not be saved (" + e.Message + "), Unity saves them with the project");
                }
            }
        }

        // Restores what the run wrote. With everything back the journal is dropped and null returned. When a path was
        // blocked or failed, the journal is closed instead, every path as it is now, so UndoRun can finish the
        // rollback later: problems holds "path: reason" and the path of journal.json is returned.
        public string RollBack(RunLog log, out List<string> problems)
        {
            problems = Restore(Dir, entries, log, true);
            if (problems.Count > 0)
            {
                rollbackIncomplete = true;
                return TryClose(log);
            }
            SaveSceneList(log);
            try
            {
                DeleteDir(Dir);
            }
            catch (Exception)
            {
                // A journal left behind is pruned later.
            }
            return null;
        }

        // True when no path of the run changed: each file it kept still has the bytes of its backup, and each path it
        // would have created is still absent. The scene list every journal keeps first counts when it is as it was, as
        // at Close. A folder or one scene's Build Settings entry never counts as unchanged here.
        public bool NothingWritten()
        {
            return entries.All(e => SceneListUnchanged(Dir, e.Path, e.Backup, Hash(e.Path))
                || (e.Existed ? AlreadyBack(Dir, e) : !e.Folder && BuildSceneOf(e.Path) == null && Hash(e.Path) == "absent"));
        }

        // Drops the journal of a run that wrote nothing, there is nothing to undo.
        public void Discard()
        {
            // A scene moved and moved back leaves the list as it was, but marked unsaved.
            SaveSceneList(null);
            try
            {
                if (Directory.Exists(Dir))
                {
                    DeleteDir(Dir);
                }
            }
            catch (Exception)
            {
                // A journal left behind is pruned later.
            }
        }

        // A backup keeps the read-only attribute of the file it copies, which Directory.Delete refuses.
        static void DeleteDir(string dir)
        {
            foreach (string file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }
            Directory.Delete(dir, true);
        }

        // Puts entries back as they were before their run, newest first. Nothing is restored when any path is
        // Blocked, and the first path that fails stops the rest, so a move is not left half undone without notice. A
        // file still as it was before the run is left as it is, read-only or open or not.
        // With partly, for a rollback, a run that only rewrote files gets every file back that is not Blocked, each is
        // whole on its own. Not a run that made, moved or deleted something: an open scene it saved may use a file it made,
        // and half a move is two files with one GUID.
        // A scene the run saved while it is open stays blocked. Unity has no safe way to give the loaded scene its old
        // file: loading it again drops the user's undo and closes Prefab Mode, and an undo does not write the same bytes.
        // Returns "path: reason" per blocked path or for the failure, empty when every path is back.
        public static List<string> Restore(string dir, List<Entry> list, RunLog log, bool partly = false)
        {
            var problems = new List<string>();
            var left = new HashSet<Entry>();
            foreach (Entry e in list)
            {
                // Foreign first: AlreadyBack reads the file.
                string blocked = Foreign(e.Path) ?? NoSettingsEntry(e) ?? (OpenButBack(dir, e) ? null : Blocked(e.Path, !AlreadyBack(dir, e), e.MetaOnly));
                if (blocked != null)
                {
                    left.Add(e);
                    problems.Add(e.Path + ": " + blocked);
                }
            }
            if (problems.Count > 0 && !(partly && list.All(Rewritten)))
            {
                log.Info("restored nothing, " + problems.Count + " of " + list.Count + " journaled path(s) blocked");
                return partly ? problems.Select(p => p + ". Until then every path is as the run left it").ToList() : problems;
            }
            var reimport = new List<string>();
            int restored = 0;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                Entry e = list[i];
                if (left.Contains(e))
                {
                    continue;
                }
                string buildScene = BuildSceneOf(e.Path);
                if (e.Path == BuildSceneList)
                {
                    Keep(e.Path);
                    JArray before = JArray.Parse(File.ReadAllText(DotAssetPaths.Combine(dir, e.Backup)));
                    if (SceneListHash(before) != Hash(BuildSceneList))
                    {
                        EditorBuildSettings.scenes = before.Select(s => new EditorBuildSettingsScene((string)s["Path"], (bool)s["Enabled"])).ToArray();
                    }
                    restored++;
                    continue;
                }
                if (buildScene != null)
                {
                    Keep(e.Path);
                    var scenes = EditorBuildSettings.scenes.ToList();
                    if (!e.Existed)
                    {
                        scenes.RemoveAll(s => s.path == buildScene);
                    }
                    else if (!scenes.Any(s => s.path == buildScene))
                    {
                        scenes.Add(new EditorBuildSettingsScene(buildScene, true));
                    }
                    EditorBuildSettings.scenes = scenes.ToArray();
                    restored++;
                    continue;
                }
                if (SettingsFile.Is(e.Path))
                {
                    // Unity does not reload a settings file, so its memory is put back here, before the scene list,
                    // which comes last, is compared.
                    int input = SettingsFile.InputHandler();
                    try
                    {
                        if (AlreadyBack(dir, e))
                        {
                            SettingsFile.Reload(e.Path);
                        }
                        else
                        {
                            KeepSettings(e.Path);
                            SettingsFile.Restore(DotAssetPaths.Combine(dir, e.Backup), e.Path);
                        }
                    }
                    catch (Exception ex)
                    {
                        problems.Add(e.Path + ": " + ex.Message);
                        break;
                    }
                    if (SettingsFile.InputHandler() != input)
                    {
                        log.Warn(SettingsFile.InputHandlerNote);
                    }
                    restored++;
                    continue;
                }
                if (AlreadyBack(dir, e))
                {
                    // Imported again all the same: a failed save can leave the editor's copy changed. Not under an open
                    // scene or Prefab Mode, their session took the changes back itself.
                    if (!OpenButBack(dir, e))
                    {
                        reimport.Add(e.Path);
                    }
                    restored++;
                    continue;
                }
                string abs = DotAssetPaths.Absolute(e.Path);
                string problem = null;
                try
                {
                    Keep(e.Path);
                    if (!e.Existed)
                    {
                        // The .meta goes only with its file. A file another program holds keeps its GUID for a retry.
                        if ((File.Exists(abs) || Directory.Exists(abs)) && !AssetDatabase.DeleteAsset(e.Path))
                        {
                            DotAssetPaths.RetryWhileHeld(() =>
                            {
                                if ((File.Exists(abs) || Directory.Exists(abs)) && !FileUtil.DeleteFileOrDirectory(abs))
                                {
                                    throw new IOException("could not be deleted");
                                }
                            }, null);
                            FileUtil.DeleteFileOrDirectory(abs + ".meta");
                        }
                        if (File.Exists(abs) || Directory.Exists(abs))
                        {
                            problem = "could not be deleted";
                        }
                    }
                    else
                    {
                        if (e.Folder)
                        {
                            Directory.CreateDirectory(abs);
                        }
                        else
                        {
                            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(abs));
                            if (!e.MetaOnly)
                            {
                                DotAssetPaths.RetryWhileHeld(() => File.Copy(DotAssetPaths.Combine(dir, e.Backup), abs, true), abs);
                            }
                            reimport.Add(e.Path);
                        }
                        // A delete can leave a .meta another program holds, which nobody can write over.
                        if (e.HadMeta && !SameBytes(abs + ".meta", DotAssetPaths.Combine(dir, e.Backup + ".meta")))
                        {
                            DotAssetPaths.RetryWhileHeld(() => File.Copy(DotAssetPaths.Combine(dir, e.Backup + ".meta"), abs + ".meta", true), abs + ".meta");
                        }
                    }
                }
                catch (Exception ex)
                {
                    problem = ex.Message;
                }
                if (problem != null)
                {
                    // Deleted or moved away by the run, and not back: say so, a move's other half may be deleted already.
                    bool missing = e.Existed && !File.Exists(abs) && !Directory.Exists(abs);
                    problems.Add(e.Path + ": " + problem + (missing ? ", it is missing from disk until the run is undone" : string.Empty));
                    break;
                }
                restored++;
            }
            AssetDatabase.Refresh();
            foreach (string path in reimport)
            {
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            }
            if (reimport.Count > 0)
            {
                TextLinks.Reimport(TextLinks.UsersOf(reimport, reimport, log), "it links to a restored file", log);
            }
            log.Info("restored " + restored + " of " + list.Count + " journaled path(s)" + (problems.Count > left.Count ? ", stopped at the first failure" : string.Empty)
                + (left.Count > 0 ? ", " + left.Count + " blocked" : string.Empty));
            return problems.Count == left.Count ? problems.Select(p => p + ". Until then it is as the run left it, every other path is back").ToList() : problems;
        }

        // A file the run only wrote over, or the scene list, and still in its place.
        static bool Rewritten(Entry e)
        {
            return e.Path == BuildSceneList
                || (e.Existed && !e.Folder && BuildSceneOf(e.Path) == null && File.Exists(DotAssetPaths.Absolute(e.Path)));
        }

        // A scene open in the editor, or the prefab in Prefab Mode, whose file is as it was before the run: there is nothing
        // to restore, so it blocks nothing.
        internal static bool OpenButBack(string dir, Entry e)
        {
            Scene scene = SceneManager.GetSceneByPath(e.Path);
            PrefabStage stage = PrefabStageUtility.GetCurrentPrefabStage();
            return ((scene.IsValid() && scene.isLoaded) || (stage != null && stage.assetPath == e.Path)) && AlreadyBack(dir, e);
        }

        // Why path cannot be restored now, or null: a scene open in the editor or the prefab in Prefab Mode, at path or
        // inside it when path is a folder. Unity would write its loaded copy back, or lose it with the folder. Also a
        // read-only file there, which would stop the restore with half the paths back, unless readOnly is false. With
        // metaOnly only the .meta counts, the restore never writes the file itself.
        public static string Blocked(string path, bool readOnly = true, bool metaOnly = false)
        {
            string foreign = Foreign(path);
            if (foreign != null)
            {
                return foreign;
            }
            var roots = new[] { path };
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                if (scene.isLoaded && !string.IsNullOrEmpty(scene.path) && AssetScan.Under(scene.path, roots))
                {
                    return (scene.path == path ? string.Empty : "holds " + scene.path + ", ")
                        + "open in the editor, Unity would write its loaded copy back. Close the scene first, or open another one with --open-scene";
                }
            }
            PrefabStage stage = PrefabStageUtility.GetCurrentPrefabStage();
            if (stage != null && AssetScan.Under(stage.assetPath, roots))
            {
                return (stage.assetPath == path ? string.Empty : "holds " + stage.assetPath + ", ") + "open in Prefab Mode. Close it first";
            }
            if (readOnly && BuildSceneOf(path) == null)
            {
                string abs = DotAssetPaths.Absolute(path);
                string held = metaOnly ? ReadOnlyOnDisk(abs + ".meta") : ReadOnlyOnDisk(abs);
                if (held != null)
                {
                    return (held == path ? string.Empty : "holds " + held + ", ") + "read-only on disk. Clear the attribute first";
                }
            }
            return null;
        }

        // True when restoring the file entry would copy only the bytes already there: the run kept it but never wrote
        // it, as when that write failed on a read-only file, or an undo that stopped partway already put it back. Restore
        // skips it, a read-only copy would refuse the copy.
        internal static bool AlreadyBack(string dir, Entry e)
        {
            if (!e.Existed || e.Folder || BuildSceneOf(e.Path) != null)
            {
                return false;
            }
            string abs = DotAssetPaths.Absolute(e.Path);
            if (!e.MetaOnly && !SameBytes(abs, DotAssetPaths.Combine(dir, e.Backup)))
            {
                return false;
            }
            return !e.HadMeta || SameBytes(abs + ".meta", DotAssetPaths.Combine(dir, e.Backup + ".meta"));
        }

        static bool SameBytes(string a, string b)
        {
            try
            {
                if (!File.Exists(a) || !File.Exists(b) || new FileInfo(a).Length != new FileInfo(b).Length)
                {
                    return false;
                }
                // Read through AddFile, which shares the file: one another program still holds for writing reads too.
                return FileSha(a) == FileSha(b);
            }
            catch (Exception)
            {
                // Unreadable counts as different, which restores it as before.
                return false;
            }
        }

        // The project path of a read-only file at abs, its .meta, or a file under it when abs is a folder, or null.
        // Restoring would stop at it with half the paths back.
        static string ReadOnlyOnDisk(string abs)
        {
            try
            {
                var files = new List<string> { abs, abs + ".meta" };
                if (Directory.Exists(abs))
                {
                    files.AddRange(Directory.GetFiles(abs, "*", SearchOption.AllDirectories));
                }
                foreach (string file in files)
                {
                    if (File.Exists(file) && (File.GetAttributes(file) & FileAttributes.ReadOnly) != 0)
                    {
                        return DotAssetPaths.ToProjectRelative(file);
                    }
                }
            }
            catch (Exception)
            {
                // A folder that cannot be listed fails in the restore itself, with its reason.
            }
            return null;
        }

        // A path that could not be read hashes to "unreadable: <reason>". It never counts as unchanged, not even
        // against itself.
        public const string Unreadable = "unreadable";

        // Journals before 0.10.1 gave every folder this hash, whatever was in it. Now it starts a folder's hash.
        public const string LegacyFolder = "folder";

        // The file and its .meta as one hash, "folder <hash>" or "absent". For a Build Settings entry, the scene list.
        // Never throws.
        public static string Hash(string path)
        {
            try
            {
                return HashNow(path);
            }
            catch (Exception e)
            {
                return Unreadable + ": " + e.Message;
            }
        }

        // Hash for an After, which stays: a file held for a moment would refuse the undo for ever, so this waits for it.
        // wait is shared by all paths of one journal, past it a held file is unreadable at its first try.
        static string HashToKeep(string path, DotAssetPaths.HeldWait wait)
        {
            string hash = null;
            try
            {
                DotAssetPaths.RetryWhileHeld(() => hash = HashNow(path), null, wait);
                return hash;
            }
            catch (Exception e)
            {
                return Unreadable + ": " + e.Message;
            }
        }

        static string HashNow(string path)
        {
            if (BuildSceneOf(path) != null)
            {
                return SceneListHash(SceneList());
            }
            string abs = DotAssetPaths.Absolute(path);
            if (Directory.Exists(abs))
            {
                return FolderHash(abs);
            }
            if (!File.Exists(abs))
            {
                return "absent";
            }
            using (var sha = SHA1.Create())
            {
                AddFile(sha, abs);
                AddFile(sha, abs + ".meta");
                sha.TransformFinalBlock(new byte[0], 0, 0);
                return Hex(sha.Hash);
            }
        }

        // The relative path, length and last write time of every file under the folder, and the folder's own .meta.
        // Size and time stand for content, as in git's index: reading every file of a large folder costs too much at
        // each close and undo. A false "changed" only refuses an undo, the safe direction.
        static string FolderHash(string abs)
        {
            string root = abs.TrimEnd('/', '\\');
            var lines = new List<string>();
            foreach (string file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
            {
                var info = new FileInfo(file);
                lines.Add(DotAssetPaths.Normalize(file.Substring(root.Length + 1)) + " " + info.Length + " " + info.LastWriteTimeUtc.Ticks);
            }
            lines.Sort(StringComparer.Ordinal);
            using (var sha = SHA1.Create())
            {
                byte[] list = System.Text.Encoding.UTF8.GetBytes(string.Join("\n", lines.ToArray()));
                sha.TransformBlock(list, 0, list.Length, null, 0);
                AddFile(sha, root + ".meta");
                sha.TransformFinalBlock(new byte[0], 0, 0);
                return LegacyFolder + " " + Hex(sha.Hash);
            }
        }

        static string FileSha(string abs)
        {
            using (var sha = SHA1.Create())
            {
                AddFile(sha, abs);
                sha.TransformFinalBlock(new byte[0], 0, 0);
                return Hex(sha.Hash);
            }
        }

        // Streams the file into the hash, nothing when it does not exist. Shares the file, so a writer holding it open
        // does not stop the read.
        static void AddFile(HashAlgorithm sha, string abs)
        {
            if (!File.Exists(abs))
            {
                return;
            }
            using (var stream = new FileStream(abs, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    sha.TransformBlock(buffer, 0, read, null, 0);
                }
            }
        }

        static string Hex(byte[] bytes)
        {
            return BitConverter.ToString(bytes).Replace("-", string.Empty);
        }

        // A save after the run (SceneSettle) changed path again. Its new state is what an undo must find, for the
        // path and for every journaled folder it lies in.
        public static void Rehash(string path)
        {
            if (lastClosed == null)
            {
                return;
            }
            string file = DotAssetPaths.Combine(lastClosed, FileName);
            JObject json = Load(file);
            if (json == null)
            {
                return;
            }
            bool changed = false;
            var wait = new DotAssetPaths.HeldWait();
            foreach (JToken e in json["Entries"] ?? new JArray())
            {
                string entry = (string)e["Path"];
                if (entry == path || path.StartsWith(entry + "/", StringComparison.Ordinal))
                {
                    e["After"] = HashToKeep(entry, wait);
                    changed = true;
                }
            }
            if (changed)
            {
                Json.WriteFile(file, json);
            }
        }

        // The journal folder for id, or for the newest journal when id is "last". Null when there is none.
        public static string Find(string id)
        {
            if (!Directory.Exists(Root))
            {
                return null;
            }
            RecoverInterrupted();
            if (id == "last")
            {
                return Newest(Directory.GetDirectories(Root).Select(DotAssetPaths.Normalize)
                    .Where(d => File.Exists(DotAssetPaths.Combine(d, FileName)))).FirstOrDefault();
            }
            string dir = DotAssetPaths.Combine(Root, id);
            return File.Exists(DotAssetPaths.Combine(dir, FileName)) ? dir : null;
        }

        // The id of the Interrupted journal the queue task taskId left, or null. Matched by task, not by run name,
        // so a crashed headless run of the same name is never taken for it.
        public static string InterruptedOf(string taskId)
        {
            if (string.IsNullOrEmpty(taskId) || !Directory.Exists(Root))
            {
                return null;
            }
            foreach (string dir in Newest(Directory.GetDirectories(Root).Select(DotAssetPaths.Normalize)))
            {
                JObject json = Load(DotAssetPaths.Combine(dir, FileName));
                if (json != null && (bool?)json["Interrupted"] == true && (string)json["Task"] == taskId)
                {
                    return (string)json["Id"];
                }
            }
            return null;
        }

        public static JObject Load(string file)
        {
            try
            {
                return JObject.Parse(File.ReadAllText(file));
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static List<Entry> EntriesOf(JObject json)
        {
            return (json["Entries"] ?? new JArray()).Select(e => e.ToObject<Entry>()).ToList();
        }

        // A journal with work left to undo, an interrupted run or a rollback that could not finish, is kept past the
        // cap until UndoRun has undone it.
        static bool WorkLeft(string dir)
        {
            JObject json = Load(DotAssetPaths.Combine(dir, FileName));
            return json != null && json["UndoneBy"] == null
                && ((bool?)json["Interrupted"] == true || (bool?)json["RollbackIncomplete"] == true);
        }

        // Deletes the oldest journals under root: those past KeepJournals, then, while the rest take more than
        // maxBytes, those past MinJournals. Sizes are only looked at when there are more than MinJournals.
        internal static void Prune(string root, long maxBytes)
        {
            List<string> dirs = Newest(Directory.GetDirectories(root)).ToList();
            List<string> kept = dirs.Take(KeepJournals).ToList();
            kept.AddRange(dirs.Skip(KeepJournals).Where(d => WorkLeft(d) || !TryDelete(d)));
            if (kept.Count <= MinJournals)
            {
                return;
            }
            List<long> sizes = kept.Select(SizeOf).ToList();
            long total = sizes.Sum();
            for (int i = kept.Count - 1; i >= MinJournals && total > maxBytes; i--)
            {
                if (!WorkLeft(kept[i]) && TryDelete(kept[i]))
                {
                    total -= sizes[i];
                }
            }
        }

        static bool TryDelete(string dir)
        {
            try
            {
                DeleteDir(dir);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // The bytes of a journal's files, 0 when they cannot be listed. Kept in the journal once it is finished, so
        // later runs do not list its files again.
        static long SizeOf(string dir)
        {
            try
            {
                string cache = DotAssetPaths.Combine(dir, SizeName);
                long size;
                if (File.Exists(cache) && long.TryParse(File.ReadAllText(cache), out size))
                {
                    return size;
                }
                size = new DirectoryInfo(dir).GetFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
                if (File.Exists(DotAssetPaths.Combine(dir, FileName)))
                {
                    File.WriteAllText(cache, size.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
                return size;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        // Every journal that can be read, newest first.
        internal static List<JObject> AllNewestFirst()
        {
            return Newest(Directory.GetDirectories(Root).Select(DotAssetPaths.Normalize))
                .Select(d => Load(DotAssetPaths.Combine(d, FileName))).Where(j => j != null).ToList();
        }

        // Journal folders newest first: by Seq, then by name for journals of the same Seq (those from before 0.9.5).
        static IEnumerable<string> Newest(IEnumerable<string> dirs)
        {
            return dirs.Select(d => new { Dir = d, Seq = SeqOf(d) })
                .OrderByDescending(x => x.Seq).ThenByDescending(x => x.Dir, StringComparer.Ordinal).Select(x => x.Dir);
        }

        // A journal's Seq, read from the first properties of journal.json or the log's header without parsing the
        // entries. 0 when it has none.
        static long SeqOf(string dir)
        {
            foreach (string name in new[] { FileName, LogName })
            {
                string file = DotAssetPaths.Combine(dir, name);
                if (!File.Exists(file))
                {
                    continue;
                }
                try
                {
                    using (var reader = new Newtonsoft.Json.JsonTextReader(new StreamReader(
                        new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))))
                    {
                        while (reader.Read())
                        {
                            if (reader.Depth == 1 && reader.TokenType == Newtonsoft.Json.JsonToken.PropertyName)
                            {
                                if ((string)reader.Value == "Seq")
                                {
                                    reader.Read();
                                    return Convert.ToInt64(reader.Value, System.Globalization.CultureInfo.InvariantCulture);
                                }
                                if ((string)reader.Value == "Entries")
                                {
                                    break;
                                }
                            }
                        }
                    }
                }
                catch (Exception)
                {
                }
                return 0;
            }
            return 0;
        }
    }

    // Every AssetDatabase write during a writing run passes through here first, so the journal keeps the file as it was.
    // During a dry run the same writes are refused: saves dropped, moves and deletes failed, creates removed afterwards.
    // A path the journal cannot keep is refused the same way. An exception would only be logged by Unity, which may go on
    // with the write. Outside a run every call here does nothing, so the user's own saves are left to Unity.
    public sealed class JournalHook : AssetModificationProcessor
    {
        static string[] OnWillSaveAssets(string[] paths)
        {
            if (RunJournal.InDryRun)
            {
                return paths.Where(p => !RunJournal.SaveRefusedInDryRun(p)).ToArray();
            }
            // Import settings arrive as the .meta alone, the asset file is not written.
            return paths.Where(p => Kept(p, p.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))).ToArray();
        }

        // False, with the reason logged as Unity logs an exception, when the journal cannot keep path.
        static bool Kept(string path, bool metaOnly = false, RunJournal.UnityWrite write = RunJournal.UnityWrite.Save)
        {
            try
            {
                if (metaOnly)
                {
                    RunJournal.KeepMeta(path);
                }
                else
                {
                    RunJournal.Keep(path, write);
                }
                return true;
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogException(e);
                return false;
            }
        }

        static void OnWillCreateAsset(string path)
        {
            if (RunJournal.InDryRun)
            {
                RunJournal.CreateInDryRun(path);
                return;
            }
            RunJournal.Keep(path);
        }

        static AssetMoveResult OnWillMoveAsset(string from, string to)
        {
            if (RunJournal.RefusedInDryRun(from, "move") || RunJournal.RefusedInDryRun(to, "move to"))
            {
                return AssetMoveResult.FailedMove;
            }
            return Kept(from, false, RunJournal.UnityWrite.Move) && Kept(to) ? AssetMoveResult.DidNotMove : AssetMoveResult.FailedMove;
        }

        static AssetDeleteResult OnWillDeleteAsset(string path, RemoveAssetOptions options)
        {
            if (RunJournal.RefusedInDryRun(path, "delete"))
            {
                return AssetDeleteResult.FailedDelete;
            }
            return Kept(path, false, RunJournal.UnityWrite.None) ? AssetDeleteResult.DidNotDelete : AssetDeleteResult.FailedDelete;
        }
    }
}
