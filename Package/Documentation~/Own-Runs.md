# Own runs

A run of your own does one job of your project, for example "multiply the health of every enemy". It is a C# class in your Unity project. You call it with `dotasset.py` like any other run, and it gets the dry run, the journal and `UndoRun`.

## Where the files go

Put a run in an editor assembly of your project:

- Any `Editor` folder without an `.asmdef`, for example `Assets/Editor/`, works as it is.
- In a folder with its own `.asmdef`, add a reference to `DotAsset.Editor` and set the platform to Editor only. If the `.asmdef` has Override References on, add `Newtonsoft.Json.dll` too.

The types your run works on, such as your ScriptableObject classes, stay in runtime scripts, outside `Editor`.

A new script compiles before the next `dotasset.py` run takes it. While scripts do not compile, Unity keeps the last good build and the run warns about it.

## Names and groups

The class is `<RunName>Command`. It derives from `DotAssetCommand`, is not abstract and has a constructor without parameters. That is all the registration there is.

The run name decides the group, checked in this order:

| Name | Group | Writes |
| --- | --- | --- |
| ends in `Export` | Export | only reads the project |
| ends in `Import`, or starts with `Create` | Import | without `-apply` |
| starts with `Edit` | Edit | only with `-apply` |
| starts with `Audit` | Audit | only reads the project |
| anything else | Migrate | only with `-apply` |

Prefixes match letters, not words: `EditorTidy` is an Edit run. Give two runs different names.

Only Import runs write without `-apply`, and an Import run has to say so: override `WritesWithoutApply` to return true. No other run may. You can also override `Group` to state what you mean. When `WritesWithoutApply` or `Group` disagrees with the name, the run is `Rejected`: it is not registered, calling it is refused with the reason, and `--list` prints `not registered: <reason>`.

## Arguments, exit codes, saving

- **Arguments.** List every `-key` your run reads in `Arguments`. Any other key is refused, so a typo like `-aply` never turns a write into a silent dry run. Every run of a group also takes the group's common ones: `-outdir`, `-full`, `-maxarray`, `-maxstring` (Export), `-apply`, `-atomic` (Edit, Migrate, Import), `-report`, `-apply` (Audit). These are accepted, your run does with them what it reads. `-atomic` works without your code: when a target failed, every file the run wrote goes back. It is on by default in a Migrate run (`-atomic=false` turns it off) and off in Edit and Import runs.
- **Values.** `GetInt` and `GetFloat` return the fallback for a value that is no number. Parse with `Get` when a typo must be refused. `=false` turns off only the built-in switches: for a switch of your own, `Has` is true for `-verbose=false` too.
- **Exit codes.** Return an `ExitCode`: `Success` 0, `Failed` 1, `Refused` 2, `IssuesFound` 3 (Audit only). A run that logged an error with `Log.Error` or `FailTarget` exits 1, even when it returned `Success`. So an Audit reports what it finds with `Log.Warn` and returns `IssuesFound`.
- **Saving.** Never call `AssetDatabase.SaveAssets`. It saves the user's unsaved work with yours. Save exactly your targets, with `AssetDatabase.SaveAssetIfDirty`.
- **Before every write**, call `ctx.Keep(target, path)`. It copies the file into the run's journal, so `UndoRun` can put it back. It returns false, with the target already failed, when it cannot: do not write then. A new file is kept the same way, before you create it. `RunJournal.Keep(path)` is the same for code that has no `RunContext`, and throws instead.
- **Around a save**, call `ctx.BeginTarget()`, then `ctx.BeforeSave(path, asset)` before `SaveAssetIfDirty` and `ctx.SaveFailed(path)` after it. `SaveAssetIfDirty` returns nothing, even when Unity could not write the file.
- **In a dry run** write nothing and save nothing. Report what you would change with `ctx.PlanChanges` or `ctx.PlanFile`. `ctx.Keep` throws in a dry run.
- **More on `ctx`.** `ctx.Assets` holds the asset paths given to the run, empty when `TakesAssetList` is false. `ctx.TargetFailed()` is true when anything logged an error since `BeginTarget`, Unity itself included, and `ctx.TargetError` is the first of them. `ctx.Progress(done, total, label)` shows how far a long run is. `ctx.InEditor` is false in a headless run.
- **Text files.** Write them with `DotAssetPaths.ReplaceText`, which never leaves half a file. Inside the project, call `ctx.Keep` first.

## Example: a type to work on

Both runs below work on this ScriptableObject. It is a runtime script, `EnemyStats.cs`:

```csharp
using UnityEngine;

[CreateAssetMenu]
public class EnemyStats : ScriptableObject
{
    public float health = 100f;
}
```

## Example: a run that only reads

`EnemyStatsExportCommand.cs`, in an editor folder:

```csharp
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
```

## Example: a run that writes

`EditEnemyStatsCommand.cs`, in an editor folder. Each asset is all or nothing: it is saved, or it stays as it was and is listed as failed. The other assets still go through, unless you give `-atomic`, which puts all of them back.

```csharp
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
```

## Calling them

From the project folder (see [call templates](AI-Guide.md#call-templates) for the wrapper's options):

```bash
python dotasset.py --project . --list                                              # your runs are listed with the others
python dotasset.py --project . EnemyStatsExport
python dotasset.py --project . EditEnemyStats --args "-multiply=1.5"               # dry run, prints what would change
python dotasset.py --project . EditEnemyStats --args "-multiply=1.5 -apply"        # writes
python dotasset.py --project . UndoRun --args "-run=last -apply"                   # puts it back
```

## What stays stable from 1.0

From 1.0.0 on, the names below follow the [stability rules](AI-Guide.md#stability): a breaking change to one comes in a major release, after a deprecation. Before 1.0.0 they can still change.

| Class | Members |
| --- | --- |
| `DotAssetCommand` | `Name`, `Group`, `Summary`, `Arguments`, `TakesAssetList`, `WritesWithoutApply`, `Execute` |
| `RunContext` | `RunName`, `Group`, `Assets`, `Args`, `Log`, `InEditor`, `Apply`, `DryRun`, `BeginTarget`, `TargetFailed`, `TargetError`, `FailTarget`, `Keep`, `BeforeSave`, `SaveFailed`, `PlanChanges`, `PlanFile`, `AddOutput`, `Progress` |
| `RunArgs` | `Has`, `Get`, `GetInt`, `GetFloat`, `GetList` |
| `RunLog` | `Info`, `Warn`, `Error` |
| `ExitCode` | `Success`, `Failed`, `Refused`, `IssuesFound` |
| `CommandGroup` | `Export`, `Import`, `Edit`, `Migrate`, `Audit` |
| `RunJournal` | `Keep` |
| `DotAssetPaths` | `ReplaceText` |

**Not promised**, although public:

- Members of these classes that are not in the table. They are for the code that starts a run and reads its result, for example the lists `Outputs`, `FailedTargets` and `Plan` of `RunContext`, its plan counters, `RunArgs.Parse` and `ExitCode.Unknown` (only the wrapper returns it).
- Every other public class. It may change in any release.

**Not decided yet:** `PrefabSession`, `SceneSession`, `AssetSnapshot`, and `ReadyToSave`, `Saved` and `WarnIfSavedWithErrors` of `RunContext`. A run may use them, but they can change in any release until this page says otherwise.
