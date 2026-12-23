using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using Object = UnityEngine.Object;

namespace DotAsset
{
    // Writes serialized properties of the settings files under ProjectSettings/, on disk and in the running editor.
    // Usage: dotasset.py EditProjectSettings --args '-spec="C:/temp/settings.json" -apply'
    // Documentation~/Edit.md
    public sealed class EditProjectSettingsCommand : DotAssetCommand
    {
        public override string Summary
        {
            get { return "Project settings: name, bundle id, physics, quality, input and the other files under ProjectSettings/"; }
        }

        public override bool TakesAssetList
        {
            get { return false; }
        }

        public override IEnumerable<string> Arguments
        {
            get { return new[] { "spec" }; }
        }

        public override ExitCode Execute(RunContext ctx)
        {
            JArray targets = Spec.LoadTargets(ctx, "Targets", true);
            if (targets == null)
            {
                return ExitCode.Refused;
            }
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < targets.Count; i++)
            {
                string label = "Targets[" + i + "]";
                if (!Spec.CheckKeys(ctx, targets[i], label, "AssetPath", "Properties", "ArrayOps"))
                {
                    return ExitCode.Refused;
                }
                string shape = Json.ShapeError(targets[i], "Properties", JTokenType.Object) ?? Json.ShapeError(targets[i], "ArrayOps", JTokenType.Array);
                string path = Json.Str(targets[i], "AssetPath");
                if (shape == null && path != null && !paths.Add(DotAssetPaths.Normalize(path)))
                {
                    // Each target is written on its own, the second could fail with the first already in the file.
                    shape = path + " is in the spec twice, put its changes in one target";
                }
                if (shape != null)
                {
                    ctx.Log.Error(label + ": " + shape);
                    return ExitCode.Refused;
                }
            }

            int written = 0;
            foreach (JToken target in targets)
            {
                string path = DotAssetPaths.Normalize(Json.Str(target, "AssetPath"));
                Object copy = null;
                try
                {
                    ctx.BeginTarget();
                    Object live = SettingsFile.Live(path);
                    string refused = string.IsNullOrEmpty(path) ? "needs \"AssetPath\""
                        : live == null ? path + " is not a settings file Unity loads as an asset"
                        : OpenWork.UnsavedIn(path);
                    if (refused != null)
                    {
                        ctx.FailTarget(path, refused);
                        continue;
                    }
                    copy = SettingsFile.Load(path);
                    if (Write(ctx, target, path, copy, live))
                    {
                        written++;
                    }
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is InvalidOperationException)
                {
                    ctx.FailTarget(path, e.Message);
                }
                finally
                {
                    SettingsFile.Drop(copy);
                }
            }
            if (!ctx.DryRun)
            {
                ctx.Log.Info("wrote " + written + " settings file(s)");
            }
            return ctx.FailedTargets.Count > 0 ? ExitCode.Failed : ExitCode.Success;
        }

        // Edits the copy, and with -apply puts it in the place of the file and of live. True when the file was written.
        static bool Write(RunContext ctx, JToken target, string path, Object copy, Object live)
        {
            var changes = new List<JObject>();
            string error = Edit(target, copy, changes) ?? (ctx.TargetFailed() ? ctx.TargetError : null);
            if (error != null)
            {
                ctx.FailTarget(path, error);
                return false;
            }
            if (changes.Count == 0)
            {
                ctx.Log.Info(path + ": the values are already there, not saved");
                return false;
            }
            string names = string.Join(", ", changes.Select(c => (string)c["Property"]).Distinct().ToArray());
            ctx.PlanChanges(path, changes);
            if (!ctx.DryRun)
            {
                if (!ctx.KeepSettings(path, path))
                {
                    return false;
                }
                SettingsFile.Apply(copy, live, path, changes);
                ctx.WarnIfSavedWithErrors(path);
            }
            ctx.Log.Info((ctx.DryRun ? "would set " : "set ") + names + " on " + path);
            if (changes.Any(c => (string)c["Property"] == "activeInputHandler"))
            {
                ctx.Log.Warn(SettingsFile.InputHandlerNote);
            }
            return !ctx.DryRun;
        }

        // Everything the target asks for, on the loaded copy only. Adds what changed, returns why it failed or null.
        static string Edit(JToken target, Object copy, List<JObject> changes)
        {
            var properties = Json.Obj(target, "Properties");
            var arrayOps = Json.Arr(target, "ArrayOps");
            if (properties == null && arrayOps == null)
            {
                return "needs \"Properties\" or \"ArrayOps\"";
            }
            var wc = new WriteContext { Scope = RefScope.None, UseUndo = false, Changes = changes };
            return PropertyIO.Write(copy, properties, arrayOps, wc) ? null : wc.Errors[0];
        }
    }
}
