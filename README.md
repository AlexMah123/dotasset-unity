# DotAsset for Unity

![Unity](https://img.shields.io/badge/Unity-2022.3%20%7C%206000.x-black?logo=unity)
![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)
![Status](https://img.shields.io/github/v/tag/AlexMah123/dotasset-unity?sort=semver&label=release&color=blue)

DotAsset lets scripts and AI agents read, create, edit, move and check Unity assets through one command line, with the editor open or closed. It is a free, editor-only package for Unity developers who want asset changes they can review, repeat and take back.

It is first of all the tool its maintainer makes own games with. A small 3D game is being made with it now. What that game finds missing or wrong decides most of what changes here. It also does some of the work of paid and free asset tools, and anyone may use it.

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

To change one value in one file, a plain edit is just as good. DotAsset pays off as a change touches prefabs, scenes and references.

## Making a game with it

DotAsset is one of the pieces. It does not compile, test or build your game.

| Part of the game | Made with |
| :-- | :-- |
| C# code, shaders, input actions | Text files, written by you or an agent |
| Prefabs, scenes, materials, data assets, import and project settings | DotAsset |
| Compiling, tests, builds | The [Unity CLI](https://unity.com/blog/meet-the-unity-cli), or an MCP server |
| Models, textures, sounds | Your usual programs. Unity imports the files, DotAsset sets how and checks them |

No Unity project yet? [Game-Start](Package/Documentation~/Game-Start.md) goes from an empty folder to a project with a passing test and a Windows build, without opening a Unity window. It also says what the first steps of a real game taught, such as [pictures of the game](Package/Documentation~/Game-Start.md#pictures-of-the-game) and [several agents at once](Package/Documentation~/Game-Start.md#several-agents-at-once).

It has been used this way for the first steps of one game so far, on Unity 6.7 with URP. How a game looks and plays still needs a person to try it.

## Try it in five minutes

You need Unity 2022.3 or 6000.x on Windows (signed in once in Unity Hub), Git on your PATH, and Python 3.8 or newer. If `python` answers "Python was not found", that is the Microsoft Store alias: install Python.

**1. Add the package.** In Unity: Window > Package Manager > + > Add package from git URL.

```
https://github.com/AlexMah123/dotasset-unity.git?path=/Package
```

Without a Unity window, add it to `dependencies` in `Packages/manifest.json` instead:

```json
"com.alexmah.dotasset": "https://github.com/AlexMah123/dotasset-unity.git?path=/Package#v1.0.0"
```

`#v1.0.0` pins the version, in the window too. Unity adds the one package it depends on, `com.unity.nuget.newtonsoft-json`, by itself.

**2. Get the wrapper.** In `Window > DotAsset`, click **Copy dotasset.py**. It puts one Python file without dependencies at the project root. Without a window, download the same file (in PowerShell write `curl.exe`):

```bash
curl -o dotasset.py https://raw.githubusercontent.com/AlexMah123/dotasset-unity/v1.0.0/Package/Scripts~/dotasset.py
```

Copy it again after every upgrade. An old copy prints a warning. Run the next commands from the project folder. With the editor closed, each command starts Unity in the background, and the first one also imports the project.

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
DotAsset 1.0.0, Unity 6000.3.27f1, batchmode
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
| **Export**: read as JSON | `PrefabExport` `SceneExport` `AssetExport` `MaterialExport` `ShaderExport` `AnimatorControllerExport` `AnimationClipExport` `TimelineExport` `ImporterExport` `AssetReferenceExport` `TypeCatalogExport` `CommandCatalogExport` |
| **Import**: create from a spec | `CreateAsset` |
| **Edit**: change existing assets | `EditPrefab` `EditScene` `EditAsset` `EditMaterial` `EditImporter` `EditAnimatorController` `EditAnimationClip` `EditProjectSettings` |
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
| Animation clip (`.anim`) | ✓ | ✓ | ✓ | ✓ | references, lost objects |
| Timeline (needs `com.unity.timeline`) | ✓ | | | ✓ | references |
| Texture, model, audio import settings, sprite sheets | ✓ | | ✓ | ✓ | textures, references |
| Physics materials, render textures, terrain layers, avatar masks, override controllers, lighting settings | ✓ | ✓ | ✓ | ✓ | references |
| Shader, Shader Graph | ✓ | | | ✓ | references |
| Project settings, tags, layers, build scenes | ✓ | | ✓ | | |
| Other native assets | ✓ | | ✓ | ✓ | references |

## Use it with an AI agent

- **Skill.** Copy [Package/Documentation~/SKILL.md](Package/Documentation~/SKILL.md) from this repository to `.claude/skills/dotasset/SKILL.md` in your Unity project. An agent without the repository can fetch it from `https://raw.githubusercontent.com/AlexMah123/dotasset-unity/v1.0.0/Package/Documentation~/SKILL.md`. [Package/Documentation~/AI-Guide.md](Package/Documentation~/AI-Guide.md) is the full manual.
- **Command line.** Add `--agent` for short output: the line `exit <code> <summary>`, errors, outputs and planned changes. A line with the task ID can come first.
- **MCP**, on every supported Unity version, editor open or closed:

  ```bash
  claude mcp add dotasset -- python C:/Work/Project/dotasset.py --project C:/Work/Project --mcp
  ```

- **Unity CLI**, on Unity 6 with `com.unity.pipeline` 0.9 or later, in an open editor or a `--serve` host:

  ```bash
  unity command dotasset run --name MoveAsset --args "-from=Assets/Demo/A.mat -to=Assets/Demo/B.mat"
  ```

  It is a dry run until you add `--confirm true`. Tested 2026-12-23 with Unity CLI 1.4.0 and `com.unity.pipeline` 1.2.0.

With the editor open, a run goes to the editor's task queue. With it closed, the wrapper starts Unity without a window. For many runs in a row, `--serve` keeps one such Unity up until `--quit`. `--launch` and `--open-scene` drive an editor when nobody is at the machine.

## How writes stay safe

- **Dry run.** Edit and Migrate runs write nothing without `-apply`. `CreateAsset` writes without it.
- **All or nothing.** A failed target saves nothing. A Migrate run also rolls back its other targets, Edit and Import runs do that with `-atomic`. A scene it had already saved while open in the editor stays, the run names it and the `UndoRun` command that finishes the job.
- **Strict input.** Unknown arguments and spec keys are refused. A value of the wrong type fails its target.
- **Your unsaved work.** A run refuses to write an asset or scene that has unsaved changes in the editor, and an open scene whose file another program changed.
- **Undo.** `UndoRun` restores the files a run changed. It refuses if one changed again since, or if others would lose an asset they use by now. The newest 200 journals are kept, up to 2 GB, so version control is still your backup.

Most writes go through Unity's own API. `RemapScript`, `RenameField` and `RenameSerializeReferenceType` rewrite the YAML text and let Unity import it again, which needs Asset Serialization Mode set to Force Text.

## Exit codes

| Code | Meaning |
| :-: | :-- |
| 0 | Success, or a dry run that would succeed |
| 1 | A target failed, or Unity failed before the run started |
| 2 | Refused: unknown run or argument, bad spec, or an editor that cannot take the task |
| 3 | Audits only: the run worked and found issues |
| 4 | Unknown: a run that could write started, and the wrapper lost track of it. Check `--result <task>` before you retry |

`--json` prints the full result as one JSON document and nothing else. [Stability](Package/Documentation~/AI-Guide.md#stability) says what scripts can rely on.

## Tested Unity versions

Runs, arguments, specs and the JSON stay as they are until 2.0.0, see [Stability](Package/Documentation~/AI-Guide.md#stability). Every release passes the smoke test three times in a row on these versions, with the editor closed and open:

| Unity | Version tested | Result | Date |
| :-- | :-- | :-- | :-- |
| 6.7 LTS | 6000.7.1f1 | passes | 2026-12-25 |
| 6.3 LTS | 6000.3.27f1 | passes | 2026-12-25 |
| 6.0 LTS | 6000.0.85f1 | passes | 2026-12-25 |
| 2022.3 LTS | 2022.3.18f1 | passes | 2026-12-25 |

The version projects use the Built-in Render Pipeline, and a larger 6.0 project runs URP. [Docs/Development.md](Docs/Development.md) lists what that test checks.

## Limits

- Runs start from the command line or an agent. The DotAsset window shows the queue and logs.
- Unity must be able to open the project. A project that does not compile cannot run without a window.
- Only Windows is tested. The wrapper has macOS and Linux code paths that nothing confirms.
- `CreateAsset` makes folders, ScriptableObjects, materials, prefabs, variants, Animator Controllers, animation clips, scenes, physics materials, render textures and a few other native types. It cannot make Input Actions, Timelines, meshes, textures or sprite atlases.
- No run edits Input Actions or the tracks of a Timeline.
- No run builds an existing prefab or scene again from a changed spec. [Import.md](Package/Documentation~/Import.md#change-what-a-spec-made) says what to do instead.
- No run sets or shows a scene's fog, ambient light or skybox. [Edit.md](Package/Documentation~/Edit.md#editscene) says how to set them until one does, a run for it is planned.
- `RenameField` handles top-level fields only. No run follows a renamed C# method that a button or event calls, but `AuditMissingReference` finds such calls.
- No run rewrites a link that a UXML, USS or Shader Graph file holds. `RemapReference` fails on such a file, and `MoveAsset` refuses a move that would break a link written as a path in UXML or USS.
- `RenameSerializeReferenceType` does not cover a generic class that was itself renamed, only its type arguments.

**Known problems in 1.0.0:**

- On a URP Lit material, Unity overwrites `_Color` with `_BaseColor`. `EditMaterial` and `CreateAsset` warn about it, in a dry run too. Set `_BaseColor`.
- A run that saves an Animator controller drops a state's link to a script that is missing, as any save in Unity does. The run warns, in a dry run too, and `UndoRun` brings the link back.
- `CreateAsset` and `EditMaterial` can report success for a material whose shader does not compile. Run `AuditMaterial` after a shader changed.
- A TextMeshPro text that a spec adds has no font in its file. It shows the default font in the game. [Edit.md](Package/Documentation~/Edit.md#hierarchy-ops) says how to set one.
- `--serve` on a project that does not compile stops without showing the errors, and names the wrong log. Any plain run shows them.
- `--serve` ignores `--graphics` without a word. Its Unity has no graphics device.
- With the editor closed, a run started by a program without a console can fail with `cannot start Unity: [WinError 6]`. Give it an empty stdin, see [Pitfalls](Package/Documentation~/AI-Guide.md#pitfalls).

## Compared with other tools

Checked 2026-12-23 and 2026-12-24 from documentation and source code. The other tools were not run.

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

## Troubleshooting

| Symptom | Cause and fix |
| :-- | :-- |
| `python` opens the Microsoft Store | It is a Windows alias. Install Python 3.8+ or call a real interpreter by path |
| `no Unity <version> found` | Pass `--unity <path>` or set `DOTASSET_UNITY` |
| A task waits and never runs | The editor is compiling, importing, paused, in play mode or showing a dialog. Check `--status` |
| `another DotAsset headless run has the project, waiting` | Runs without a window take turns. For many runs, start `--serve` once |
| `--launch` times out | Compile errors, a Safe Mode prompt or a license dialog. The error names the log |
| A scene cannot be created | The editor shows an Untitled scene with unsaved changes, or next to other scenes. Save it, or open a saved scene with `--open-scene` |
| `--quit` is refused | Unsaved changes, or another caller started that editor. Check before `--force` or `--not-mine` |

## Documentation

- [Game-Start](Package/Documentation~/Game-Start.md): from an empty folder to a game project an agent can work in
- [AI-Guide](Package/Documentation~/AI-Guide.md): which run to use, call templates, pitfalls
- [Export](Package/Documentation~/Export.md), [Import](Package/Documentation~/Import.md), [Edit](Package/Documentation~/Edit.md), [Migrate](Package/Documentation~/Migrate.md), [Audit](Package/Documentation~/Audit.md): specs and formats
- [Own runs](Package/Documentation~/Own-Runs.md): write a run in C#, and which names stay stable
- [Unity CLI and MCP](Package/Documentation~/Unity-CLI-and-MCP.md): what Unity's own tools did when tested
- [Comparison](Docs/Comparison.md): other tools, free and paid
- [Development](Docs/Development.md): how it works, how it is tested, adding a run to DotAsset itself

## Contributors

- Alex Mah, maintainer
- [Claude Code](https://claude.com/claude-code) (Anthropic), AI contributor, co-author on the commits it worked on

## Credits

The five groups, the closed loop and the dual pipeline (open editor or headless) come from [uasset-workbench](https://github.com/hchia93/uasset-workbench) by [hchia93](https://github.com/hchia93). DotAsset for Unity is a separate project, written for Unity, and is not maintained by or affiliated with the uasset-workbench author.

## Disclaimer

DotAsset for Unity is an independent project. It is not affiliated with, endorsed by or sponsored by Unity Technologies. Unity is a trademark or registered trademark of Unity Technologies or its affiliates in the U.S. and elsewhere.

## License

[MIT](LICENSE)
