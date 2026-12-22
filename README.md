# DotAsset for Unity

![Unity](https://img.shields.io/badge/Unity-2022.3%20%7C%206000.x-black?logo=unity)
![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)
![Status](https://img.shields.io/github/v/tag/AlexMah123/dotasset-unity?sort=semver&label=preview&color=orange)

DotAsset lets scripts and AI agents read, create, edit, move and check Unity assets through one command line, with the editor open or closed. It is a free, editor-only package for Unity developers who want asset changes they can review, repeat and take back.

Its design follows [uasset-workbench](https://github.com/hchia93/uasset-workbench) by [hchia93](https://github.com/hchia93), a tool for Unreal Engine.

## What it adds to editing the files

Unity stores most assets as YAML text, so a script or an agent can already open them. Changing them safely is the hard part: a wrong ID or a broken override does not fail when you save it. DotAsset adds:

- **Readable exports.** References come out as asset paths, not as `{fileID, guid, type}`.
- **Creation through Unity.** Prefabs, scenes, materials and controllers, without inventing IDs.
- **A dry run** for Edit and Migrate runs, which shows what would change.
- **All or nothing.** A target that fails is not saved.
- **Undo.** Every writing run keeps a journal, and `UndoRun` puts the files back.
- **Changes across the project.** Move assets, swap every use of an asset, repair missing scripts, keep values after a rename.
- **Audits** for missing references, unused assets, textures, materials, meshes and audio, most with a ready fix.

To change one value in one file, a plain edit is just as good. DotAsset pays off as a change touches prefabs, scenes and references. It does not compile, test or build your game.

## Try it in five minutes

You need Unity 2022.3 or 6000.x on Windows (signed in once in Unity Hub), Git on your PATH, and Python 3.8 or newer. If `python` answers "Python was not found", that is the Microsoft Store alias: install Python.

**1. Add the package.** In Unity: Window > Package Manager > + > Add package from git URL.

```
https://github.com/AlexMah123/dotasset-unity.git?path=/Package
```

Without a Unity window, add it to `dependencies` in `Packages/manifest.json` instead:

```json
"com.alexmah.dotasset": "https://github.com/AlexMah123/dotasset-unity.git?path=/Package#v0.13.2"
```

`#v0.13.2` pins the version, in the window too. Unity adds the one package it depends on, `com.unity.nuget.newtonsoft-json`, by itself.

**2. Get the wrapper.** In `Window > DotAsset`, click **Copy dotasset.py**. It puts one Python file without dependencies at the project root. Without a window, download the same file (in PowerShell write `curl.exe`):

```bash
curl -o dotasset.py https://raw.githubusercontent.com/AlexMah123/dotasset-unity/v0.13.2/Package/Scripts~/dotasset.py
```

Copy it again after every upgrade, because an old copy runs without saying so. Run the next commands from the project folder. With the editor closed, each command starts Unity in the background, and the first one also imports the project.

**3. Create a prefab.** Save this as `create.json` in the project folder:

```json
{
  "Assets": [
    { "Kind": "Prefab", "Path": "Assets/Demo/Crate.prefab", "Components": ["BoxCollider", "Rigidbody"] }
  ]
}
```

```bash
python dotasset.py CreateAsset --args "-spec=create.json"
```

`CreateAsset` writes at once. It never overwrites an existing asset.

**4. Edit it, dry run first.** Save this as `edit.json`:

```json
{
  "Targets": [
    { "AssetPath": "Assets/Demo/Crate.prefab",
      "Ops": [ { "Op": "Set", "Path": "Crate", "Component": "Rigidbody", "Properties": { "m_Mass": 5 } } ] }
  ]
}
```

```bash
python dotasset.py EditPrefab --args "-spec=edit.json"          # dry run
python dotasset.py EditPrefab --args "-spec=edit.json -apply"   # write
```

The dry run prints (trimmed):

```
DotAsset 0.13.2, Unity 6000.3.27f1, batchmode
dry run, nothing is written. Add -apply to write.
set m_Mass on Rigidbody on 'Crate'
Assets/Demo/Crate.prefab: 1 op(s) would apply
EditPrefab dry run passed, 0 warning(s), 0 error(s), 0.6s
plan: 1 change in 1 target
plan: Assets/Demo/Crate.prefab [Rigidbody on 'Crate'] m_Mass: 1.0 -> 5.0
```

**5. Read it back, then take it back.**

```bash
python dotasset.py PrefabExport Assets/Demo/Crate.prefab
python dotasset.py UndoRun --args "-run=last -apply"
```

The export is a JSON file under `Library/DotAsset/Export/`. It lists the values that differ from a fresh component:

```json
{ "Type": "Rigidbody", "Properties": { "m_Mass": 5.0 } }
```

`UndoRun` puts the mass back to 1. To remove the prefab too, run the `undo with:` command that `CreateAsset` printed.

## Five groups

| Group | Runs |
| :-- | :-- |
| **Export**: read as JSON | `PrefabExport` `SceneExport` `AssetExport` `MaterialExport` `AnimatorControllerExport` `AnimationClipExport` `TimelineExport` `ImporterExport` `AssetReferenceExport` `TypeCatalogExport` `CommandCatalogExport` |
| **Import**: create from a spec | `CreateAsset` |
| **Edit**: change existing assets | `EditPrefab` `EditScene` `EditAsset` `EditMaterial` `EditImporter` `EditAnimatorController` `EditAnimationClip` |
| **Migrate**: changes across the project | `MoveAsset` `DuplicateAsset` `DeleteAsset` `ResaveAsset` `RemapReference` `RemapScript` `RenameField` `RenameSerializeReferenceType` `RemoveMissingScripts` `RebindAnimation` `RenameShaderProperty` `UndoRun` |
| **Audit**: find problems | `AuditMissingReference` `AuditTexture` `AuditMaterial` `AuditMesh` `AuditAudio` `AuditUnusedAsset` |

The groups fit together: an export's `Properties` block is what a `Set` op takes, and an audit writes a `.fix.json` that the matching run takes as it is. `python dotasset.py --list` prints every run, your own included.

## Supported assets

| Asset | Export | Create | Edit | Migrate | Audit |
| :-- | :-: | :-: | :-: | :-: | :-: |
| Prefab, prefab variant | ✓ | ✓ | ✓ | ✓ | ✓ |
| Scene | ✓ | ✓ | ✓ | ✓ | ✓ |
| ScriptableObject | ✓ | ✓ | ✓ | ✓ | ✓ |
| Material | ✓ | ✓ | ✓ | ✓ | ✓ |
| Animator Controller | ✓ | ✓ | ✓ | ✓ | ✓ |
| Animation clip (`.anim`) | ✓ | ✓ | ✓ | ✓ | references |
| Timeline (needs `com.unity.timeline`) | ✓ | | | ✓ | references |
| Texture, model, audio import settings | ✓ | | ✓ | ✓ | textures, references |
| Other native assets | ✓ | | ✓ | ✓ | references |

## Use it with an AI agent

- **Skill.** Copy [Docs/SKILL.md](Docs/SKILL.md) from this repository to `.claude/skills/dotasset/SKILL.md` in your Unity project. An agent without the repository can fetch it from `https://raw.githubusercontent.com/AlexMah123/dotasset-unity/v0.13.2/Docs/SKILL.md`. [Docs/AI-Guide.md](Docs/AI-Guide.md) is the full manual.
- **Command line.** Add `--agent` for short output: the line `exit <code> <summary>`, errors, outputs and planned changes. A line with the task ID can come first.
- **MCP**, on every supported Unity version, editor open or closed:

  ```bash
  claude mcp add dotasset -- python C:/Work/Project/dotasset.py --project C:/Work/Project --mcp
  ```

- **Unity CLI**, on Unity 6 with `com.unity.pipeline` 0.9 or later, in an open editor or a `--serve` host:

  ```bash
  unity command dotasset run --name MoveAsset --args "-from=Assets/Demo/A.mat -to=Assets/Demo/B.mat"
  ```

  It is a dry run until you add `--confirm true`. Tested with Unity CLI 1.0.0-beta.15 and `com.unity.pipeline` 0.9.1-exp.1, not yet with the stable releases.

With the editor open, a run goes to the editor's task queue. With it closed, the wrapper starts Unity without a window. For many runs in a row, `--serve` keeps one such Unity up until `--quit`. `--launch` and `--open-scene` drive an editor when nobody is at the machine.

## How writes stay safe

- **Dry run.** Edit and Migrate runs write nothing without `-apply`. `CreateAsset` writes without it.
- **All or nothing.** A failed target saves nothing. A Migrate run also rolls back its other targets, Edit and Import runs do that with `-atomic`.
- **Strict input.** Unknown arguments and spec keys are refused. A value of the wrong type fails its target.
- **Your unsaved work.** A run refuses to write an asset or scene that has unsaved changes in the editor.
- **Undo.** `UndoRun` restores the files a run changed, and refuses if one changed again since. The newest 30 journals are kept, so version control is still your backup.

Most writes go through Unity's own API. `RemapScript`, `RenameField` and `RenameSerializeReferenceType` rewrite the YAML text and let Unity import it again, which needs Asset Serialization Mode set to Force Text.

## Exit codes

| Code | Meaning |
| :-: | :-- |
| 0 | Success, or a dry run that would succeed |
| 1 | A target failed, or Unity failed before the run started |
| 2 | Refused: unknown run or argument, bad spec, or an editor that cannot take the task |
| 3 | Audits only: the run worked and found issues |
| 4 | Unknown: a run that could write started, and the wrapper lost track of it. Check `--result <task>` before you retry |

`--json` prints the full result. [Stability](Docs/AI-Guide.md#stability) says what scripts can rely on.

## Tested Unity versions

DotAsset is a preview until 1.0.0. Until then a minor release can change arguments and formats, and [Version.md](Version.md) marks each breaking change. Every release passes the smoke test three times in a row on these versions, with the editor closed and open:

| Unity | Version tested | Result | Date |
| :-- | :-- | :-- | :-- |
| 6.6 | 6000.6.7f1 | passes | 2026-11-12 |
| 6.3 LTS | 6000.3.27f1 | passes | 2026-11-12 |
| 6.0 LTS | 6000.0.85f1 | passes | 2026-11-12 |
| 2022.3 LTS | 2022.3.18f1 | passes | 2026-11-12 |

[Docs/Development.md](Docs/Development.md) lists what that test checks.

## Limits

- Runs start from the command line or an agent. The DotAsset window shows the queue and logs.
- Unity must be able to open the project. A project that does not compile cannot run without a window.
- Only Windows is tested. The wrapper has macOS and Linux code paths that nothing confirms.
- `CreateAsset` makes folders, ScriptableObjects, materials, prefabs, variants, Animator Controllers, animation clips and scenes. It cannot make Input Actions, Timelines, physics materials, render textures or most other native types.
- No run edits Input Actions, the tracks of a Timeline, or project settings such as tags and layers.
- `RenameField` handles top-level fields only. No run follows a renamed C# method that a button or event calls.

**Known problems in 0.13.2**, found after its release:

- `DeleteAsset Assets` with `-apply` deletes the whole `Assets` folder, and `UndoRun` cannot bring it back (the Recycle Bin can, unless `-permanent` was given). Delete folders inside it instead.
- When another program holds one of several target files, a rollback or an undo can stop at that file and leave the others changed. Commit before a large run.
- `EditAsset` on a file in `ProjectSettings/` reports success, but Unity writes the file only when it closes, and no journal is kept. Do not use it there.
- After you rename a `[SerializeReference]` class, `RenameSerializeReferenceType` misses values that a prefab variant or a scene overrides, and `AuditMissingReference` does not report missing ones in prefabs. `ResaveAsset` on such a prefab deletes that data. Rename first, check the values, and only then resave.
- `EditImporter` slices a sprite sheet correctly once. A second raw list without each sprite's IDs can make prefabs show another frame.
- `RemapReference` reports success on UXML, USS and Shader Graph files but does not change them. `MoveAsset` breaks links that a UXML or USS file holds as a path.
- With `--agent`, a dry run lists changed values and files, but not added, removed or deleted objects. Leave `--agent` out to see those.
- A `--serve` host does not notice files you add or change on disk, such as a new script. Restart it with `--quit` and `--serve`.

## Compared with other tools

Checked 2026-12-23 from documentation and source code. The other tools were not run.

| Tool | Free | Editor closed | Best for |
| :-- | :-: | :-: | :-- |
| **DotAsset** | ✓ | ✓ | Asset migrations and audits with a dry run and undo |
| Unity CLI with `com.unity.pipeline` (official) | ✓ | ✓ | Builds, tests, general editor commands |
| MCP servers (IvanMurzak, CoplayDev, AnkleBreaker) | ✓ | some | Interactive agent work in the editor |
| unity-cli-loop, UniCli | ✓ | some | Compile, test and debug loops |
| Asset Usage Detector | ✓ | – | Finding and replacing references |
| Maintainer 2, Find Reference 2, Asset Hunter PRO | paid | – | Browsing references and unused assets |
| Odin Validator, RefSafe Pro, Editor Doctor Pro | paid | some | Many more validation checks |
| Relink, Reserialize | paid | ✓ | Guided repair after a rename |

– means not documented. For some jobs DotAsset is a free alternative to paid tools: missing scripts, unused assets, replacing references, renamed fields. It does not replace any of them as a whole. [Docs/Comparison.md](Docs/Comparison.md) has the details, feature by feature.

They combine well: let the Unity CLI or an MCP server compile, test and build, and call DotAsset for asset changes.

## Troubleshooting

| Symptom | Cause and fix |
| :-- | :-- |
| `python` opens the Microsoft Store | It is a Windows alias. Install Python 3.8+ or call a real interpreter by path |
| `no Unity <version> found` | Pass `--unity <path>` or set `DOTASSET_UNITY` |
| A task waits and never runs | The editor is compiling, importing, paused, in play mode or showing a dialog. Check `--status` |
| `another DotAsset headless run has the project, waiting` | Runs without a window take turns. For many runs, start `--serve` once |
| `--launch` times out | Compile errors, a Safe Mode prompt or a license dialog. The error names the log |
| A scene cannot be created or opened | The editor shows an unsaved Untitled scene. Save it first |
| `--quit` is refused | Unsaved changes, or another caller started that editor. Check before `--force` or `--not-mine` |

## Documentation

- [AI-Guide](Docs/AI-Guide.md): which run to use, call templates, pitfalls
- [Export](Docs/Export.md), [Import](Docs/Import.md), [Edit](Docs/Edit.md), [Migrate](Docs/Migrate.md), [Audit](Docs/Audit.md): specs and formats
- [Unity CLI and MCP](Docs/Unity-CLI-and-MCP.md): what Unity's own tools did when tested
- [Comparison](Docs/Comparison.md): other tools, free and paid
- [Development](Docs/Development.md): how it works, how it is tested, writing your own run

## Contributors

- Alex Mah, maintainer
- [Claude Code](https://claude.com/claude-code) (Anthropic), AI contributor, co-author on the commits it worked on

## Credits

The five groups, the closed loop and the dual pipeline (open editor or headless) come from [uasset-workbench](https://github.com/hchia93/uasset-workbench) by [hchia93](https://github.com/hchia93). DotAsset for Unity is a separate project, written for Unity, and is not maintained by or affiliated with the uasset-workbench author.

## Disclaimer

DotAsset for Unity is an independent project. It is not affiliated with, endorsed by or sponsored by Unity Technologies. Unity is a trademark or registered trademark of Unity Technologies or its affiliates in the U.S. and elsewhere.

## License

[MIT](LICENSE)
