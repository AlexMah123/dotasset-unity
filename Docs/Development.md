# Development

How DotAsset works inside, how to add a run, and how it is tested. The code rules are in [.claude/CLAUDE.md](../.claude/CLAUDE.md).

## Where changes come from

DotAsset is used to make a game, and most changes start there. The game keeps a list of what DotAsset could not do or did badly. Each entry is checked against the code, the maintainer decides, and a fix gets a test that failed before it. Fixes ship as patch releases, new abilities as minor ones. The game uses released versions only. An issue on GitHub goes the same way: say what you tried, what happened and what you did instead.

## How it works

```
                         ┌───────── editor open ──────────┐
python dotasset.py ──┬──▶│ Library/DotAsset/Queue/pending │──▶ TaskQueue (main thread) ──┐
                     │   └────────────────────────────────┘                              │
                     │                                                                   ├─▶ RunDispatcher ─▶ command ─▶ RunResult JSON
                     │   ┌──────── editor closed ─────────┐                              │
                     └──▶│ Unity -batchmode               │──▶ Cli.Run ──────────────────┘
                         │   -executeMethod               │
                         │   DotAsset.Cli.Run             │
                         └────────────────────────────────┘
```

- The wrapper finds the project from the current directory (or `--project`), and the editor from `ProjectSettings/ProjectVersion.txt` through Unity Hub's install folder (or `--unity`, or `DOTASSET_UNITY`).
- The editor writes a heartbeat (`Queue/.alive`, its pid and state) every 2 seconds. The wrapper trusts the pid only when it belongs to a live Unity process, so a heartbeat left by a crash is ignored.
- When Unity holds the project (`Temp/UnityLockfile` locked) but no heartbeat is up yet, the editor is still starting or compiling. The wrapper waits instead of starting a second Unity that would fail on the lock.
- Headless runs of one project take turns through `Queue/batch.lock`, held for the whole run and released by the OS if the wrapper dies.
- Queue states: `ready`, `busy`, `compiling`, `importing`, `playmode`, `reloading`, `starting`, `paused`. Tasks wait until the editor is `ready`.
- Both routes return the same `RunResult` (exit code, summary, every log line, outputs).
- A scene open in the editor is edited in place on one undo group. When Unity completes something on a later frame (a new Light gets its baking state), the queue saves the scene again before it reports the run.
- Exports go to `Library/DotAsset/Export/<AssetPath>_<timestamp>.json`, the time in UTC, the newest 10 per asset kept. Run logs go to `Library/DotAsset/Logs/`, the newest 200 kept. Apart from the assets a run is asked to change, and the wrapper file if you copy it to the project root, everything DotAsset writes stays under `Library/DotAsset/`, which version control ignores, unless `-outdir` or `-report` names another place.

## Layout

```
Package/                  the UPM package (com.alexmah.dotasset)
  Editor/Core/            dispatcher, task queue, headless entry, value codec, sessions
  Editor/<Group>/         one <RunName>Command.cs per run
  Editor/UnityCli/        the Unity CLI adapter, compiled only with com.unity.pipeline
  Editor/TextMeshPro/     the FontAsset kind of CreateAsset, compiled only with TextMeshPro
  Editor/UI/              Window > DotAsset
  Scripts~/dotasset.py    the wrapper
Package/Documentation~/   the manual for agents, ships in the package
Docs/                     this page and the comparison
tests/                    wrapper tests and naming-rule checks, tests/smoke/, tests/editmode/
tests/frozen/             the names and JSON formats promised until 2.0.0
tests/test_surface.py     compares the source with tests/frozen, --update approves a change
examples/                 agent tasks done with DotAsset, e.g. npc_scenario.py
tools/gen_meta.py         writes missing .meta files
tools/compile_check.py    compiles the package with each test project's Unity compiler
tools/on_project.py       runs a command with a test project on this checkout's package
```

## Writing your own run

[Own-Runs.md](../Package/Documentation~/Own-Runs.md), part of the package, says how: where the file goes, the name rule, two examples and which C# names stay stable.

A run inside this repository goes into the folder its group resolves to.

## Running the tests

The tests that need Unity run in a test project that installs the package from this checkout. When the project points at another checkout, put `python tools/on_project.py --project <project> --` before the command. It switches the project over and back, and lets one caller at a time in.

