using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using Object = UnityEngine.Object;

namespace DotAsset
{
    // Everything a command sees of the run that invoked it.
    public sealed class RunContext
    {
        public string RunName { get; internal set; }
        public CommandGroup Group { get; internal set; }

        // Entry assets from the positional AssetList. Spec-driven runs name their targets in the spec instead.
        public IReadOnlyList<string> Assets { get; internal set; }

        public RunArgs Args { get; internal set; }
        public RunLog Log { get; internal set; }

        // True inside the open editor (queue path), false headless (-batchmode path).
        public bool InEditor { get; internal set; }

        // Set for a command that runs inside another: its progress is a step of the outer one's.
        internal Action<int, int, string> ProgressTo;

        // What an audit's report says about itself, for the report over several audits.
        internal JObject AuditResult;

        // Files the run produced. Export runs must list one per entry asset, the dispatcher checks they exist.
        public readonly List<string> Outputs = new List<string>();

        public readonly List<string> FailedTargets = new List<string>();

        // What a dry run would change: {"Target", "Property", "Before", "After"} or {"Action", "Path", "Detail"}.
        public readonly List<JObject> Plan = new List<JObject>();
        public const int MaxPlan = 500;
        public bool PlanTruncated { get; private set; }

        internal PlanLength Shown
        {
            get { return new PlanLength { Items = Args.GetInt("maxarray", 20), Chars = Args.GetInt("maxstring", 200) }; }
        }

        // A planned value is shown shortened.
        internal bool PlanCut { get; private set; }

        // Totals over every planned entry, the ones past MaxPlan included.
        public int PlanChangeCount { get; private set; }
        public int PlanFileCount { get; private set; }
        readonly HashSet<string> planTargets = new HashSet<string>();

        public int PlanTargetCount
        {
            get { return planTargets.Count; }
        }

        // Edit and Migrate write only with -apply. Import and Audit accept it and ignore it.
        public bool Apply
        {
            get { return Args.Has("apply"); }
        }

        public bool DryRun
        {
            get { return Groups.IsDryRunByDefault(Group) && !Apply; }
        }

        // Edit, Migrate and Import, dry or not. An export or an audit only reads the project.
        internal bool Writes
        {
            get { return Group != CommandGroup.Export && Group != CommandGroup.Audit; }
        }

        int targetErrorMark;
        int lastBucket = -1;
        bool progressShown;

        // Call before writing a target, then TargetFailed() tells whether anything logged an error since,
        // including errors Unity itself raised while the target was written.
        public void BeginTarget()
        {
            targetErrorMark = Log.Errors;
        }

        public bool TargetFailed()
        {
            return Log.Errors > targetErrorMark;
        }

        // Call right before writing a target to disk: false (with the reason) when anything failed since BeginTarget.
        public bool ReadyToSave(out string error)
        {
            error = TargetFailed() ? TargetError : null;
            return error == null;
        }

        // Call right after a target reached disk. An error Unity logs during the save cannot undo the write, so it is
        // reported as a warning on a target that counts as written.
        public void WarnIfSavedWithErrors(string target)
        {
            if (TargetFailed())
            {
                Log.Warn(target + " was saved, but Unity logged an error while saving it: " + TargetError);
            }
        }

        string savePath;
        string saveHash;
        DateTime saveTime;
        Object[] saveTargets = new Object[0];

        // Call right before a SaveAssetIfDirty: it returns nothing, and when another program holds the file Unity
        // only logs an error and writes nothing. Remembers the file as it is for SaveFailed.
        public void BeforeSave(string path)
        {
            BeforeSave(path, new Object[0]);
        }

        // The same with the objects being saved. One still marked dirty afterwards shows a save Unity skipped without
        // logging anything.
        public void BeforeSave(string path, params Object[] targets)
        {
            savePath = path;
            saveHash = RunJournal.Hash(path);
            saveTime = WriteTime(path);
            saveTargets = targets ?? new Object[0];
        }

        static DateTime WriteTime(string path)
        {
            return string.IsNullOrEmpty(path) ? DateTime.MinValue : File.GetLastWriteTimeUtc(DotAssetPaths.Absolute(path));
        }

        // Call right after that save, before the snapshot's Commit. True when nothing was written (see Saved): the
        // target is failed and the snapshot puts the object back. A file that was written counts as saved, an error
        // Unity logged as a warning.
        public bool SaveFailed(string target)
        {
            string error;
            if (!Saved(out error))
            {
                FailTarget(target, error);
                return true;
            }
            WarnIfSavedWithErrors(target);
            return false;
        }

        // The same check for a caller that fails the target itself: false, with the reason, when the file on disk is as
        // it was, write time included, and Unity logged an error or left a target dirty. A save that rewrites the same
        // bytes moves the write time and clears the dirty flag, so it passes.
        public bool Saved(out string error)
        {
            error = null;
            if (savePath == null || !(TargetFailed() || saveTargets.Any(o => o != null && EditorUtility.IsDirty(o)))
                || WriteTime(savePath) != saveTime || RunJournal.Hash(savePath) != saveHash)
            {
                return true;
            }
            error = "Unity did not write the file" + (TargetFailed() ? ": " + TargetError : string.Empty);
            return false;
        }

