# DotAsset for Unity

Editor-only Unity package that lets scripts and AI agents do non-interactive asset operations, in five groups: Export / Import / Edit / Migrate / Audit. Its design follows uasset-workbench (Unreal), a separate project.

What it is for, in this order: the owner builds and ships own games with it, it is a homebrew version of the paid and free competitors, and it is a free alternative for others.

## How work comes in

A game is being made with the released version, and most changes come out of it:

1. The game's agents write what DotAsset could not do or did badly into the game's own `DotAsset-findings.md`: tried, happened, done instead
2. Triage: check each finding against the code here, with file and line. It becomes a fix, a new ability, a line in the docs, or is dropped with the reason. Report the list and stop
3. The owner gives the go
4. A test that fails on the old code, the fix, a patch release. A new ability waits for a minor

No package change for a game's sake without a finding. The game stays on its pinned tag until a release is out, never on this checkout or a branch, and is upgraded as Game-Start.md says. Nothing of the game comes into this public repository: no name, text, path or asset. Tests and docs rebuild the case with neutral names.

## Layout

```
Package/                the UPM package (com.alexmah.dotasset), git URL ?path=/Package
  Editor/Core/          shared: dispatcher, queue, batch entry, value codec, sessions, paths
  Editor/<Group>/       one <RunName>Command.cs per run
  Editor/UnityCli/      Unity CLI adapter, own asmdef, compiled only with com.unity.pipeline
  Editor/TextMeshPro/   the FontAsset kind of CreateAsset, own asmdef, compiled only with TextMeshPro
  Editor/UI/            Window > DotAsset
  Scripts~/dotasset.py  the wrapper (~ keeps Unity from importing it)
  Documentation~/       agent docs: one per group, AI-Guide.md, SKILL.md, Unity-CLI-and-MCP.md,
                        Game-Start.md, Own-Runs.md, GameTemplate/ (files a new game copies)
Docs/                   Comparison.md, Development.md
tests/                  python -m unittest discover -s tests (wrapper, naming and docs guards)
tests/frozen/           the names and JSON formats promised until 2.0.0, checked by test_surface.py and the
                        Frozen...Tests
tests/smoke/run_smoke.py         end-to-end in a real project, both routes
tests/editmode/run_editmode.py   EditMode tests in any test project, --filter runs a part of them,
                                 --graphics for the picture tests, which are skipped without it
examples/  tools/gen_meta.py  tools/compile_check.py (every test project's compiler, .NET 4.8, Standard 2.1)
tools/on_project.py     runs a command with a test project on this checkout's package
.github/workflows/      CI runs the Python tests on every push and pull request
Version.md              release notes
```

The test projects load the main checkout's package, so run every Unity test through `python tools/on_project.py --project <dir> -- <command>`, from a worktree and the main checkout alike. compile_check and EditMode need Unity and run locally.

## Frozen names and formats

`tests/frozen` holds what is promised until 2.0.0. A BREAK needs a major release, an ADDED name is fine in any release. Both fail until approved: run the Frozen tests in a test project, then `python tests/test_surface.py --update --project <test project>` (`--breaking` too for a BREAK, only when the owner or the task asks for it). Without `--project` it takes only what it reads from the source.

On Unity 2022.3.18 the whole EditMode suite crashes the editor in the setup of `UnwritableAssetTests`: use `--filter` there and run the whole suite on another project.

## Versioning and release

The version lives in `Package/Editor/Core/DotAssetVersion.cs`, `Package/package.json` and `VERSION` in `Package/Scripts~/dotasset.py`. The README, `SKILL.md`, `Game-Start.md`, `Export.md`, `Package/Documentation~/GameTemplate/CLAUDE.md` and `Docs/Development.md` name it too, the unit tests find one left behind. `Docs/Comparison.md` names it as well, and no test checks that one. Change all and add `### <version>` at the top of `Version.md`.

Patch for fixes, test upgrades and docs. Minor for anything new to call: a run, op, spec key, argument or wrapper option. A breaking change is a major, only when the owner asks for it. What is deprecated keeps working until then, with a warning. A verified fix ships as its own patch release, a minor carries the new features plus only the fixes found while building them.

No release step (bump, matrix, tag) starts without the owner's go. Order: implement, `python tools/gen_meta.py` if a file was added, `python tools/compile_check.py`, unit tests, EditMode tests (the whole suite without `--graphics`, which fails three frozen format tests, then `--graphics --filter PictureExportTests`), bump the version, `Version.md`, docs and the README's pin, sample, known problems and the dates under Tested Unity versions, commit and push, CI green, smoke matrix (slow, so last), tag, GitHub Release.

