# This game

A Unity project that agents work in without a Unity window. Run every command from the project root.

## Assets

- Use the `dotasset` skill (`.claude/skills/dotasset/SKILL.md`) to read, create, change, move or delete an asset.
- Never edit `.prefab`, `.unity`, `.asset`, `.mat` or `.meta` files by hand, and never invent a GUID or fileID.
- Export first, then dry run, read the `plan:` lines, then `-apply`, then export again.
- Add `--caller <your name>` to every `dotasset.py` call. Then `UndoRun -run=last` and `--quit` only touch your own work.
- Spec files go into `Specs/`, which Git ignores.
- `Assets/InputSystem_Actions.inputactions` is JSON and may be edited as text. Keep every `id`, give a new entry a new one.

## Compile, test, build

- One Unity at a time has the project. Start it once with `python dotasset.py --serve --caller <your name>`, close it with `--quit` and the same caller.
- While it runs: `unity recompile` after every script change, then `unity command test run --mode EditMode`.
- While it is closed: `unity test --mode EditMode`, and
  `unity build --target StandaloneWindows64 --output Builds/Windows/Game.exe --no-tail`.
- A task is done when the scripts compile, the tests pass and an export shows the change. Say so if one was not run.
- A run warns `files written to disk were not imported`: something holds unsaved work, and the warning names the file. `--quit`, then `--serve` again.

## Git

- Commit each working change with its `.meta` files. Never commit `Library`, `Logs`, `Builds` or `Specs`.

## Versions

- DotAsset is pinned in `Packages/manifest.json`: `https://github.com/AlexMah123/dotasset-unity.git?path=/Package#v0.14.0`
- To upgrade: change the tag, run `python dotasset.py --list`, then copy `Scripts~/dotasset.py` to the project root and
  `Documentation~/SKILL.md` to `.claude/skills/dotasset/` from `Library/PackageCache/com.alexmah.dotasset@*/`.
- Do not change the Unity version, link Unity Cloud or sign in without asking the owner.
