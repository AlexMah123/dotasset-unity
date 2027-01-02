using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace DotAsset
{
    // Outcome of one run, the same shape on both paths: the queue writes it to done/<id>.json,
    // the headless entry writes it to the -dotassetResult file. The wrapper prints it.
    public sealed class RunResult
    {
        public string RunName;
        public int ExitCode;
        public bool DryRun;
        public string Summary;
        public string Error;
        public int Warnings;
        public int Errors;
        public double Seconds;
        public string LogFile;
        public List<string> Outputs = new List<string>();
        public List<string> FailedTargets = new List<string>();
        public List<string> Lines = new List<string>();
        public List<JObject> Plan = new List<JObject>();
        public bool PlanTruncated;
        public JObject PlanTotals;
        // Says how to see more, when the plan shows a value shortened.
        public string PlanNote;
        // "unknown" when the run may have written and did not get to report how far it got. The wrapper exits 4.
        public string Outcome;

        public JObject ToJson()
        {
            var json = new JObject
            {
                ["DotAssetVersion"] = DotAssetVersion.Version,
                ["FormatVersion"] = DotAssetVersion.Format,
                ["RunName"] = RunName,
                ["ExitCode"] = ExitCode,
                ["DryRun"] = DryRun,
                ["Summary"] = Summary,
                ["Error"] = Error,
                ["Warnings"] = Warnings,
                ["Errors"] = Errors,
                ["Seconds"] = Math.Round(Seconds, 2),
                ["LogFile"] = LogFile,
                ["Outputs"] = new JArray(Outputs.Select(o => (object)o).ToArray()),
                ["FailedTargets"] = new JArray(FailedTargets.Select(o => (object)o).ToArray()),
                ["Lines"] = new JArray(Lines.Select(o => (object)o).ToArray()),
            };
            // Dry runs only, so a writing run's result keeps its old shape.
            if (DryRun)
            {
                json["Plan"] = new JArray(Plan.Select(o => (object)o).ToArray());
                json["PlanTruncated"] = PlanTruncated;
                json["PlanTotals"] = PlanTotals;
                if (PlanNote != null)
                {
                    json["PlanNote"] = PlanNote;
                }
            }
            if (Outcome != null)
            {
                json["Outcome"] = Outcome;
            }
            return json;
        }
    }

    public static class RunDispatcher
    {
        const int KeepLogs = 200;

        // Set while a run executes. Commands are never re-entered.
        public static bool IsRunning { get; private set; }

        public static event Action<RunResult> RunFinished;

        static int engineLogMuted;

        sealed class MuteScope : IDisposable
        {
            bool disposed;

            public void Dispose()
            {
                if (!disposed)
                {
                    disposed = true;
                    engineLogMuted--;
                }
            }
        }

        // Unity log lines inside this scope are not counted as the run's warnings or errors.
        public static IDisposable MuteEngineLog()
        {
            engineLogMuted++;
            return new MuteScope();
        }

        // warning is one the caller knew before the run, so that the count, the summary and the log file have it too.
        public static RunResult Run(string runName, IList<string> assets, string extraArgs, bool inEditor, string warning = null)
        {
            var watch = Stopwatch.StartNew();
            bool urpSaves = UrpSave.Pending;
            RunJournal.BeginRun();
            // Every run, an export too, so a crashed run's state is taken before anyone edits its files.
            RunJournal.RecoverInterrupted();
            var log = new RunLog(runName ?? "(none)", inEditor);
            var result = new RunResult { RunName = runName };
            var ctx = new RunContext
            {
                RunName = runName,
                Assets = (assets ?? new List<string>()).Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => DotAssetPaths.Normalize(a.Trim())).ToList(),
                Args = RunArgs.Parse(extraArgs),
                Log = log,
                InEditor = inEditor,
                Group = Groups.Resolve(runName),
            };

            log.Info("DotAsset " + DotAssetVersion.Version + ", Unity " + Application.unityVersion + ", " + (inEditor ? "editor" : "batchmode"));
            foreach (string known in new[] { warning, CompileErrors.Warning })
            {
                if (known != null)
                {
                    log.Warn(known);
                }
            }
            ExitCode code;
            if (IsRunning)
            {
                log.Error("another run is still executing");
                code = ExitCode.Refused;
            }
            else
            {
                var leftovers = new Leftovers();
                // With the rollback of -atomic, so the files are back before the memory follows them.
                code = Execute(ctx);
                string unsaved = leftovers.AfterRun(code == ExitCode.Failed || code == ExitCode.Refused, ctx.DryRun);
                if (unsaved != null)
                {
                    log.Warn(unsaved);
                }
                if (ctx.Writes)
                {
                    OpenGraphs.Watch();
                }
                foreach (string late in new[] { UrpSave.AfterRun(urpSaves), OpenGraphs.Warning() })
                {
                    if (late != null)
                    {
                        log.Warn(late);
                    }
                }
            }

            result.ExitCode = (int)code;
            result.DryRun = ctx.DryRun;
            result.Outputs.AddRange(ctx.Outputs);
            result.FailedTargets.AddRange(ctx.FailedTargets);
            result.Plan.AddRange(ctx.Plan);
            result.PlanTruncated = ctx.PlanTruncated;
            result.PlanTotals = new JObject
            {
                ["Changes"] = ctx.PlanChangeCount,
                ["Files"] = ctx.PlanFileCount,
                ["Targets"] = ctx.PlanTargetCount,
            };
            if (ctx.PlanCut)
            {
                result.PlanNote = "long lists and strings are cut, -maxarray=N and -maxstring=N show more";
                log.Info("plan: " + result.PlanNote);
            }
            result.Seconds = watch.Elapsed.TotalSeconds;
            result.Summary = BuildSummary(ctx, code, result.Seconds);
            log.Info(result.Summary);
            result.Warnings = log.Warnings;
            result.Errors = log.Errors;
            result.Lines.AddRange(log.Lines);
            bool failed = code == ExitCode.Failed || code == ExitCode.Refused;
            if (failed)
            {
                result.Error = ctx.FailedTargets.Count > 0
                    ? runName + " failed for " + string.Join(", ", ctx.FailedTargets) + ". " + WithoutTarget(runName, ctx.FailedTargets, FirstReason(runName, log))
                    : log.FirstError ?? result.Summary;
            }
            result.LogFile = WriteLogFile(runName, result);

            if (inEditor)
            {
                string line = "[DotAsset] " + result.Summary + "  (log: " + DotAssetPaths.ToProjectRelative(result.LogFile ?? "") + ")";
                LogType type = failed ? LogType.Error : code == ExitCode.IssuesFound || log.Warnings > 0 ? LogType.Warning : LogType.Log;
                UnityEngine.Debug.LogFormat(type, LogOption.NoStacktrace, null, "{0}", line);
            }

            var handler = RunFinished;
            if (handler != null)
            {
                try
                {
                    handler(result);
                }
                catch (Exception)
                {
                }
            }
            return result;
        }

        static ExitCode Execute(RunContext ctx)
        {
            if (string.IsNullOrEmpty(ctx.RunName))
            {
                ctx.Log.Error("no run name given");
                return ExitCode.Refused;
            }

            DotAssetCommand cmd = CommandRegistry.Find(ctx.RunName);
            string refusal;
            if (cmd == null && CommandRegistry.Rejected.TryGetValue(ctx.RunName, out refusal))
            {
                ctx.Log.Error(ctx.RunName + " is not registered: " + refusal);
                return ExitCode.Refused;
            }
            if (cmd == null)
            {
                ctx.Log.Error("unknown run '" + ctx.RunName + "'. Known runs: " + string.Join(", ", CommandRegistry.All.Keys.OrderBy(k => k)));
                return ExitCode.Refused;
            }
            ctx.RunName = cmd.Name;
            ctx.Group = cmd.Group;
            if (CommandRegistry.Rejected.TryGetValue(cmd.Name, out refusal))
            {
                // Another command of this name was dropped, this one runs.
                ctx.Log.Warn(refusal);
            }

            if (!cmd.TakesAssetList && ctx.Assets.Count > 0)
            {
                bool hasSpec = cmd.Arguments.Contains("spec");
                string source = cmd.Arguments.Contains("from") && cmd.Arguments.Contains("to") ? "-from and -to" + (hasSpec ? ", or -spec" : "")
                    : hasSpec ? "the spec" : cmd.Arguments.Contains("scandir") ? "-scandir (e.g. -scandir=Assets/Art)" : "its arguments";
                ctx.Log.Error(cmd.Name + " takes no AssetList, its targets come from " + source + ". Got: " + string.Join(", ", ctx.Assets));
                return ExitCode.Refused;
            }
            string unsafePath = ctx.Assets.Select(DotAssetPaths.Unsafe).FirstOrDefault(u => u != null);
            if (unsafePath != null)
            {
                ctx.Log.Error(unsafePath);
                return ExitCode.Refused;
            }

            if (ctx.Args.UnclosedQuote)
            {
                ctx.Log.Error("an argument has an unclosed quote, everything after it would be swallowed into its value: " + ctx.Args.Raw);
                return ExitCode.Refused;
            }
            List<string> badSwitches = ctx.Args.NormalizeSwitches();
            if (badSwitches.Count > 0)
            {
                ctx.Log.Error(string.Join(", ", badSwitches.Select(b => "-" + b)) + " is a switch: give it alone, or =true / =false");
                return ExitCode.Refused;
            }
            List<string> badIntegers = ctx.Args.BadIntegers();
            if (badIntegers.Count > 0)
            {
                ctx.Log.Error(string.Join(", ", badIntegers.Select(b => "-" + b + "=" + ctx.Args.Get(b, ""))) + " needs a whole number of 0 or more, e.g. -" + badIntegers[0] + "=100");
                return ExitCode.Refused;
            }

            if (ctx.Args.Stray.Count > 0)
            {
                ctx.Log.Error("stray argument" + (ctx.Args.Stray.Count > 1 ? "s " : " ") + string.Join(", ", ctx.Args.Stray.Select(t => "'" + t + "'"))
                    + ", every argument starts with - (e.g. -apply)");
                return ExitCode.Refused;
            }

            var accepted = new HashSet<string>(cmd.Arguments.Concat(CommandRegistry.CommonArguments(cmd.Group)), StringComparer.OrdinalIgnoreCase);
            var unknown = ctx.Args.Keys.Where(k => !accepted.Contains(k)).ToList();
            if (unknown.Count > 0)
            {
                ctx.Log.Error("unknown argument" + (unknown.Count > 1 ? "s " : " ") + string.Join(", ", unknown.Select(u => "-" + u))
                    + ". " + cmd.Name + " accepts: " + (accepted.Count == 0 ? "no arguments" : string.Join(", ", accepted.OrderBy(a => a).Select(a => "-" + a)))
                    + (cmd.TakesAssetList ? ". Assets to work on go after the run name, comma separated: dotasset.py " + cmd.Name + " \"Assets/A.mat,Assets/B.mat\"" : ""));
                return ExitCode.Refused;
            }
            if (ctx.Writes)
            {
                // Paths in a spec and the -from/-to pairs go through Spec.SafePaths. Not every -from is a path.
                string settings = ctx.Assets.Concat(ctx.Args.GetList("scandir")).Concat(ctx.Args.GetList("dependson"))
                    .Select(DotAssetPaths.UnderProjectSettings).FirstOrDefault(s => s != null);
                if (settings != null)
                {
                    ctx.Log.Error(settings);
                    return ExitCode.Refused;
                }
            }
            string reportRefusal = cmd.Group == CommandGroup.Audit ? AuditReport.PathRefusal(ctx.Args.Get("report")) : null;
            if (reportRefusal != null)
            {
                ctx.Log.Error(reportRefusal);
                return ExitCode.Refused;
            }

            if (ctx.DryRun)
            {
                ctx.Log.Info("dry run, nothing is written. Add -apply to write.");
            }

            Application.LogCallback hook = (message, stack, type) =>
            {
                if (engineLogMuted > 0 || (message != null && message.StartsWith("[DotAsset]", StringComparison.Ordinal)))
                {
                    return;
                }
                // Into the log of the command that runs now, which may be one inside this run.
                RunLog into = RunLog.Current ?? ctx.Log;
                if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
                {
                    into.EngineError(FirstLine(message));
                }
                else if (type == LogType.Warning)
                {
                    into.EngineWarning(FirstLine(message));
                }
            };

            // Writing runs keep every file they touch as it was, for -atomic and UndoRun.
            RunJournal journal = null;
            if (!ctx.DryRun && ctx.Writes)
            {
                journal = new RunJournal(ctx.RunName);
                RunJournal.Current = journal;
            }

            IsRunning = true;
            RunLog.Current = ctx.Log;
            Application.logMessageReceived += hook;
            if (ctx.DryRun)
            {
                RunJournal.BeginDryRun(ctx.Log);
            }
            ExitCode code;
            try
            {
                code = Call(cmd, ctx, journal);
            }
            finally
            {
                Application.logMessageReceived -= hook;
                if (ctx.DryRun)
                {
                    RunJournal.EndDryRun();
                }
                RunJournal.Current = null;
                RunLog.Current = null;
                IsRunning = false;
                ctx.ClearProgress();
            }

            if (journal != null && journal.Count > 0)
            {
                // Migrate rewrites references across many files, a half-done migration is worse than none, so it is
                // atomic unless -atomic=false. Edit and Import are atomic only when asked.
                bool atomic = ctx.Args.Has("atomic") || (cmd.Group == CommandGroup.Migrate && !ctx.Args.Off("atomic"));
                if (code == ExitCode.Failed && atomic)
                {
                    // Rollback writes are not counted against the run, it has failed already.
                    List<string> left;
                    string kept;
                    using (MuteEngineLog())
                    {
                        kept = journal.RollBack(ctx.Log, out left);
                    }
                    foreach (string problem in left)
                    {
                        ctx.Log.Warn("-atomic could not roll back " + problem);
                    }
                    if (left.Count == 0)
                    {
                        ctx.Log.Info("-atomic: a target failed, every file the run wrote is back as it was");
                    }
                    else
                    {
                        // The journal stays whole, so one UndoRun finishes the rollback once the cause is gone.
                        if (kept != null)
                        {
                            ctx.AddOutput(DotAssetPaths.Absolute(kept));
                        }
                        ctx.Log.Warn("-atomic: a target failed and the rollback did not finish, the journal is kept. Fix the above, then undo with: UndoRun --args \"-run="
                            + journal.Id + " -apply\"");
                    }
                }
                else if (code == ExitCode.Failed && journal.NothingWritten())
                {
                    // Every save failed before it reached disk, an undo would have nothing to put back.
                    journal.Discard();
                    ctx.Log.Info("nothing was written, no journal kept");
                }
                else
                {
                    string closed = journal.TryClose(ctx.Log);
                    if (closed != null)
                    {
                        ctx.AddOutput(DotAssetPaths.Absolute(closed));
                    }
                    ctx.Log.Info("undo with: UndoRun --args \"-run=" + journal.Id + " -apply\"");
                }
            }

            if (cmd.Group == CommandGroup.Export && code == ExitCode.Success)
            {
                var missing = ctx.Outputs.Where(o => !File.Exists(o)).ToList();
                foreach (string m in missing)
                {
                    ctx.Log.Error("missing output: " + m);
                }
                if (missing.Count > 0)
                {
                    code = ExitCode.Failed;
                }
            }
            return code;
        }

        // The command itself, with what it threw and what it logged turned into its exit code.
        static ExitCode Call(DotAssetCommand cmd, RunContext ctx, RunJournal journal)
        {
            ExitCode code;
            try
            {
                code = cmd.Execute(ctx);
            }
            catch (BadArgumentException e)
            {
                ctx.Log.Error(e.Message);
                // Refused promises that nothing was written.
                code = journal != null && journal.Count > 0 ? ExitCode.Failed : ExitCode.Refused;
            }
            catch (Exception e)
            {
                ctx.Log.Error("unhandled " + e.GetType().Name + ": " + e.Message);
                ctx.Log.Info(e.StackTrace ?? string.Empty);
                code = ExitCode.Failed;
            }

            // A run that logged an error of its own did not fully succeed, whatever it returned:
            // e.g. one AssetList entry that does not exist among several that do.
            if ((code == ExitCode.Success || code == ExitCode.IssuesFound) && ctx.Log.OwnErrors > 0)
            {
                ctx.Log.Info("the run logged " + ctx.Log.OwnErrors + " error(s), exit code 1");
                code = ExitCode.Failed;
            }
            return code;
        }

        // A command that only reads, run by the one executing, with ctx's own log. What a run of its own gets around the
        // command it gets too: exceptions and errors decide its exit code, and what it left unsaved is named, or dropped
        // when it failed, before the next one reads it. The caller checks the arguments and hands them on.
        internal static ExitCode RunInside(DotAssetCommand cmd, RunContext ctx)
        {
            RunLog outer = RunLog.Current;
            var leftovers = new Leftovers();
            RunLog.Current = ctx.Log;
            try
            {
                ExitCode code = Call(cmd, ctx, null);
                string unsaved = leftovers.AfterRun(code == ExitCode.Failed || code == ExitCode.Refused, ctx.DryRun);
                if (unsaved != null)
                {
                    ctx.Log.Warn(unsaved);
                }
                return code;
            }
            finally
            {
                RunLog.Current = outer;
            }
        }

        static string BuildSummary(RunContext ctx, ExitCode code, double seconds)
        {
            string outcome;
            switch (code)
            {
                case ExitCode.Success:
                    outcome = ctx.DryRun ? "dry run passed" : "succeeded";
                    break;
                case ExitCode.IssuesFound:
                    outcome = "finished, issues found";
                    break;
                case ExitCode.Refused:
                    outcome = "refused";
                    break;
                default:
                    outcome = "failed";
                    break;
            }
            var sb = new StringBuilder();
            sb.Append(ctx.RunName ?? "(none)").Append(' ').Append(outcome);
            if (ctx.Outputs.Count > 0)
            {
                sb.Append(", ").Append(ctx.Outputs.Count).Append(ctx.Outputs.Count == 1 ? " output" : " outputs");
            }
            sb.Append(", ").Append(ctx.Log.Warnings).Append(" warning(s), ").Append(ctx.Log.Errors).Append(" error(s), ");
            sb.Append(seconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)).Append('s');
            return sb.ToString();
        }

        // The first error. For one Unity logged about a script it cannot use, the reason of the target that failed, which
        // says what is wrong with the script.
        static string FirstReason(string runName, RunLog log)
        {
            return !UnusableScripts.IsScriptError(log.FirstError) ? log.FirstError
                : log.ErrorMessages.FirstOrDefault(e => e.StartsWith(runName + " failed for ", StringComparison.Ordinal)) ?? log.FirstError;
        }

        // The first error without the "<RunName> failed for <target>. " that FailTarget puts in front, since the
        // Error names the run and its failed targets already. Any other first error is kept as it is.
        static string WithoutTarget(string runName, IList<string> failedTargets, string firstError)
        {
            if (firstError == null)
            {
                return string.Empty;
            }
            foreach (string target in failedTargets)
            {
                string own = runName + " failed for " + target + ". ";
                if (firstError.StartsWith(own, StringComparison.Ordinal))
                {
                    return firstError.Substring(own.Length);
                }
            }
            return firstError;
        }

        static string FirstLine(string message)
        {
            if (string.IsNullOrEmpty(message))
            {
                return string.Empty;
            }
            int nl = message.IndexOf('\n');
            return nl < 0 ? message : message.Substring(0, nl).TrimEnd('\r');
        }

        // Lines that came after Run had reported, from SceneSettle and the queue's sweep. Their warnings go into the
        // count and the summary line, and the log file is saved again with them before that line.
        internal static void AddLate(List<string> lines, IList<string> late, ref string summary, ref int warnings, string logFile)
        {
            if (late.Count == 0)
            {
                return;
            }
            int at = lines.LastIndexOf("I " + summary);
            lines.InsertRange(at < 0 ? lines.Count : at, late);
            int more = late.Count(l => l.StartsWith("W ", StringComparison.Ordinal));
            if (more > 0 && summary != null)
            {
                string old = summary;
                summary = summary.Replace(", " + warnings + " warning(s), ", ", " + (warnings + more) + " warning(s), ");
                at = lines.LastIndexOf("I " + old);
                if (at >= 0)
                {
                    lines[at] = "I " + summary;
                }
            }
            warnings += more;
            if (logFile != null)
            {
                try
                {
                    SaveLog(logFile, lines);
                }
                catch (Exception)
                {
                }
            }
        }

        static void SaveLog(string path, List<string> lines)
        {
            File.WriteAllText(path, string.Join("\n", lines) + "\n", new UTF8Encoding(false));
        }

        internal static string WriteLogFile(string runName, RunResult result)
        {
            try
            {
                Directory.CreateDirectory(DotAssetPaths.LogRoot);
                string path = DotAssetPaths.Combine(DotAssetPaths.LogRoot, DotAssetPaths.Timestamp() + "_" + Sanitize(runName ?? "none") + "_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".log");
                SaveLog(path, result.Lines);
                var old = DotAssetPaths.NewestFirst(new DirectoryInfo(DotAssetPaths.LogRoot).GetFiles("*.log")).Skip(KeepLogs).ToList();
                foreach (var f in old)
                {
                    f.Delete();
                }
                return path;
            }
            catch (Exception)
            {
                return null;
            }
        }

        static string Sanitize(string name)
        {
            var sb = new StringBuilder();
            foreach (char c in name)
            {
                sb.Append(char.IsLetterOrDigit(c) ? c : '_');
            }
            return sb.ToString();
        }
    }
}
