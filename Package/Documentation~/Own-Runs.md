# Own runs

A run of your own does one job of your project, for example "multiply the health of every enemy". It is a C# class in your Unity project. You call it with `dotasset.py` like any other run, and it gets the dry run, the journal and `UndoRun`.

## Where the files go

Put a run in an editor assembly of your project:

- An `Editor` folder that is not below a folder with an `.asmdef`, for example `Assets/Editor/`, works as it is.
- Below a folder with an `.asmdef`, `Editor` is only a name: its scripts belong to that assembly. [Game-Start.md](Game-Start.md) puts `Game.asmdef` into `Assets/Scripts`, so a run in `Assets/Scripts/Editor/` fails to compile with `CS0246` for `DotAsset`, and no run works until that is fixed. Give the folder its own `.asmdef`, such as `Assets/Scripts/Editor/Game.Editor.asmdef`:

  ```json
  {
    "name": "Game.Editor",
    "references": ["Game", "DotAsset.Editor"],
    "includePlatforms": ["Editor"]
  }
  ```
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

Prefixes match letters, not words: `EditorTidy` is an Edit run.

Give your runs, and their own arguments, a prefix of your project, for example `EditGameEnemyStats` and `-gamefactor`. A later release of DotAsset may add a run or a switch of the same name. Two runs with one name: DotAsset's own stays, the other is `Rejected`, and calling the name prints a `warning:` with the reason.

Only Import runs write without `-apply`, and an Import run has to say so: override `WritesWithoutApply` to return true. No other run may. You can also override `Group` to state what you mean. When `WritesWithoutApply` or `Group` disagrees with the name, the run is `Rejected`: it is not registered, calling it is refused with the reason, and `--list` prints `not registered: <reason>`.

## Arguments, exit codes, saving

