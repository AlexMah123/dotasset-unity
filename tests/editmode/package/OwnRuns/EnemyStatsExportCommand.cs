using System.Globalization;
using System.IO;
using System.Text;
using DotAsset;
using UnityEditor;
using UnityEngine;

// Writes the path and health of every EnemyStats asset to a CSV file.
public sealed class EnemyStatsExportCommand : DotAssetCommand
{
    public override string Summary
    {
        get { return "Health of every EnemyStats asset, as CSV"; }
    }

    // The run finds its assets itself, so an asset list on the command line is refused.
    public override bool TakesAssetList
    {
        get { return false; }
    }

    public override ExitCode Execute(RunContext ctx)
    {
        var csv = new StringBuilder("asset,health\n");
        foreach (string guid in AssetDatabase.FindAssets("t:EnemyStats", new[] { "Assets" }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            var asset = AssetDatabase.LoadAssetAtPath<ScriptableObject>(path);
            SerializedProperty health = asset == null ? null : new SerializedObject(asset).FindProperty("health");
            if (health == null)
            {
                // Logs an error, so the run exits 1. The other assets are still exported.
                ctx.FailTarget(path, "no field 'health'");
                continue;
            }
            csv.Append('"').Append(path).Append("\",").Append(health.floatValue.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }
        // Every Export run takes -outdir. Using it is up to the run.
        string folder = ctx.Args.Get("outdir", "Library/DotAsset/Export");
        string file = Path.GetFullPath(Path.Combine(folder, "EnemyStats.csv"));
        DotAssetPaths.ReplaceText(file, csv.ToString());
        ctx.AddOutput(file);
        return ExitCode.Success;
    }
}
