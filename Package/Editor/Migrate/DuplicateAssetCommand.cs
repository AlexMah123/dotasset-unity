using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;

namespace DotAsset
{
    // Copies an asset or folder to a new path with new GUIDs, e.g. a reference copy before a risky edit.
    // Usage: dotasset.py DuplicateAsset --args '-from=Assets/Prefabs/Gun.prefab -to=Assets/Prefabs/Gun_Backup.prefab -apply'
    // Documentation~/Migrate.md
    public sealed class DuplicateAssetCommand : DotAssetCommand
    {
        public override string Summary
        {
            get { return "Copies an asset or folder to a new path with new GUIDs"; }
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
            List<KeyValuePair<string, string>> copies;
            if (!MoveAssetCommand.Pairs(ctx, "Copies", out copies))
            {
                return ExitCode.Refused;
            }
            // The copies a dry run planned, the next ones see them as if they were made.
            var planned = new List<KeyValuePair<string, string>>();
            foreach (var copy in copies)
            {
                string label = copy.Key + " -> " + copy.Value;
                if (!Exists(planned, copy.Key))
                {
                    ctx.FailTarget(label, "nothing at " + copy.Key + AssetScan.Waiting(copy.Key));
                    continue;
                }
                if (Exists(planned, copy.Value))
                {
                    ctx.FailTarget(label, copy.Value + " already exists");
                    continue;
                }
                if (CreateAssetCommand.OnDiskNotImported(copy.Value))
                {
                    ctx.FailTarget(label, copy.Value + CreateAssetCommand.NotImportedReason);
                    continue;
                }
                if (Exists(planned, copy.Key, true) && copy.Value.StartsWith(copy.Key + "/", StringComparison.OrdinalIgnoreCase))
                {
                    ctx.FailTarget(label, "cannot copy a folder into itself");
                    continue;
                }
                string readOnly = ReadOnly.Reason(copy.Value);
                if (readOnly != null)
                {
                    ctx.FailTarget(label, readOnly);
                    continue;
                }
                if (ctx.DryRun)
                {
                    ctx.Log.Info("would copy " + label);
                    ctx.PlanFile("copy", copy.Key, copy.Value);
                    planned.Add(copy);
                    continue;
                }
                string error;
                CreateAssetCommand.BeginFolderTracking();
                if (!CreateAssetCommand.EnsureFolder(Path.GetDirectoryName(copy.Value).Replace('\\', '/'), out error))
                {
                    CreateAssetCommand.RemoveCreatedFolders(ctx);
                    ctx.FailTarget(label, error);
                    continue;
                }
                ctx.BeginTarget();
                if (!ctx.Keep(label, copy.Value))
                {
                    CreateAssetCommand.RemoveCreatedFolders(ctx);
                    continue;
                }
                if (!AssetDatabase.CopyAsset(copy.Key, copy.Value))
                {
                    CreateAssetCommand.RemoveCreatedFolders(ctx);
                    ctx.FailTarget(label, ctx.TargetFailed() ? ctx.TargetError : "Unity refused the copy");
                    continue;
                }
                ctx.WarnIfSavedWithErrors(label);
                ctx.Log.Info("copied " + label);
            }
            return ctx.FailedTargets.Count > 0 ? ExitCode.Failed : ExitCode.Success;
        }

        // Is there an asset or folder (folderOnly: a folder) at path, once the planned copies are made?
        static bool Exists(List<KeyValuePair<string, string>> planned, string path, bool folderOnly = false)
        {
            // A folder a planned copy makes on its way.
            if (planned.Exists(c => c.Value.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
            // Back through the copies, latest first, to what is on disk now.
            for (int i = planned.Count - 1; i >= 0; i--)
            {
                string to = planned[i].Value;
                if (string.Equals(path, to, StringComparison.OrdinalIgnoreCase) || path.StartsWith(to + "/", StringComparison.OrdinalIgnoreCase))
                {
                    path = planned[i].Key + path.Substring(to.Length);
                }
            }
            return AssetDatabase.IsValidFolder(path) || (!folderOnly && AssetDatabase.GetMainAssetTypeAtPath(path) != null);
        }
    }
}
