using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using UnityEngine;

namespace DotAsset
{
    // Everything DotAsset writes lives under <Project>/Library/DotAsset, which version control ignores.
    //   Export/   export JSON, one timestamped file per asset per run, the newest KeepExportsPerAsset kept
    //   Audit/    audit reports and their fix specs, the newest KeepReportsPerAudit per audit kept
    //   Logs/     one log per run
    //   Queue/    task queue between the wrapper and the open editor, see TaskQueueProtocol
    public static class DotAssetPaths
    {
        public static string ProjectRoot
        {
            get { return Normalize(Path.GetDirectoryName(Application.dataPath)); }
        }

        public static string Root
        {
            get { return Combine(ProjectRoot, "Library/DotAsset"); }
        }

        public static string ExportRoot
        {
            get { return Combine(Root, "Export"); }
        }

        public static string AuditRoot
        {
            get { return Combine(Root, "Audit"); }
        }

        public static string LogRoot
        {
            get { return Combine(Root, "Logs"); }
        }

        // UTC, like ExportedUtc inside the file. Names written before 0.12.0 carry local time.
        public static string Timestamp()
        {
            return DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        }

        // Newest first by write time, then by name. A name alone misleads: one written before 0.12.0 carries local
        // time, which east of UTC sorts after the UTC names written in the hours since.
        public static IEnumerable<FileInfo> NewestFirst(IEnumerable<FileInfo> files)
        {
            return files.OrderByDescending(f => f.LastWriteTimeUtc).ThenByDescending(f => f.Name, StringComparer.Ordinal);
        }

        public static string Normalize(string path)
        {
            return string.IsNullOrEmpty(path) ? path : path.Replace('\\', '/');
        }

        // Why a project path cannot be journaled as given, or null. A "." or ".." segment names another file than the
        // one the run checked, and "assets/" is not the "Assets/" the journal keeps, though Windows opens it.
        public static string Unsafe(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return null;
            }
            string[] parts = Normalize(path).Split('/');
            if (parts.Any(p => p == "." || p == ".."))
            {
                return path + " has a \".\" or \"..\" segment, give the path without one";
            }
            foreach (string root in new[] { "Assets", "Packages" })
            {
                if (parts[0] != root && string.Equals(parts[0], root, StringComparison.OrdinalIgnoreCase))
                {
                    return path + " starts with " + parts[0] + "/, write it " + root + "/";
                }
            }
            return null;
        }

