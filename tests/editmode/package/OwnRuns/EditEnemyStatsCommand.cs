using System.Collections.Generic;
using System.Globalization;
using DotAsset;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

// Multiplies health in every EnemyStats asset. A dry run unless -apply is given.
public sealed class EditEnemyStatsCommand : DotAssetCommand
{
    public override string Summary
    {
        get { return "Multiplies health in every EnemyStats asset by -multiply"; }
    }

    public override IEnumerable<string> Arguments
    {
        get { return new[] { "multiply" }; }
    }

    public override bool TakesAssetList
    {
        get { return false; }
    }

    public override ExitCode Execute(RunContext ctx)
    {
        float factor;
        if (!float.TryParse(ctx.Args.Get("multiply", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out factor))
        {
            ctx.Log.Error("give -multiply=<number>, for example -multiply=1.5");
            return ExitCode.Refused;
        }
        foreach (string guid in AssetDatabase.FindAssets("t:EnemyStats", new[] { "Assets" }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            var asset = AssetDatabase.LoadAssetAtPath<ScriptableObject>(path);
            var serialized = asset == null ? null : new SerializedObject(asset);
            SerializedProperty health = serialized == null ? null : serialized.FindProperty("health");
            if (health == null || health.propertyType != SerializedPropertyType.Float)
            {
                ctx.FailTarget(path, "no float field 'health'");
                continue;
            }
            if (EditorUtility.IsDirty(asset))
            {
                // A save would write the user's own unsaved change with ours.
                ctx.FailTarget(path, "it has unsaved changes in the editor");
                continue;
            }
            float before = health.floatValue;
            float after = before * factor;
            if (after == before)
            {
                continue;
            }
            if (ctx.DryRun)
            {
                var change = new JObject { ["Property"] = "health", ["Before"] = before, ["After"] = after };
                ctx.PlanChanges(path, new List<JObject> { change });
                continue;
            }
            ctx.BeginTarget();
            // Before the write: the journal copies the file, so UndoRun can put it back.
            if (!ctx.Keep(path, path))
            {
                continue;
            }
            ctx.BeforeSave(path, asset);
            health.floatValue = after;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssetIfDirty(asset);
            if (ctx.SaveFailed(path))
            {
                // Not on disk. Take the change out of memory too, or a later save writes it.
                health.floatValue = before;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.ClearDirty(asset);
                continue;
            }
            ctx.Log.Info("wrote " + path);
        }
        return ExitCode.Success;
    }
}
