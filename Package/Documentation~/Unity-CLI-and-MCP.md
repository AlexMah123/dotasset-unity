# Unity CLI and MCP: what they do today

What Unity's own CLI and MCP server do for asset changes, tested on a real editor, and where DotAsset fits next to them. Both Unity tools change quickly, so every finding carries the version it was tested on. Checked on the stable releases (CLI 1.4.0, Pipeline 1.2.0): [`dotasset run` through the CLI](#dotasset-run-through-the-cli) and `unity mcp --tools` on 2026-12-23, [pictures of the editor](#pictures-of-the-editor) on 2026-12-28. Everything else is from the beta test below, or from release notes where it says so.

**Tested on:** 2026-10-30, Unity 6000.6.7f1, `com.unity.pipeline` 0.9.1-exp.1, Unity CLI 1.0.0-beta.13, Windows. A blank project with only the Pipeline package and the Input System added.

## Summary

| Question | Answer in 0.9.1 / beta.13 |
| :-- | :-- |
| Does `job batch` restore asset files when an op fails? | No. A transactional batch refuses asset-file ops, and a non-transactional one leaves earlier writes on disk |
| Does a dry run execute anything? | No. It only validates the ops, so it shows nothing about what would change |
| Is there a command that repoints references from one asset to another? | No |
| Does a failed op make the CLI exit non-zero? | Not inside a batch: the batch exits 0 with `"success": true` |
| Does `unity mcp` let you load only some tools? | Yes, with `--tools <list>` (tried on CLI 1.4.0). Without it every tool is listed every time (about 26k tokens) |

`--exclude-tools <list>` leaves tools out (release notes of beta.14, not tested). The notes read on 2026-11-01 mention no change to the other answers above.

## Calling commands

```
unity cmd <group> <name> --<param> <value> [--result-only]
unity cmd asset write_text --path Assets/A.txt --contents "a"
```

- Parameters are `--name value`. `name=value` is rejected with `INVALID_COMMAND_ARGS`.
- `--format json` prints the result without the envelope (release notes of beta.16, not tested). `unity list --json` from the betas is gone.

## Exit codes