        // Why a writing run other than EditProjectSettings cannot take a path, or null. Unity keeps a settings file in
        // memory: a save writes nothing and the change reaches disk when Unity closes, after the run reported and with no
        // journal to undo it. SettingsFile writes one.
        public static string UnderProjectSettings(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return null;
            }
            string relative = ToProjectRelative(path);
            bool under = string.Equals(relative, "ProjectSettings", StringComparison.OrdinalIgnoreCase)
                || relative.StartsWith("ProjectSettings/", StringComparison.OrdinalIgnoreCase);
            return under
                ? path + " is under ProjectSettings/, which only EditProjectSettings writes"
                : null;
        }

        public static string Combine(string a, string b)
        {
            return Normalize(Path.Combine(a, b));
        }

        // Turns a project-relative path into an absolute one, leaves absolute paths alone.
        public static string Absolute(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return path;
            }
            path = Normalize(path);
            return Path.IsPathRooted(path) ? path : Combine(ProjectRoot, path);
        }

        // Export/<AssetPath>_<timestamp>.json, e.g. Export/Assets/Prefabs/Player.prefab_20261023-201500.json
        // Two exports of the same asset in the same second get a -2, -3 suffix instead of overwriting.
        public static string ExportFileFor(string assetPath, string outDir)
        {
            return ExportFileNamed(Normalize(assetPath), outDir);
        }

        // Export/<name>_<timestamp>.json for exports not tied to one asset.
        public static string ExportFileNamed(string name, string outDir)
        {
            string root = string.IsNullOrEmpty(outDir) ? ExportRoot : Absolute(outDir);
            return Unique(Combine(root, name + "_" + Timestamp()), ".json");
        }

        // The picture of one view beside its export: Player.prefab_20261023-201500_front.png
        internal static string PictureFile(string exportFile, string view)
        {
            return Path.ChangeExtension(exportFile, null) + "_" + view + ".png";
        }

        public static string AuditReportFile(string runName, string explicitPath)
        {
            if (!string.IsNullOrEmpty(explicitPath))
            {
                return Absolute(explicitPath);
            }
            return Unique(Combine(AuditRoot, runName + "_" + Timestamp()), ".json");
        }

        // Every run writes a new timestamped file, so a busy project would collect them without end. Default-location
        // exports keep the newest KeepExportsPerAsset per asset, audit reports the newest KeepReportsPerAudit per audit
        // (with their fix specs). A folder given with -outdir or a path given with -report is the caller's, never pruned.
        public const int KeepExportsPerAsset = 10;
        public const int KeepReportsPerAudit = 20;

        // Deletes older files that differ from newFile only by timestamp, keeping the newest keep of them.
        public static void PruneOlder(string newFile, int keep)
        {
            try
            {
                string dir = Path.GetDirectoryName(newFile);
                string name = Path.GetFileName(newFile);
                var stamped = new Regex(@"^(.*)_\d{8}-\d{6}(-\d+)?\.json$");
                Match m = stamped.Match(name);
                if (string.IsNullOrEmpty(dir) || !m.Success || !Directory.Exists(dir))
                {
                    return;
                }
                var sibling = new Regex("^" + Regex.Escape(m.Groups[1].Value) + @"_\d{8}-\d{6}(-\d+)?\.json$");
                var old = NewestFirst(new DirectoryInfo(dir).GetFiles("*.json").Where(f => sibling.IsMatch(f.Name))).Skip(keep);
                foreach (FileInfo f in old)
                {
                    // Its pictures first: one that another program holds keeps the JSON, and both go the next time.
                    string pictures = Path.ChangeExtension(f.Name, null) + "_";
                    foreach (FileInfo picture in f.Directory.GetFiles("*.png").Where(p => p.Name.StartsWith(pictures, StringComparison.Ordinal)))
                    {
                        picture.Delete();
                    }
                    f.Delete();
                    // An audit report's fix spec goes with it.
                    string fix = Path.ChangeExtension(f.FullName, null) + ".fix.json";
                    if (File.Exists(fix))
                    {
                        File.Delete(fix);
                    }
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        static string Unique(string stem, string extension)
        {
            string candidate = stem + extension;
            int n = 2;
            while (File.Exists(candidate))
            {
                candidate = stem + "-" + n.ToString(CultureInfo.InvariantCulture) + extension;
                n++;
            }
            return candidate;
        }

        public static void EnsureParent(string filePath)
        {
            string dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
        }

        // UTF-8 without BOM through a temp file and File.Replace, so a reader or a crash sees the old file or the new
        // one, never a half-written one. Unity ignores .tmp files, so one left in Assets/ by a crash is never imported.
        public static void ReplaceText(string path, string text)
        {
            if (RunJournal.RefusedInDryRun(path, "write"))
            {
                throw new InvalidOperationException("a dry run writes nothing, " + path + " was not written");
            }
            EnsureParent(path);
            ReplaceFile(path, tmp => File.WriteAllText(tmp, text, new System.Text.UTF8Encoding(false)));
        }

        // The same for any content: writeTmp writes it to the temp file it is given. Checks nothing, SettingsFile calls
        // it after RunJournal.KeepSettings.
        internal static void ReplaceFile(string path, Action<string> writeTmp)
        {
            string tmp = path + ".tmp";
            try
            {
                writeTmp(tmp);
                RetryWhileHeld(() =>
                {
                    // Asked on every try, a failed replace can leave no destination.
                    if (File.Exists(path))
                    {
                        File.Replace(tmp, path, null);
                    }
                    else
                    {
                        File.Move(tmp, path);
                    }
                }, path, RunJournal.WaitFor(path));
            }
            finally
            {
                // Gone after a replace or move, left only when one failed.
                if (File.Exists(tmp))
                {
                    File.Delete(tmp);
                }
            }
        }

        // What several calls of RetryWhileHeld may wait together, so many held files do not add up to minutes. Only a
        // wait in vain counts: the short holds of a virus scanner on a large migration do not use it up.
        internal sealed class HeldWait
        {
            // 5 s in waits of 50 ms.
            public int Left = 100;
        }

        // How often RetryWhileHeld tries, 50 ms apart. A test that holds a file on purpose sets less.
        internal static int Tries = 40;

        // Runs a write to path again while a virus scanner or a sync client holds a file, about 2 s in all, less when
        // the shared wait runs out. A read-only destination stays one and a missing file stays missing, both throw at
        // once. With path null, for a read or a copy into the journal, read-only does not matter and the last
        // exception is thrown as it came.
        internal static void RetryWhileHeld(Action write, string path, HeldWait wait = null)
        {
            int waited = 0;
            for (int tried = 1;; tried++)
            {
                try
                {
                    write();
                    if (wait != null)
                    {
                        wait.Left += waited;
                    }
                    return;
                }
                catch (Exception e) when ((e is IOException || e is UnauthorizedAccessException)
                    && !(e is FileNotFoundException) && !(e is DirectoryNotFoundException) && (path == null || !IsReadOnly(path)))
                {
                    if (tried == Tries || (wait != null && wait.Left <= 0))
                    {
                        if (path == null)
                        {
                            throw;
                        }
                        string message = "could not write " + path + ", another program holds it: " + e.Message;
                        if (e is IOException)
                        {
                            throw new IOException(message, e);
                        }
                        throw new UnauthorizedAccessException(message, e);
                    }
                    if (wait != null)
                    {
                        wait.Left--;
                        waited++;
                    }
                    Thread.Sleep(50);
                }
            }
        }

        // Another program holds a file Unity is about to replace or move.
        internal sealed class HeldException : IOException
        {
            public HeldException(string path, string action, Exception e)
                : base("Unity could not " + action + " " + path + ", another program holds it: " + e.Message)
            {
            }
        }

        // Runs use on a project file, which throws while another program holds it, with the waits of RetryWhileHeld.
        // Unity keeps some files it loaded open itself, those it lets go when asked.
        internal static void WhenFree(string path, string action, Action use)
        {
            bool released = false;
            try
            {
                RetryWhileHeld(() =>
                {
                    try
                    {
                        use();
                    }
                    catch (IOException) when (!released)
                    {
                        released = true;
                        UnityEditor.AssetDatabase.ReleaseCachedFileHandles();
                        use();
                    }
                }, null, RunJournal.WaitFor(path));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                throw new HeldException(path, action, e);
            }
        }

        // Works only while nobody else has the file open, not even a reader that shares everything: Unity replaces a
        // file by a move, and that fails next to any of them.
        internal static FileStream OpenAlone(string path)
        {
            return new FileStream(Absolute(path), FileMode.Open, FileAccess.Read, FileShare.None);
        }

        // Whether somebody has the file open right now, asked once without a wait.
        internal static bool IsHeld(string path)
        {
            try
            {
                if (File.Exists(Absolute(path)))
                {
                    OpenAlone(path).Dispose();
                }
                return false;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return true;
            }
        }

        static bool IsReadOnly(string path)
        {
            return File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0;
        }

        // Project-relative form for logs and JSON, absolute paths outside the project stay absolute.
        public static string ToProjectRelative(string absolutePath)
        {
            string normalized = Normalize(absolutePath);
            string root = ProjectRoot + "/";
            if (normalized.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                return normalized.Substring(root.Length);
            }
            return normalized;
        }
    }
}