Test before smoke: every change carries a Python unit test or EditMode test that fails on the old code and passes on the new, before any smoke run. Move logic where a test can reach it if needed. Red first: run it on the parent commit and put the red result in the commit message. A reported issue whose test does not fail there is "not reproduced" and dropped, not investigated further (rule compliance and pure test additions are exempt). The smoke step adds only what one process cannot show: both routes, editor open, a real import, another program holding a file.

A release needs the smoke test to pass on every tested Unity version (2022.3, 6.0, 6.3, 6.7) and the larger project, headless (most steps through a `--serve` host) and with the editor open (`--launch` before, `--quit` after). How often depends on the risk:

- Patch: one pass
- Minor or major: three passes in a row. The same for a patch that changes how DotAsset starts, talks to or closes Unity, how it saves and undoes, or the smoke test itself
- After a failed run, in any release: find the cause first, then that project needs three clean passes in a row

Then an annotated `v<version>` tag whose message carries the passes per project and route. Never edit the package or smoke test while a pass runs.

## Code rules

- Allman braces, 4-space indent, `//` comments only (no `///` or `/** */`), no semicolons inside comments as sentence breaks
- C# 7.3 and APIs present in both .NET Standard 2.1 and .NET Framework 4.8 (no `string.Contains(char)`, `switch` expressions or `using var`)
- Every Unity API must exist in 2022.3 and 6000.x (when unsure, check the UnityCsReference repository of Unity-Technologies, branches 2022.3 and 6000.3). Avoid APIs Unity 6 marks `[Obsolete]`
- No project-specific names, prefixes or asset paths in the package or docs, examples use neutral names
- Exit codes through `ExitCode` (Success 0, Failed 1, Refused 2, IssuesFound 3), never bare ints. IssuesFound is for Audit only. Unknown 4 is the wrapper's alone, a command never returns it
- Never save the whole project (`AssetDatabase.SaveAssets`) from a command, save exactly the targets (`SaveAssetIfDirty`, `SaveAsPrefabAsset`, `SaveScene`)
- Writes are all or nothing per target: `PrefabSession`, `SceneSession`, `AssetSnapshot` or an undo group. A failed target logs `ctx.FailTarget(target, reason)` and saves nothing
- Edit and Migrate runs never write without `-apply`. Call `ctx.Keep(target, path)` or `ctx.TryKeep` before every write, never `RunJournal.Keep` in a run (it journals the file and refuses in a dry run, `SaveAssetIfDirty` skips the save hook) and write text files through `DotAssetPaths.ReplaceText`

## Group rule

Name suffix `Export` is Export, suffix `Import` or prefix `Create` is Import, prefix `Edit` is Edit, prefix `Audit` is Audit, else Migrate, checked in that order. Prefixes match letters, not words: `EditorTidy` is Edit. Written twice, in `Groups.Resolve` (ExitCodes.cs) and `resolve_group` (dotasset.py), change both. Tests check every command sits in the folder its name resolves to.

## Adding a run

1. Pick the group by the rule above. Create `Package/Editor/<Group>/<RunName>Command.cs`, `public sealed class <RunName>Command : DotAssetCommand`
2. Header comment: one line of purpose, one `// Usage:` line, a `// Documentation~/<Group>.md` line
3. Override `Summary`, `Arguments` (every `-key` it reads, the group's common arguments are added), `Execute`. An Import run also overrides `WritesWithoutApply` to return true, the registry refuses it otherwise
4. Export: write through `ExportHelper.Header` and `ExportHelper.Save` (under `Library/DotAsset/Export`, with `ExporterVersion` and `ExportType`). Audit: use `AuditReport`
5. `python tools/gen_meta.py` (git-installed packages ignore files without a `.meta`)
6. Write its EditMode test (a unit test requires one). Update `Package/Documentation~/<Group>.md`, `Package/Documentation~/SKILL.md`, the decision table in `Package/Documentation~/AI-Guide.md`, the README matrix for a new asset type, and `Version.md`
7. `python tools/compile_check.py` and `python -m unittest discover -s tests`
8. A smoke step only for what one process cannot show, reading the result back through an export, never the exit code alone: name the reason in `NEEDS` in `tests/smoke/run_smoke.py`, then run `python tools/on_project.py --project <test project> -- python tests/smoke/run_smoke.py --project <test project> --clean` headless and with the editor open. Otherwise the check is an EditMode test