- `python -m unittest discover -s tests` runs the wrapper tests against a fake editor and a fake Unity. They cover both routes, the startup wait, fallback, quoting, timeouts, exit codes (the unknown outcome and `--result` included) and log clean-up. CI runs them on Python 3.8, 3.9 and the newest 3.x.
- `python tests/editmode/run_editmode.py --project <project>` runs the EditMode tests in any test project, `--filter "EditRunTests;PlanTests"` runs a part of them while you work. Unity runs without a graphics device there, `--graphics` gives one to the tests that look at the pixels of a picture, which are skipped otherwise. They run every command in process on assets they create: each Export is read back, each Edit run is dry run and then applied, each Migrate run is checked on disk, and each Audit run finds a seeded issue that its fix spec then fixes. They also cover the YAML rewriters, the value codec, the argument parser and the registry.
- `python tests/smoke/run_smoke.py --project <project> --clean` runs every group end to end in a real project, under `Assets/DotAssetSmoke`. Run it with the editor closed, then again after `--launch`. `--only "edit asset,delete"` runs just the named steps after `create`, and `--keep-going` does not stop at the first failure.
- `tests/frozen` holds the run names, arguments, spec keys, value forms and result shapes. `test_surface.py` and the `Frozen...Tests` fail on a change until `python tests/test_surface.py --update --project <project>` approves it (`--breaking` for a removal or a changed type).
- `python tools/compile_check.py` compiles the package with each test project's Unity compiler, plus .NET Framework 4.8 and .NET Standard 2.1.
- `python tools/gen_meta.py` goes after adding a file. A git-installed package ignores files without a `.meta`.

## The release bar