        // The first error logged since BeginTarget, the reason a failed target gives.
        public string TargetError
        {
            get
            {
                return targetErrorMark < Log.ErrorMessages.Count ? Log.ErrorMessages[targetErrorMark] : Log.FirstError;
            }
        }

        // The one failure line every write command uses:
        //   <RunName> failed for <target>. Reason: <first error logged while writing it>
        // Nothing of the target is saved when this is called.
        public void FailTarget(string target, string reason)
        {
            FailedTargets.Add(target);
            Log.Error(RunName + " failed for " + target + ". Reason: " + reason);
        }

        // Keeps path in the journal before target is written (metaOnly for import settings). False, with the target
        // failed, when the journal cannot copy the file: it must not be written then.
        public bool Keep(string target, string path, bool metaOnly = false)
        {
            string error;
            if (TryKeep(path, out error, metaOnly))
            {
                return true;
            }
            FailTarget(target, error);
            return false;
        }

        // Keep for a write that is not Unity's save of the file: a move, a delete, a text rewrite.
        internal bool Keep(string target, string path, RunJournal.UnityWrite write)
        {
            string error;
            if (TryKeep(path, out error, false, write))
            {
                return true;
            }
            FailTarget(target, error);
            return false;
        }

        // Keep for a settings file under ProjectSettings/, which SettingsFile.Apply writes.
        internal bool KeepSettings(string target, string path)
        {
            try
            {
                RunJournal.KeepSettings(path);
                return true;
            }
            catch (IOException e)
            {
                FailTarget(target, e.Message);
                return false;
            }
        }

        // The same as Keep for a caller that fails the target itself. Only the journal's copy failure is caught, a refused
        // write stays an exception.
        internal static bool TryKeep(string path, out string error, bool metaOnly = false, RunJournal.UnityWrite write = RunJournal.UnityWrite.Save)
        {
            error = null;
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
            catch (IOException e)
            {
                error = e.Message;
                return false;
            }
        }

        // Records the property changes a dry run would make to target. Does nothing when the run writes.
        public void PlanChanges(string target, List<JObject> changes)
        {
            if (!DryRun || changes == null)
            {
                return;
            }
            foreach (JObject change in changes)
            {
                var entry = new JObject { ["Target"] = target };
                entry.Merge(change);
                PlanCut |= Cut(entry["Before"]) || Cut(entry["After"]);
                PlanChangeCount++;
                planTargets.Add(target);
                AddPlan(entry);
            }
        }

        // The two marks ValueCodec leaves where it shortens a list or a string.
        static bool Cut(JToken value)
        {
            if (value == null)
            {
                return false;
            }
            if (value.Type == JTokenType.String)
            {
                return ((string)value).Contains("...[truncated, ");
            }
            var obj = value as JObject;
            JToken total = obj == null ? null : obj["$truncated"];
            return (total != null && total.Type == JTokenType.Integer) || value.Children().Any(Cut);
        }

        // Records a file a dry run would create, move, delete or rewrite. Does nothing when the run writes.
        public void PlanFile(string action, string path, string detail)
        {
            if (!DryRun)
            {
                return;
            }
            var entry = new JObject { ["Action"] = action, ["Path"] = path };
            if (detail != null)
            {
                entry["Detail"] = detail;
            }
            // An op changes something inside the file, only the other actions are about whole files.
            if (action == "op")
            {
                PlanChangeCount++;
            }
            else
            {
                PlanFileCount++;
            }
            planTargets.Add(path);
            AddPlan(entry);
        }

        void AddPlan(JObject entry)
        {
            if (Plan.Count < MaxPlan)
            {
                Plan.Add(entry);
            }
            else
            {
                PlanTruncated = true;
            }
        }

        public void AddOutput(string absolutePath)
        {
            Outputs.Add(DotAssetPaths.Normalize(absolutePath));
            Log.Info("output: " + DotAssetPaths.ToProjectRelative(absolutePath));
        }

        // Progress for long runs. A progress bar in the editor, a log line every 10 percent headless.
        public void Progress(int done, int total, string label)
        {
            if (total <= 0)
            {
                return;
            }
            if (ProgressTo != null)
            {
                ProgressTo(done, total, label);
                return;
            }
            if (InEditor)
            {
                EditorUtility.DisplayProgressBar("DotAsset: " + RunName, label, done / (float)total);
                progressShown = true;
                return;
            }
            int bucket = done * 10 / total;
            if (bucket != lastBucket)
            {
                lastBucket = bucket;
                Log.Info("progress " + done + "/" + total);
            }
        }

        internal void ClearProgress()
        {
            if (progressShown)
            {
                EditorUtility.ClearProgressBar();
                progressShown = false;
            }
        }
    }
}