For `dotasset run` on CLI 1.4.0 see [`dotasset run` through the CLI](#dotasset-run-through-the-cli). In the beta.13 test a server-side failure (`COMMAND_FAILED`) exited 6, and a `job batch` where an op failed exited **0**.

A batch reports each op's failure only inside the JSON (`results[].success`, plus `valid` and `applied` counts). A script or agent has to parse the output; the exit code alone does not say an op failed.

## `job batch`

```
unity cmd job batch --operations '[{"command":"asset write_text","params":{"path":"Assets/B.txt","contents":"b"}}]' --transactional false --dry_run true
```

**Transactional (`--transactional true`).** Asset-file ops are refused with `not_batchable_transactional`, so nothing is written. The response still says `"reverted": true` and names an undo group. Rollback covers what Unity's Undo covers (scene objects and loaded components), not files on disk.

**Non-transactional.** Ops run one by one. In a test where `write_text` created a file and a later `asset delete` failed, the file stayed, and the response said `applied: 1`, `reverted: false`, `revertible: false`.

**Dry run (`--dry_run true`).** Validates and stops. A transactional dry run with an asset op reports `valid: false`, and a non-transactional one reports `valid: true`, `applied: 0`. No file is created either way, and nothing describes the changes the ops would make.

## Reference remapping

No command in the 0.9.1 list repoints references from one asset or script to another across scenes, prefabs and assets, or refuses to delete an asset that another asset or a project setting still references. Doing this through `eval` means writing the C# yourself.

## Pictures of the editor

A prefab, model or material alone: `PictureExport` ([Export.md](Export.md#pictureexport)), no open editor needed. An editor window or an open scene: the captures below. The running game: a [PlayMode test](Game-Start.md#pictures-of-the-game).

Tried on 2026-12-28 with Unity CLI 1.4.0 and `com.unity.pipeline` 1.2.0. `capture editor_window` writes any open editor window to a PNG, the Inspector for example, `capture scene_view` the Scene view and `capture game_view` the Game view. `capture screenshot` from the betas is gone.

A picture of the Inspector, in Bash. The hidden editor shows no window and never takes the focus (Windows, tried on 2027-01-02 on Unity 6000.3 and 6000.7):

```bash
python dotasset.py --launch --hidden
unity command gameobject set_selection --paths '["Assets/Prefabs/Crate.prefab"]'
unity command script eval 'UnityEditor.ActiveEditorTracker.sharedTracker.ForceRebuild();'
unity command capture editor_window --window Inspector --output-path Screenshots/inspector.png
python dotasset.py --quit
```

- The `ForceRebuild` line is needed when the editor is hidden or minimized, as after `--launch`: the Inspector does not follow the selection there, and the picture is an empty grey window.
- `--paths` takes a list. A plain path is refused.
- `capture scene_view --source screen` shows the Scene window with its toolbars and gizmos, without `--source` only the scene.
- In the hidden editor `EditorApplication.delayCall` did not run, since the editor never has the focus. Use a one-time `EditorApplication.update` callback in an `eval` instead.
- It needs an editor with windows, hidden or not. A headless Unity, a `--serve` host too, draws none, and `capture editor_window` fails there.
- To check values, an export is cheaper than a picture: it gives them as text, in a headless Unity too.

## `unity mcp`

- Runs a stdio MCP server. Its only subcommand in beta.13 is `configure`.
- `tools/list` returns 166 tools in one response of about 104 KB (roughly 26k tokens). There is no pagination. `--tools <list>` loads only the tools you name.
- Without `--tools`, an agent pays that cost every session before making any call.

For comparison, one DotAsset run prints about 170–380 bytes (roughly 50–100 tokens) plus one line per target: a RemapReference migration printed 254–381 bytes and an EditMaterial dry run 170–235 bytes.

## Where DotAsset fits

Use the Unity CLI and `unity mcp` for general editor work: installs, builds, tests, the Console, captures, scene object edits covered by Undo. Use DotAsset for asset changes that must be safe and repeatable:

- **All or nothing per target.** A failed target restores its files and saves nothing.
- **Dry runs that show what would change.** Nothing is written without `-apply`.
- **Migrations.** Repoint references to an asset or script, moves, deletes that check for users.
- **Exit codes that report failure.** A run with a failed target exits non-zero (see the README).
- **Small output, and the editor can be closed.** Also runs on Unity 2022.3, which the Pipeline package does not support.

DotAsset does not add editor control (running C#, compiling, tests, builds, play mode, captures). Those stay with the Unity CLI and MCP servers. DotAsset grows by asset type and by migration instead.

With `com.unity.pipeline` installed, `unity command dotasset run` and `unity command dotasset list` call DotAsset in the open editor or a warm `--serve` host, and `unity mcp` lists them. `unity command job batch` refuses `dotasset run`, so no batch claims to revert a DotAsset write. Tested 2026-12-23 with Pipeline 1.2.0 and CLI 1.4.0, see [`dotasset run` through the CLI](#dotasset-run-through-the-cli).

## `dotasset run` through the CLI

How to call it is in [AI-Guide.md](AI-Guide.md#through-the-unity-cli). Tested 2026-12-23 with Pipeline 1.2.0 and CLI 1.4.0, on Unity 6000.3 and 6000.7, in the open editor and a `--serve` host (the dialog case in the editor on 6000.3 only).

- A run that exits 0 or 3 returns the result JSON (`--result-only` prints just that), the same as `--json`, and the command exits 0: an audit that found issues worked, read `ExitCode` 3 in the JSON and the report under `Outputs`. A failed or refused run fails the command (the CLI exits non-zero) with `exit <code>, <summary>` and the run's lines as the message.
- The CLI's exit codes are its own, not DotAsset's:
  - 6: the run failed or was refused. An audit that found issues is no error
  - 14: the run outlasted `--timeout`, the message says "did not complete within its N s timeout". It goes on: a `CreateAsset` of 600 materials given `--timeout 1` still wrote all of them
  - 18: a dialog is open in the editor, the message names it. The call waits for its timeout first, and may still run after you close the dialog
  - 13: the editor has no `dotasset` command (the package or `com.unity.pipeline` 0.9+ is missing)
  - 12: no editor or host has the project open
  - 2: a bad CLI argument, or a missing or misspelled parameter
- 17 (unavailable) did not come up: `dotasset list --timeout 5`, sent while an `eval` kept a `--serve` host busy for 20 s, waited and exited 0 after 18 s.
- `unity --help` marks with `*` the codes where the same command can succeed when run again, 12, 14, 17 and 18 among them. For a write that is no go-ahead: after 14 or 18 the run may still write, so read its log first. 6 is not marked, read the log there too.
- MCP clients see `dotasset_run` marked destructive, because it takes `confirm`, and `dotasset_list` read-only. The destructive marking covers the Export and Audit runs too, which never write.
- No refresh comes before a run, so a file another program wrote is not seen until `unity recompile` imports it, scripts and other assets alike. Only the target of an Edit or Migrate run is read again when it changed on disk. `dotasset.py` refreshes by itself.
- `--owner <name>` is kept in the run's journal as the wrapper's `--caller` is, and `UndoRun -run=last` needs the same one. It is not called `--caller` because CLI 1.4.0 has one of its own, which would never reach DotAsset.
- Runs are reported after the open scenes they saved have settled, and wait for a queued run that is still settling.
- `unity command job batch` refuses `dotasset run` (`not_batchable`, it is async, exit 6): DotAsset writes files that Undo cannot revert, so run it on its own, before or after the batch. With `--result-only` the refusal reads only "Unknown error", `--format json` shows the reason.
- The wrapper's flags (`--launch`, `--quit`, `--status`, the headless route) have no CLI form. With the editor closed, use `dotasset.py`, or start a warm host with `dotasset.py --serve` and the CLI reaches that host as it reaches the editor.

## Not tested yet

- Whether RQL queries save a scene's earlier unsaved edits.
- The `tools/list` sizes of third-party MCP servers (CoplayDev/unity-mcp, IvanMurzak/Unity-MCP).
