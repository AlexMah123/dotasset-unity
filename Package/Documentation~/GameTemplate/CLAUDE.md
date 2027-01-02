# This game

A Unity project that agents work in without a Unity window. Run every command from the project root.

## Assets

- Use the `dotasset` skill (`.claude/skills/dotasset/SKILL.md`) to read, create, change, move or delete an asset.
- Never edit `.prefab`, `.unity`, `.asset`, `.mat` or `.meta` files by hand, and never invent a GUID or fileID.
- Export first, then dry run, read the `plan:` lines, then `-apply`, then export again.
- Add `--caller <your name>` to every `dotasset.py` call. Then `UndoRun -run=last` and `--quit` only touch your own work.
- Spec files go into `Specs/`, which Git ignores. Commit a script that writes a long spec.
- `CreateAsset` skips what exists. Change a prefab with `EditPrefab`: deleting and creating it gives a new GUID, and every scene that holds it loses it.
- What DotAsset could not do or did badly goes into `DotAsset-findings.md` in the folder `Docs`: what you tried, what happened, what you did instead.
- `Assets/InputSystem_Actions.inputactions` is JSON and may be edited as text. Keep every `id`, give a new entry a new one.

## Compile, test, build

- One Unity at a time has the project. Start it once with `python dotasset.py --serve --caller <your name>`, close it with `--quit` and the same caller.
- While it runs: `unity recompile` after every script change, then `unity command test run --mode EditMode`.
- While it is closed: `unity test --mode EditMode`, and
  `unity build --target StandaloneWindows64 --output Builds/Windows/Game.exe --no-tail`.
- Before a build, and after many asset changes: `python dotasset.py AuditAll --agent --caller <your name>` runs every audit at once. Exit 3 means it found something, the first `out:` file says where.
- `--serve` does not come up: often the scripts do not compile, the lines below its error show why.
- Pictures of the game come from a PlayMode test with Unity closed (`unity test --mode PlayMode`). `--serve` has no graphics device without `--graphics`.
- Checks make no sound, somebody may work at the computer. A Unity without a window is muted already, set `DOTASSET_SILENT=0` for a test that measures the sound at the `AudioListener`. A build is not: start it for a check with an argument of its own that sets `AudioListener.volume = 0`.
- A task is done when the scripts compile, the tests pass and an export shows the change. Say so if one was not run.
- A run warns `files written to disk were not imported`: something holds unsaved work, and the warning names the file. `--quit`, then `--serve` again.

## Git

- Commit each working change with its `.meta` files. Never commit `Library`, `Logs`, `Builds` or `Specs`.
- Several agents: one Git worktree each, with its own copy of `Library`, and one owner per prefab and scene.

## Versions

- DotAsset is pinned in `Packages/manifest.json`: `https://github.com/AlexMah123/dotasset-unity.git?path=/Package#v1.1.2`
- To upgrade: change the tag, run `python dotasset.py --list`, then copy `Scripts~/dotasset.py` to the project root and
  `Documentation~/SKILL.md` to `.claude/skills/dotasset/` from `Library/PackageCache/com.alexmah.dotasset@*/`.
- Do not change the Unity version, link Unity Cloud or sign in without asking the owner.
