# Unity CLI and MCP: what they do today

What Unity's own CLI and MCP server do for asset changes, tested on a real editor, and where DotAsset fits next to them. Both Unity tools change quickly, so every finding carries the version it was tested on. Those versions are betas and previews: CLI 1.0.0 and `com.unity.pipeline` 1.0.0 came out in November 2026, and the findings have not been rechecked on them.

**Tested on:** 2026-10-30, Unity 6000.6.7f1, `com.unity.pipeline` 0.9.1-exp.1, Unity CLI 1.0.0-beta.13, Windows. A blank project with only the Pipeline package and the Input System added.

## Summary

| Question | Answer in 0.9.1 / beta.13 |
| :-- | :-- |
| Does `job batch` restore asset files when an op fails? | No. A transactional batch refuses asset-file ops, and a non-transactional one leaves earlier writes on disk |
| Does a dry run execute anything? | No. It only validates the ops, so it shows nothing about what would change |
| Is there a command that repoints references from one asset to another? | No |
| Does a failed op make the CLI exit non-zero? | Not inside a batch: the batch exits 0 with `"success": true` |
| Does `unity mcp` let you load only some tools? | No. Every tool is listed every time (about 26k tokens) |

Since then (release notes read 2026-11-01, not tested): beta.14 (2026-10-21) adds `unity mcp --tools <list>` and `--exclude-tools <list>`, so an agent can load only some tools. Its notes mention no change to the other answers above.

## Calling commands

```
unity cmd <group> <name> --<param> <value> [--result-only]
unity cmd asset write_text --path Assets/A.txt --contents "a"
```

- Parameters are `--name value`. `name=value` is rejected with `INVALID_COMMAND_ARGS`.
- A misspelled parameter name (for example `--content` for `--contents`) can come back as "Command Not Found" with exit code 6, not as an argument error.
- `unity list --json` printed every command and its parameters (about 144 KB) in beta.13. It was removed in beta.15. Beta.16 has `--format json`, which prints the result without the envelope (release notes, not tested).

## Exit codes

Superseded: this table and the misspelled-parameter note above are from the beta.13 test of 2026-10-30. For `dotasset run`, retested 2026-11-02 on beta.15, see [`dotasset run` through the CLI](#dotasset-run-through-the-cli). The beta.16 release notes (2026-11-03, not tested) move a timeout to 14 and add 17 (unavailable) and 18 (awaiting input).

| Case | Exit code |
| :-- | :-: |
| Command succeeded | 0 |
| Bad arguments | 1 |
| Server-side failure (`COMMAND_FAILED`) | 6 |
| `job batch` where an op failed | **0** |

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

## Capture commands

Seen in beta.13:

`capture game_view`, `capture scene_view` and `capture screenshot`.

## `unity mcp`

- Runs a stdio MCP server. Its only subcommand in beta.13 is `configure`.
- `tools/list` returns 166 tools in one response of about 104 KB (roughly 26k tokens). There is no pagination and no option to load a subset.
- An agent pays that cost every session before making any call.

For comparison, one DotAsset run prints about 170–380 bytes (roughly 50–100 tokens) plus one line per target: a RemapReference migration printed 254–381 bytes and an EditMaterial dry run 170–235 bytes.

## Where DotAsset fits

Use the Unity CLI and `unity mcp` for general editor work: installs, builds, tests, the Console, captures, scene object edits covered by Undo. Use DotAsset for asset changes that must be safe and repeatable:

- **All or nothing per target.** A failed target restores its files and saves nothing.
- **Dry runs that show what would change.** Nothing is written without `-apply`.
- **Migrations.** Repoint references to an asset or script, moves, deletes that check for users.
- **Exit codes that report failure.** A run with a failed target exits non-zero (see the README).
- **Small output, and the editor can be closed.** Also runs on Unity 2022.3, which the Pipeline package does not support.

DotAsset does not add editor control (running C#, compiling, tests, builds, play mode, captures). Those stay with the Unity CLI and MCP servers. DotAsset grows by asset type and by migration instead.

Since DotAsset 0.11.0 the two meet: with `com.unity.pipeline` installed, `unity command dotasset run` and `unity command dotasset list` call DotAsset in the open editor or a warm `--serve` host, and `unity mcp` lists them. `unity command job batch` refuses `dotasset run`, so no batch claims to revert a DotAsset write. Tested 2026-11-02 with Pipeline 0.9.1-exp.1 and CLI 1.0.0-beta.15, see [`dotasset run` through the CLI](#dotasset-run-through-the-cli).

## `dotasset run` through the CLI

How to call it is in [AI-Guide.md](AI-Guide.md#through-the-unity-cli). Tested with Pipeline 0.9.1-exp.1 and CLI 1.0.0-beta.15.

- A run that exits 0 returns the result JSON (`--result-only` prints just that), the same as `--json`. Any other exit fails the command (the CLI exits non-zero) with `exit <code>, <summary>` and the run's lines as the message.
- The CLI's exit codes are its own, not DotAsset's:
  - 6: the run did not exit 0 or outlasted `--timeout` (not 14, the message says `504` and "did not complete within its N s timeout")
  - 13: the editor has no `dotasset` command (the package or `com.unity.pipeline` 0.9+ is missing)
  - 12: no editor or host has the project open
  - 2: a bad CLI argument
- `unity --help` marks with `*` the codes where the same command can succeed when run again, 12 among them. 6 is not one: read the run's log first, a timed-out run may still be writing.
- These codes are beta.15's. The beta.16 release notes (2026-11-03, not tested) give a timeout its own code, 14, and add 17 (unavailable) and 18 (awaiting input), both 6 before, so treat 6, 14, 17 and 18 alike: a run that may have written, read its log.
- An audit with issues fails the command (CLI exit 6). The message carries `exit 3` and an `output` line per file written (the report and its fix spec).
- MCP clients see `dotasset_run` marked destructive, because it takes `confirm`. That marking covers the Export and Audit runs too, which never write.
- Runs are reported after the open scenes they saved have settled, and wait for a queued run that is still settling.
- `unity command job batch` refuses `dotasset run` (`not_batchable`, it is async): DotAsset writes files that Undo cannot revert, so run it on its own, before or after the batch.
- The wrapper's flags (`--launch`, `--quit`, `--status`, the headless route) have no CLI form. With the editor closed, use `dotasset.py`, or start a warm host with `dotasset.py --serve` and the CLI reaches that host as it reaches the editor.

## Not tested yet

- Whether RQL queries save a scene's earlier unsaved edits.
- The `tools/list` sizes of third-party MCP servers (CoplayDev/unity-mcp, IvanMurzak/Unity-MCP).

These findings will be re-checked when the Production Pipeline launches and with the Unity 7 Preview.