A release needs the smoke test to pass on every [tested Unity version](../README.md#tested-unity-versions), with the editor closed and open: once for a patch, three times in a row for a minor or major release and for a patch that touches how DotAsset starts, talks to or closes Unity, how it saves and undoes, or the smoke test. After a failed run its cause is found first, then that project has to pass three times in a row. For v1.2.0 that was 30 of 30 runs, over four version projects and a larger one of about 2,000 assets (textures, materials, prefabs and scenes). Patches within a tested version are expected to work, since Unity keeps the API stable within a version. Rerun the smoke test when you move to a new Unity version.

On 2026-10-25, runs over that whole larger project took 3.5 to 6 seconds headless and under 2 seconds with the editor open. These times have not been measured again since.

## What the smoke test checks

It shows that the whole chain works in a real project, on both routes. What one Unity process can show, like `RenameField`, `RenameSerializeReferenceType` or the texture audit, is checked by the EditMode tests instead.

Every write is read back through an export. An exit code alone never counts as a pass.

| Area | Checked |
| :-- | :-- |
| Setup | The project runs this repository's DotAsset version, with every run registered in the group its name gives |
| Import | `CreateAsset` builds a material, a prefab with components, a prefab variant with an override, an Animator Controller with states and a transition, and a scene with a prefab instance. A physics material it makes is put on a collider. Running the same spec again skips what exists and changes nothing |
| Export | Every export names its type and version in its header. `AssetReferenceExport` lists the prefab as a user of its material, `TypeCatalogExport` lists `Rigidbody.m_Mass` with its default, and `ShaderExport` finds a built-in shader by name. Writing an export's properties back leaves the export identical. `PictureExport` writes a picture of the size asked for |
| Edit | `EditPrefab` adds, sets and removes. `EditScene` adds a Light and overrides an instance. `EditMaterial` and `EditAsset` set a render queue. `Duplicate` copies an object in the open scene. A sprite sheet is sliced again after its image grew, and a prefab still shows the same sprite. `EditAnimatorController` adds a transition and renames a parameter, along with every condition that reads it. `ArrayOps` Append, Insert and Remove land where they should. A Particle System's start lifetime and emission rate are set through their module paths |
| Project settings | `EditProjectSettings` sets a name, a bundle id, gravity, a layer and a layer pair. The files and the exports have them, a new Unity process loads them, `EditScene` puts an object on the new layer, and the undo gives the files their bytes back |
| Files on disk | A script and a PNG written by another program are used by the very next run, on both routes. While a script does not compile every run names its first error, and no longer once it is fixed. With the editor open, a scene changed on disk stops a run that writes, and `--open-scene` loads it |
| Dry runs | Every Edit and Migrate run without `-apply` leaves the files as they were. A dry run in the open editor leaves nothing behind for the next run to save. A run that saves, moves, deletes and creates without `-apply` is refused, and every file is left as it was |
| Registration | An Import run that does not declare `WritesWithoutApply` is left out of the registry: running it is refused with the reason, and the catalog lists it under `Rejected` |
| All or nothing | An edit with one bad op fails the target and saves none of it. A misspelt argument (`-aply`) is refused |
| Migrate | `DuplicateAsset` copies, `RemapReference` swaps the reference, `MoveAsset` keeps it working, `ResaveAsset` rewrites the files without changing what they hold, and `DeleteAsset` deletes an unused asset but refuses one still in use. One of them also writes in a Unity started for it alone. `RemapScript` moves a prefab's component to another script by GUID with its field value kept, `RebindAnimation` moves a clip's curves to a renamed path and its children, leaving other paths alone, and `RenameShaderProperty` renames a material's saved color and back with the value kept |
| Undo | `-run=last` refuses the run of another `--caller`. A file another program holds fails the undo, which goes through once the file is free. A run that died with its Unity is recovered by the next one and can be undone |
| Audit | A seeded issue to find: a reference to a deleted material (R1), a Missing Script written into a prefab (R2), a keyword the shader does not declare (M5), and an orphan prefab with its material (U1) next to materials a `Resources` and an `Editor` folder keep. The audit's own fix spec, run dry and then with `-apply`, must clear it, and `RemoveMissingScripts` must leave the prefab's other components alone |
| Read only | A full set of exports over the edited assets changes no byte on disk |
| Unsaved work | With the editor open, a material, a controller and a prefab are given unsaved changes. Every run that writes refuses them, the files stay byte-identical, and the changes are still there to save afterwards. The changes are made by small helper runs the smoke test installs as `Packages/com.alexmah.dotasset.smoke` in the test project, compiled at the next Unity start |
| Your project | The run fails if anything in `Assets/` outside `Assets/DotAssetSmoke`, in `ProjectSettings/` or in `Packages/` changed (its own helper package and `packages-lock.json` aside), or if it leaves a Unity log behind. It stops at the first failure (`--keep-going` runs the rest, `--only "edit asset,delete"` runs just the named steps after `create`) and removes its folder however the run ends, Ctrl+C included |

The Missing Script, `RebindAnimation` and `RemapScript` steps write files to disk. Headless, the host restarts so Unity reads them. With the editor open, the smoke helper refreshes the editor and waits until the new scripts have compiled.

With the editor open, the smoke test opens `Smoke.unity` in your editor, runs `EditScene` on it dry and with `-apply` (one undo group), and then reopens the scenes you had. It does the same with `RemoveMissingScripts` on an open scene that holds a Missing Script, and checks the scene's other components stay. Please open issues with the Console output.

## An agent task, end to end

An agent can do much of an asset task without DotAsset, by editing the YAML or by writing a one-off editor script. We tried a small, typical one to see where the difference lies:

1. Make an NPC prefab: an empty root with a nested cube
2. Change the cube to a cylinder and its material to green
3. Write a script that wanders inside a sphere and idles, and attach it to the root
4. Place 100 NPCs in a 10 x 10 square, 10 units apart
5. Make a second prefab, a plain cube
6. Find the NPCs in the scene and swap them for cubes in a checkerboard
7. Save and check the result

| Approach | What happens |
| :-- | :-- |
| Edit the YAML | Fine for the first steps. The swap means pointing 50 prefab instances at another prefab and rewriting every override that targets the old prefab's objects. A wrong fileID does not fail, it leaves a broken asset that nothing reports until someone opens Unity |
| One-off editor script | Works, and Claude can write it. But each task rebuilds part of what DotAsset already is, without a dry run, without all-or-nothing writes, and without a way to read the result back. Running Unity by hand has its own traps: a batch run started directly empties the scene setup the editor reopens |
| DotAsset | Every step is a known run with a known result. The swap is proved by a dry run before it is written, and every step is read back through an export: 50 NPCs and 50 cubes, rows alternating `P N P N` and `N P N P`, every position kept, no broken reference |

[`examples/npc_scenario.py`](../examples/npc_scenario.py) is that task with every check. Run it with the editor closed: `python examples/npc_scenario.py --project <project>`. It creates `Assets/NpcDemo` and removes it at the end.
