using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace DotAsset
{
    // Runs every audit, the built-in ones and those of the project, one after the other in the order of their names.
    // Each writes its own report and fix spec as when called alone, AuditAll adds a summary report over them:
    //   {<the header of every report>, "IssueCount",
    //    "Audits": [{"Run", "ExitCode", "Checked", "IssueCount", "Counts", "Report", "FixSpec", "FixRun", "Error"}]}
    // A key with nothing to say is left out. An audit that fails or is refused does not stop the others.
    // Usage: dotasset.py AuditAll [Assets/Art] --args "-scandir=Assets -skip=AuditAudio -deep"
    // Documentation~/Audit.md
    public sealed class AuditAllCommand : DotAssetCommand
    {
        // Progress parts of one audit.
        const int Parts = 100;

        public override string Summary
        {
            get { return "Every audit in one call, with a summary report over their reports"; }
        }

        // Those of the built-in audits, each gets what it reads. A test keeps the list whole. Not -rules, whose ids
        // belong to single audits.
        public override IEnumerable<string> Arguments
        {
            get { return new[] { "scandir", "deep", "buildonly", "triangles", "maxsize", "normalsuffix", "datasuffix", "dropkeywords", "skip" }; }
        }

        public override ExitCode Execute(RunContext ctx)
        {
            List<DotAssetCommand> audits = CommandRegistry.All.Values.Where(c => c.Group == CommandGroup.Audit && c.Name != Name)
                .OrderBy(c => c.Name, StringComparer.Ordinal).ToList();
            var skip = new HashSet<string>(ctx.Args.GetList("skip"), StringComparer.OrdinalIgnoreCase);
            var unknown = skip.Where(s => !audits.Any(a => string.Equals(a.Name, s, StringComparison.OrdinalIgnoreCase))).ToList();
            if (unknown.Count > 0)
            {
                ctx.Log.Error("-skip: unknown " + string.Join(", ", unknown) + ". Audits: " + string.Join(", ", audits.Select(a => a.Name)));
                return ExitCode.Refused;
            }
            audits.RemoveAll(a => skip.Contains(a.Name));
            // An audit of the project that could not be registered would be missing without a word.
            foreach (var kv in CommandRegistry.Rejected.Where(r => r.Key != Name && Groups.Resolve(r.Key) == CommandGroup.Audit))
            {
                ctx.Log.Warn(kv.Value);
            }

            var entries = new JArray();
            var reports = new List<string>();
            int issues = 0;
            int failed = 0;
            bool found = false;
            for (int i = 0; i < audits.Count; i++)
            {
                DotAssetCommand audit = audits[i];
                RunContext inner = Inside(ctx, audit, i, audits.Count);
                ctx.Progress(i * Parts, audits.Count * Parts, audit.Name);
                ExitCode code = RunDispatcher.RunInside(audit, inner);
                bool ok = code == ExitCode.Success || code == ExitCode.IssuesFound;
                found |= code == ExitCode.IssuesFound;
                // Why it failed may be in any of its lines, a stack trace among them.
                ctx.Log.Append(inner.Log, audit.Name, !ok);
                ctx.Outputs.AddRange(inner.Outputs);
                ctx.FailedTargets.AddRange(inner.FailedTargets);

                var entry = new JObject { ["Run"] = audit.Name, ["ExitCode"] = (int)code };
                if (inner.AuditResult != null)
                {
                    entry.Merge(inner.AuditResult);
                    issues += (int)inner.AuditResult["IssueCount"];
                }
                else if (inner.Outputs.Count > 0)
                {
                    entry["Report"] = DotAssetPaths.ToProjectRelative(inner.Outputs[0]);
                }
                if (!ok)
                {
                    failed++;
                    if (inner.Log.FirstError == null)
                    {
                        ctx.Log.Error(audit.Name + ": failed without a message");
                    }
                    else
                    {
                        entry["Error"] = inner.Log.FirstError;
                    }
                }
                entries.Add(entry);
                ctx.Log.Info(audit.Name + ": " + Line(code, inner.AuditResult));
            }

            ctx.Progress(audits.Count * Parts, audits.Count * Parts, "summary report");

            JObject report = AuditReport.Header(ctx.RunName);
            report["IssueCount"] = issues;
            report["Audits"] = entries;
            // First of the outputs, where a caller looks first.
            AuditReport.Write(ctx, report, DotAssetPaths.AuditReportFile(ctx.RunName, ctx.Args.Get("report")), 0);
            ctx.Log.Info(issues + " issue(s) in " + audits.Count + " audit(s)" + (failed > 0 ? ", " + failed + " failed" : string.Empty));
            return failed > 0 ? ExitCode.Failed : found ? ExitCode.IssuesFound : ExitCode.Success;
        }

        // The context one audit runs in: what it takes of the AssetList and the arguments, a log of its own, and its
        // progress as one step of the whole.
        static RunContext Inside(RunContext ctx, DotAssetCommand audit, int step, int steps)
        {
            return new RunContext
            {
                RunName = audit.Name,
                Group = audit.Group,
                Assets = audit.TakesAssetList ? ctx.Assets : new List<string>(),
                // -report and -skip stay AuditAll's own: an audit must not write over the summary.
                Args = ctx.Args.Only(audit.Arguments.Where(a => !string.Equals(a, "report", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(a, "skip", StringComparison.OrdinalIgnoreCase))),
                Log = RunLog.Aside(),
                InEditor = ctx.InEditor,
                ProgressTo = (done, total, label) =>
                    ctx.Progress(step * Parts + (int)(Math.Min(done, total) * (long)Parts / total), steps * Parts, audit.Name + ": " + label),
            };
        }

        static string Line(ExitCode code, JObject result)
        {
            if (code != ExitCode.Success && code != ExitCode.IssuesFound)
            {
                return code == ExitCode.Refused ? "refused" : "failed";
            }
            if (result == null)
            {
                return code == ExitCode.IssuesFound ? "issues found" : "no issues";
            }
            var counts = result["Counts"] as JObject;
            return "checked " + (int)result["Checked"] + ", " + (int)result["IssueCount"] + " issue(s)"
                + (counts == null ? string.Empty : ": " + string.Join(", ", counts.Properties().Select(p => p.Name + " " + (int)p.Value)));
        }
    }
}