- **Arguments.** List every `-key` your run reads in `Arguments`. Any other key is refused, so a typo like `-aply` never turns a write into a silent dry run. Every run of a group also takes the group's common ones: `-outdir`, `-full`, `-maxarray`, `-maxstring` (Export), `-apply`, `-atomic` (Edit, Migrate, Import), `-maxarray`, `-maxstring` (Edit, Migrate), `-report`, `-apply` (Audit). These are accepted, your run does with them what it reads. `-atomic` works without your code: when a target failed, every file the run wrote goes back. It is on by default in a Migrate run (`-atomic=false` turns it off) and off in Edit and Import runs.
- **Values.** `GetInt` and `GetFloat` return the fallback when the argument is not given. A value that is no number (`1,5`, the point is the decimal mark) ends the run: exit 2, or exit 1 once the run has written. Do not catch the exception. `=false` turns off only the built-in switches: for a switch of your own, `Has` is true for `-verbose=false` too.
- **Exit codes.** Return an `ExitCode`: `Success` 0, `Failed` 1, `Refused` 2, `IssuesFound` 3 (Audit only). A run that logged an error with `Log.Error` or `FailTarget` exits 1, even when it returned `Success`. So an Audit reports what it finds with `Log.Warn` and returns `IssuesFound`. [`AuditAll`](Audit.md#auditall) runs your audits too, with the assets and arguments it knows.
- **Saving.** Never call `AssetDatabase.SaveAssets`. It saves the user's unsaved work with yours. Save exactly your targets, with `AssetDatabase.SaveAssetIfDirty`.
- **Before every write**, call `ctx.Keep(target, path)`. It copies the file into the run's journal, so `UndoRun` can put it back. It returns false, with the target already failed, when it cannot: do not write then. A new file is kept the same way, before you create it. `RunJournal.Keep(path)` is the same for code that has no `RunContext`, and throws instead.
- **Around a save**, call `ctx.BeginTarget()`, then `ctx.BeforeSave(path, asset)` before `SaveAssetIfDirty` and `ctx.SaveFailed(path)` after it. `SaveAssetIfDirty` returns nothing, even when Unity could not write the file.
- **In a dry run** write nothing and save nothing. Report what you would change with `ctx.PlanChanges` or `ctx.PlanFile`. `ctx.Keep` throws in a dry run.
- **Unsaved changes.** After your run, DotAsset looks for assets, import settings and project settings that the run changed in memory and did not save. A warning names them.
  - Without a window (a single run or a `--serve` host), what a failed run or a dry run left is dropped: memory has the values on disk again, after the rollback of `-atomic`. So the next run starts clean. C# references to such an asset are dead afterwards, load it again.
  - A run that succeeded keeps them in memory, and nothing is saved for you. Call `AssetDatabase.SaveAssetIfDirty` in the run.
  - In an open editor nothing is dropped. Save them, or use Reimport on the asset.
  - What was unsaved before the run stays, and so does an open scene. A prefab is kept too when a variant or user of it had unsaved changes before the run.
- **More on `ctx`.** `ctx.Assets` holds the asset paths given to the run, empty when `TakesAssetList` is false. `ctx.TargetFailed()` is true when anything logged an error since `BeginTarget`, Unity itself included, and `ctx.TargetError` is the first of them. `ctx.Progress(done, total, label)` shows how far a long run is. `ctx.InEditor` is false in a headless run.
- **Text files.** Write them with `DotAssetPaths.ReplaceText`, which never leaves half a file. Inside the project, call `ctx.Keep` first.

## Example: a type to work on

The first two runs below work on this ScriptableObject. It is a runtime script, `EnemyStats.cs`:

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

## Example: a run that changes a prefab

A prefab or a scene is changed through a session. A session holds one target, and nothing is written until its `Save`. `EditRigidbodyMassCommand.cs`, in an editor folder, takes its prefabs from the command line:

```csharp
using System.Collections.Generic;
using System.Globalization;
using DotAsset;
using Newtonsoft.Json.Linq;
using UnityEngine;

// Multiplies the mass of every Rigidbody in the given prefabs. A dry run unless -apply is given.
public sealed class EditRigidbodyMassCommand : DotAssetCommand
{
    public override string Summary
    {
        get { return "Multiplies the mass of every Rigidbody in the given prefabs by -multiply"; }
    }

    public override IEnumerable<string> Arguments
    {
        get { return new[] { "multiply" }; }
    }

    public override ExitCode Execute(RunContext ctx)
    {
        float factor;
        if (!float.TryParse(ctx.Args.Get("multiply", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out factor)
            || ctx.Assets.Count == 0)
        {
            ctx.Log.Error("give prefab paths and -multiply=<number>, for example -multiply=1.5");
            return ExitCode.Refused;
        }
        foreach (string path in ctx.Assets)
        {
            string error;
            ctx.BeginTarget();
            // The session loads a copy of the prefab. Leaving the using block without Save() drops every change.
            using (PrefabSession session = PrefabSession.Open(path, out error))
            {
                if (session == null)
                {
                    ctx.FailTarget(path, error);
                    continue;
                }
                var changes = new List<JObject>();
                foreach (Rigidbody body in session.Root.GetComponentsInChildren<Rigidbody>(true))
                {
                    float before = body.mass;
                    body.mass = before * factor;
                    if (body.mass != before)
                    {
                        changes.Add(new JObject { ["Object"] = body.name, ["Property"] = "mass", ["Before"] = before, ["After"] = body.mass });
                    }
                }
                if (changes.Count == 0)
                {
                    continue;
                }
                if (ctx.DryRun)
                {
                    ctx.PlanChanges(path, changes);
                    continue;
                }
                // ReadyToSave says no when anything logged an error since BeginTarget. Save keeps the file in the journal.
                if (!ctx.ReadyToSave(out error) || !session.Save(out error))
                {
                    ctx.FailTarget(path, error);
                    continue;
                }
                ctx.WarnIfSavedWithErrors(path);
                ctx.Log.Info("wrote " + path);
            }
        }
        return ExitCode.Success;
    }
}
```

- `PrefabSession.Open` returns null, with the reason in `error`, for a missing file, a model, a prefab in a read-only package, and a prefab with unsaved changes (in Prefab Mode or edited in the Inspector).
- `session.Root` is the root GameObject of a copy loaded out of sight. `Dispose` unloads it, so a dry run costs nothing and changes nothing.
- `Save` returns false with the reason when the file was not written. It keeps the old file in the journal first, so you do not call `ctx.Keep`. It throws or fails in a dry run, so do not call it then.

### The same with a scene

`SceneSession.Open(path, ctx.RunName, out error)` takes the place of `PrefabSession.Open`, and `session.Scene.GetRootGameObjects()` the place of `session.Root`. The rest of the run stays. What differs:

- A scene that is not open is opened for the run and closed again. Without `Save` the changes are gone.
- A scene already open in the editor is changed in place. `Dispose` without `Save` takes back what Unity's undo recorded, so make every change through it: `Undo.RecordObject(obj, "...")` before you change an object, or `SerializedObject.ApplyModifiedProperties`, and `Undo.RegisterCreatedObjectUndo` for a new one. A change made without undo stays in the open scene, and the scene is not marked as changed.
- Unity's undo does not bring back the saved values of a missing script, or of `[SerializeReference]` data of a missing type. When `Dispose` lost some in an open scene, it warns and leaves the scene marked as changed, so that no later run writes the loss. The file still has them: load it again with `--open-scene <scene> --force` and do not save the scene before. To avoid it, change nothing in a dry run, only read and plan.
- `Open` refuses a scene with unsaved changes, and an open scene whose file another program changed (`... is open and was changed on disk`). `--open-scene <scene>` loads the disk version.
- `Save` writes the scene at once. In an open editor the whole run is then one Ctrl+Z.
- For an object of a prefab instance in a scene, Unity's documentation also asks for `PrefabUtility.RecordPrefabInstancePropertyModifications` after a change made in code.

## Calling them

From the project folder (see [call templates](AI-Guide.md#call-templates) for the wrapper's options):

```bash
python dotasset.py --project . --list                                              # your runs are listed with the others
python dotasset.py --project . EnemyStatsExport
python dotasset.py --project . EditEnemyStats --args "-multiply=1.5"               # dry run, prints what would change
python dotasset.py --project . EditEnemyStats --args "-multiply=1.5 -apply"        # writes
python dotasset.py --project . EditRigidbodyMass Assets/Prefabs/Crate.prefab --args "-multiply=2"
python dotasset.py --project . UndoRun --args "-run=last -apply"                   # puts it back
```

## What stays stable

The names below follow the [stability rules](AI-Guide.md#stability): a breaking change to one comes only in a major release, after a deprecation.

| Class | Members |
| --- | --- |
| `DotAssetCommand` | `string Name`, `CommandGroup Group`, `string Summary`, `IEnumerable<string> Arguments`, `bool TakesAssetList`, `bool WritesWithoutApply`, `ExitCode Execute(RunContext ctx)` |
| `RunContext` | `string RunName`, `CommandGroup Group`, `IReadOnlyList<string> Assets`, `RunArgs Args`, `RunLog Log`, `bool InEditor`, `bool Apply`, `bool DryRun`, `void BeginTarget()`, `bool TargetFailed()`, `string TargetError`, `void FailTarget(string target, string reason)`, `bool Keep(string target, string path, bool metaOnly = false)`, `bool ReadyToSave(out string error)`, `void BeforeSave(string path)`, `void BeforeSave(string path, params Object[] targets)`, `bool SaveFailed(string target)`, `void WarnIfSavedWithErrors(string target)`, `void PlanChanges(string target, List<JObject> changes)`, `void PlanFile(string action, string path, string detail)`, `void AddOutput(string absolutePath)`, `void Progress(int done, int total, string label)` |
| `PrefabSession` | `static PrefabSession Open(string path, out string error)`, `GameObject Root`, `string Path`, `bool Save(out string error)`, `void Dispose()` |
| `SceneSession` | `static SceneSession Open(string path, string label, out string error)`, `Scene Scene`, `bool Save(out string error)`, `void Dispose()` |
| `RunArgs` | `bool Has(string key)`, `string Get(string key, string fallback = null)`, `int GetInt(string key, int fallback)`, `float GetFloat(string key, float fallback)`, `List<string> GetList(string key)` |
| `RunLog` | `void Info(string message)`, `void Warn(string message)`, `void Error(string message)` |
| `ExitCode` | `Success`, `Failed`, `Refused`, `IssuesFound` |
| `CommandGroup` | `Export`, `Import`, `Edit`, `Migrate`, `Audit` |
| `RunJournal` | `static void Keep(string path)` |
| `DotAssetPaths` | `static void ReplaceText(string path, string text)` |

`Object` is `UnityEngine.Object`, `JObject` is Newtonsoft's. Both types are part of the promise.

**Not promised**, although public:

- Members of these classes that are not in the table. They are for the code that starts a run and reads its result, for example the lists `Outputs`, `FailedTargets` and `Plan` of `RunContext`, its plan counters, `RunArgs.Parse` and `ExitCode.Unknown` (only the wrapper returns it).
- Every other public class, `AssetSnapshot` among them, and `RunContext.Saved`. They may change in any release.
