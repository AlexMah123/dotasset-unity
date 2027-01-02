# Audit

Read-only checks that write a report JSON, and a fix spec where a fix is mechanical. Nothing is modified.

## AuditAll

Runs every audit, the built-in ones and those your project wrote, one after the other in one Unity. Start here: one call instead of one per audit.

```bash
python dotasset.py AuditAll --agent
python dotasset.py AuditAll "Assets/Art,Assets/Prefabs" --args "-skip=AuditAudio -deep"
```

| Argument | Effect |
| --- | --- |
| assets or folders after the name, `-scandir=<dirs>` | go to every audit that takes them |
| `-skip=AuditAudio,AuditMesh` | leaves audits out, an unknown name is refused (exit 2) |
| `-deep`, `-buildonly`, `-triangles`, `-maxsize`, `-normalsuffix`, `-datasuffix`, `-dropkeywords` | as for the audit that reads it, see below. Each audit gets only what it reads |
| `-report=<path>` | where the summary report goes |

`-rules` is refused, its ids belong to single audits. A project's own audit runs without any argument AuditAll does not know.

Each audit writes its report and fix spec as when called alone. AuditAll adds a summary report, the first `out:` line:

```json
{
  "ReportType": "AuditAll",
  "IssueCount": 9,
  "Audits": [
    { "Run": "AuditAudio", "ExitCode": 0, "Checked": 0, "IssueCount": 0, "Report": "Library/DotAsset/Audit/AuditAudio_20261023-201500.json" },
    { "Run": "AuditTexture", "ExitCode": 3, "Checked": 412, "IssueCount": 9, "Counts": { "T1": 2, "T3": 7 },
      "Report": "Library/DotAsset/Audit/AuditTexture_20261023-201500.json",
      "FixSpec": "Library/DotAsset/Audit/AuditTexture_20261023-201500.fix.json", "FixRun": "EditImporter" }
  ]
}
```

It starts with the same keys as every report. A key with nothing to say is left out. Exit code:

- 1 when an audit failed or was refused. The others still run. Its entry has the first error as `Error`, and its lines are printed with its name in front.
- else 3 when any audit found something.
- else 0.

Warnings and errors of an audit are printed with its name in front. A project's own audit has only `Run`, `ExitCode` and the first file it wrote as `Report`: what it finds is in its warnings, not in `IssueCount`.

## Runs

| RunName | Checks |
| --- | --- |
| `AuditAll` | everything below and your own audits, see above |
| `AuditMissingReference` | references to deleted assets, Missing Scripts, missing sub-objects, missing prefab sources, `[SerializeReference]` data of a missing type, clips that lost their object, UnityEvent calls to a method that is gone (R1-R7) |
| `AuditTexture` | texture import settings against how the texture is used (T1-T8) |
| `AuditMaterial` | missing, broken or unsupported shaders, stale properties, stray keywords (M1-M5) |
| `AuditMesh` | how prefabs and scenes use meshes: empty material slots, empty LOD levels, large meshes without LODs, non-convex MeshColliders on moving Rigidbodies (G1-G4) |
| `AuditAudio` | AudioSources in prefabs and scenes that play past the project's AudioMixer (A1) |
| `AuditUnusedAsset` | assets nothing in the project reaches, scenes outside Build Settings (U1-U2) |

```bash
python dotasset.py AuditTexture --args "-scandir=Assets"
python dotasset.py AuditMaterial "Assets/Materials/Characters"
```

Entry assets in AssetList (folders expand), or `-scandir` (default `Assets`). `-report=<path>` picks the report path, default `Library/DotAsset/Audit/<RunName>_<timestamp>.json`, the time in UTC. The newest 20 default reports of each audit are kept, older ones are deleted with their fix specs. A report written to `-report` is never deleted. An audit does not write the project, so `-report` is refused (exit 2, in the dry run too) inside `Assets/`, `Packages/` or `ProjectSettings/`, over a file that is not a DotAsset report, and when a `<name>.fix.json` is next to it that the report at that path does not name. Run again with the same `-report`, an audit replaces its own report and fix spec, and removes the fix spec when nothing is left to fix (an old one would look current). Before 0.11.5 `-report` wrote over any file there without a check.

## Exit codes

| Code | Meaning |
| --- | --- |
| 0 | nothing found |
| 3 | the report lists issues |
| 1 | the run failed |
| 2 | bad arguments |

3 is not a failure: the audit worked. CI can gate on it.

An Audit run writes only its report and fix spec, never an asset, so a run the wrapper loses track of (timed out, interrupted) is 1, not 4. The wrapper still names its task, and `--result <task>` reads the report once the editor finishes it. See [AI-Guide.md](AI-Guide.md#reading-results).

## Report

```json
{
  "ReportType": "AuditTexture",
  "Rules": { "T1": "named like a normal map but not imported as one", "T3": "..." },
  "Checked": 412,
  "IssueCount": 9,
  "Counts": { "T1": 2, "T3": 7 },
  "Issues": [ { "Rule": "T1", "Severity": "Warning", "Asset": "Assets/Art/Rock_n.png", "Message": "named like a normal map, imported as Default" } ],
  "FixSpec": "Library/DotAsset/Audit/AuditTexture_20261023-201500.fix.json",
  "FixRun": "EditImporter"
}
```

A report starts with `ExporterVersion`, `FormatVersion`, `UnityVersion` and `CreatedUtc` too, see [AI-Guide.md](AI-Guide.md#stability).

## Fix specs

When issues have a mechanical fix the audit writes `<report>.fix.json` next to the report, in the spec format of `FixRun`:

| Audit | FixRun | Covers |
| --- | --- | --- |
| `AuditTexture` | `EditImporter` | T1 T2 T3 T4 T5 T6 T8 |
| `AuditMaterial` | `EditMaterial` | M4, and M5 with `-dropkeywords` |
| `AuditUnusedAsset` | `DeleteAsset` | U1, as `{"Assets": [...]}`. `DeleteAsset` checks the references and the project-named roots again and refuses anything still used |
| `AuditMissingReference` | `RemoveMissingScripts` | R2 on ordinary objects, and in Unity 6 on the sub-objects of an `.asset`. An `.asset` whose main object lost its script is not in it. Missing scripts added on prefab instances (variants included) are listed but left, with a warning. The report's `MissingScripts` lists each GUID for `RemapScript`, which fixes all of them. An empty script reference has no GUID to remap |

Read it, delete what should stay, run `FixRun` without `-apply`, then with it:

```bash
python dotasset.py EditImporter --args '-spec="Library/DotAsset/Audit/AuditTexture_20261023-201500.fix.json"'
python dotasset.py EditImporter --args '-spec="Library/DotAsset/Audit/AuditTexture_20261023-201500.fix.json" -apply'
```

T4 (Read/Write) is in the fix spec too, though a script may need the pixels; remove those entries when it does.

## AuditMissingReference

| Rule | Severity | Finds |
| --- | --- | --- |
| R1 | Error | a reference to a GUID no asset has: the asset was deleted, or its `.meta` was lost |
| R2 | Error | Missing Script: a component or ScriptableObject whose script GUID no script has, or whose script reference is empty (`m_Script: {fileID: 0}`) and that Unity cannot load. Unity saves some of its own editor classes with an empty reference too, those load and are not reported. An issue with `Script` is another case: that file is there, but Unity knows no usable class in it. The message says why. `RemoveMissingScripts` leaves it as it is, because its values are not lost. So a prefab with one is not in the fix spec, while a scene that also has scripts that are gone is. See [Missing Script](Migrate.md#missing-script) |
| R3 | Error | a reference that loads as nothing, to a part that is gone inside a file that still exists. Without `-deep` only parts of imported files (a mesh, material or clip in a model, a sprite in a sheet). `-deep` also finds parts of prefabs and `.asset` files, and repeats R1 hits |
| R4 | Error | `-deep`: a prefab instance whose source prefab is missing |
| R5 | Error | `[SerializeReference]` data saved under a type no compiled class has, after a class was renamed or moved. Unity reads it as null. A resave of a prefab that holds it would delete it, `ResaveAsset` refuses that |
| R6 | Warning | `-deep`: an animation curve whose path no object that plays the clip has, after a GameObject under an Animator was renamed or moved. Unity plays the clip without it and says nothing. Fix: `RebindAnimation` |
| R7 | Error | a UnityEvent call (a button's `On Click`) whose target has no such method, or has it only with other parameters, after a method was renamed. Unity skips the call without a message. Fix: `EditPrefab` or `EditScene` `Set` on `<Property>.m_MethodName` |

| Argument | Effect |
| --- | --- |
| `-scandir=<dirs>` | default `Assets` |
| `-deep` | also load every asset and check each reference and each clip (slower) |

The default pass reads the YAML of every `.prefab`, `.unity`, `.asset`, `.mat`, `.controller`, `.anim` and similar file, and checks every `{fileID, guid, type}` against the AssetDatabase. It needs Force Text serialization; without it the run warns and does the deep pass instead. Built-in resources are not reported. The deep pass skips scenes; for a scene, `SceneExport` and a grep for `"Missing": true` does the same.

R5 reads the type names in the YAML: `type: {class, ns, asm}` entries, the overrides of prefab variants and instances, and generic arguments. It reports the file that stores the data, not every variant that inherits it. Outside scenes, Unity confirms each hit, for which a prefab that names such a type is opened, so a type renamed with `[MovedFrom]` is not reported. Scenes are not opened, so for them such a type is reported too. The report's `MissingTypes` groups R5 by type with the files, compiled `Candidates` of the same class name (a type moved to another namespace or assembly), and a ready `RenameSerializeReferenceType` argument line.

The text alone never makes an R7, or an R2 with an empty reference. A file is loaded, and a scene opened, only when its text leaves a doubt: an empty script reference, a call whose method the text does not prove, or a call a prefab instance overrides.

R6 looks for the players of a clip in every prefab and scene of the project, not only the scanned ones: Animators, through controllers and override controllers, and Animation components. It reports a path only when none of them has it, because a clip shared by several objects often moves parts some of them lack. So a rename in one of two prefabs that play the clip is not seen. These clips are never reported:

- Nobody plays it, or it is humanoid.
- Something else uses the clip or its controller too: a Timeline, another asset, a script's field. It may play on an object that is not known.
- A player has no children (the model comes at runtime), or its model's import settings optimize the hierarchy.

Clips inside model files are not checked. A child that code adds at runtime below an Animator that has others can be a false report. Issues carry `Clip`, `Path` and `Players`.

R7 looks a method up the way Unity does when the event fires, by the class the target has now, property setters (`set_volume`) and calls that pass the event's own value included. Not reported: a call with no target (R1 to R3 see a deleted one), with no function picked, or set to Off. A prefab instance's call is left to its source prefab when the scan includes that. A method the editor does not compile (`#if UNITY_ANDROID`) reads as gone. Issues carry `Object`, `Component`, `Property` (the call's property path), `Method` and `Target`.

An R2 with an empty reference carries `Class`, the class name the file still holds, empty when it holds none. In a scene only components are checked, an object the scene stores without a GameObject is not seen.

Issues carry `Guid`, `FileID`, `Field` (the YAML key) and `LocalId` (the object inside the file). The report's `MissingScripts` groups R2 by GUID with the files that use it and a ready `RemapScript` argument line.

## AuditTexture

| Rule | Severity | Finds | Fix |
| --- | --- | --- | --- |
| T1 | Warning | named like a normal map (`_n`, `_normal`, `_nrm`, `_nm`, `_norm`, `_normalmap`) but not imported as one | `TextureType: NormalMap` |
| T2 | Warning | named like a data map (`_mask`, `_orm`, `_mra`, `_arm`, `_ao`, `_rough`, `_roughness`, `_metal`, `_metallic`, `_height`, `_disp`, `_displacement`, `_ms`, `_mt`, `_smoothness`, `_spec`, `_specular`) with sRGB on | `sRGB: false` |
| T3 | Warning | uncompressed at 256 px or larger | `Compression: Compressed` |
| T4 | Info | Read/Write enabled, the texture stays in CPU memory too | `ReadWrite: false` |
| T5 | Warning | mipmaps on a Sprite or GUI texture | `Mipmaps: false` |
| T6 | Warning | mipmaps off on a Default or NormalMap texture of 256 px or larger | `Mipmaps: true` |
| T7 | Warning | not a power of two, NPOT scale None, a side not a multiple of 4: block compression cannot apply | resize the source |
| T8 | Warning | imported larger than the budget | `MaxSize: <budget>` |

| Argument | Effect |
| --- | --- |
| `-maxsize=N` | the T8 budget, default 2048, a power of two from 32 to 16384, anything else is refused |
| `-rules=T1,T3` | only these rules |
| `-normalsuffix=_n,_nrm` | replaces the T1 name list |
| `-datasuffix=_mask,_orm` | replaces the T2 name list |

Names are matched at the end of the file name, case-insensitive.

## AuditMaterial

| Rule | Severity | Finds | Fix |
| --- | --- | --- | --- |
| M1 | Error | no shader, or the error shader (the shader is missing) | pick a shader, `EditMaterial` `Shader` |
| M2 | Error | the shader has compile errors Unity knows by now. Unity 6000.7 finds most of them only when something draws with the shader | fix the shader |
| M3 | Error | the shader is not supported here: a Built-in Render Pipeline shader (`Standard`, `Legacy Shaders/...`, `Mobile/...`) under URP or HDRP, or `isSupported` is false | pick a pipeline shader |
| M4 | Info | saved values for properties the shader no longer declares | `RemoveStaleProperties: true` |
| M5 | Warning | enabled keywords the shader does not declare | none, `DisableKeywords: [...]` with `-dropkeywords` |

| Argument | Effect |
| --- | --- |
| `-scandir=<dirs>` | default `Assets` |
| `-rules=M1,M3` | only these rules |
| `-dropkeywords` | put `DisableKeywords` for M5 into the fix spec, for materials that changed shader |

A stray keyword is often one the shader renamed, so M5 only reports by default: switching it off would lose the setting. The issue lists `Keywords` (the stray ones) and `Candidates`, the keywords the shader declares that the material has off (the engine's own left out). Those behind a `[Toggle]` property that is on come first. The values are read from a copy, so the audit leaves no material unsaved. Enable the right one with `EditMaterial` `EnableKeywords` and disable the old one with `DisableKeywords`.

The report's `RenderPipeline` names the active pipeline the M3 check used. Headless runs have no graphics device (`-nographics`), so there M3 only catches Built-in shaders under a render pipeline; run with the editor open, or with `--graphics` (a `--serve` host needs it at its start), for the GPU support check. Converting Built-in materials to URP or HDRP is the render pipeline's converter's job; the report lists which materials need it.

## AuditMesh

```bash
python dotasset.py AuditMesh "Assets/Prefabs" --args "-triangles=20000"
```

| Rule | Severity | Finds | Fix |
| --- | --- | --- | --- |
| G1 | Warning | a MeshRenderer or SkinnedMeshRenderer with an empty or missing material slot, or with fewer slots than its mesh has submeshes (the rest are not drawn) | set `m_Materials` with `EditPrefab` or `EditScene` |
| G2 | Warning | an LODGroup level with no renderer, or listing a renderer that was deleted | set the LODs again, or remove the level |
| G3 | Info | a mesh over `-triangles` in a renderer that no LODGroup lists | add an LODGroup, or a lighter mesh |
| G4 | Error | a non-convex MeshCollider under a Rigidbody that is not kinematic. Unity does not support it and logs an error in play mode | `m_Convex: true` on the collider, or `m_IsKinematic: true` on the Rigidbody |

| Argument | Effect |
| --- | --- |
| `-scandir=<dirs>` | default `Assets` |
| `-triangles=N` | the G3 limit, default 10000, a whole number of 0 or more, anything else is refused |
| `-rules=G1,G4` | only these rules |

It checks `.prefab` and `.unity` files, model files are not scanned (their import settings are `ImporterExport`'s, and Unity's Project Auditor checks them). Each issue names the GameObject as `Object`, the path `EditPrefab` and `EditScene` take, and G3 adds `Mesh` (its name) and `Triangles`, G4 `Rigidbody` (the GameObject that has it). An issue on an object a prefab instance brings along belongs to the source prefab: when the scan includes that prefab and the issue is there too, only the prefab reports it, so a scene full of instances reports each problem once. A scene open in the editor is checked as it is, with a warning when it has unsaved changes. Triangles come from the index counts, so a mesh without Read/Write counts too, a quad as two triangles. There is no fix spec, because each fix is a choice; the triangle counts of a model's meshes are in `ImporterExport`'s `Summary`.

## AuditAudio

```bash
python dotasset.py AuditAudio --args "-scandir=Assets"
```

| Rule | Severity | Finds | Fix |
| --- | --- | --- | --- |
| A1 | Warning | an AudioSource with no output mixer group, while the project has an AudioMixer: it plays straight to the listener, past the mixer's volume, snapshots and effects | set `m_OutputAudioMixerGroup` with `EditPrefab` or `EditScene` |

| Argument | Effect |
| --- | --- |
| `-scandir=<dirs>` | default `Assets` |
| `-rules=A1` | only these rules |

A project without an AudioMixer has nothing to route to, so A1 does not apply there and the run checks nothing (exit 0). The report's `Mixers` lists the `.mixer` files found in the whole project. A group whose mixer was deleted reads as no group, and `AuditMissingReference` R1 names the missing mixer too. It scans `.prefab` and `.unity` files the way `AuditMesh` does, with the same `Object` field and the same rule for prefab instances. Audio clip import settings (load type, compression, sample rate, preload) are not checked: Unity's Project Auditor does that, and the Unity CLI's `diagnostics run_audit` command runs it and writes its issues to a CSV. No fix spec, because which group a source plays to is a choice.

## AuditUnusedAsset

```bash
python dotasset.py AuditUnusedAsset "Assets/Art"
python dotasset.py AuditUnusedAsset "Assets/Art/Old.png"                                         # is this one unused?
python dotasset.py DeleteAsset --args '-spec="Library/DotAsset/Audit/<report>.fix.json"'          # dry run, then -apply
```

Assets and folders after the run name, or `-scandir`, are what is listed. The roots always come from the whole project, so an asset used from outside them is not listed. A named script, shader or plugin gets a warning instead: it is never listed, so exit 0 does not say it is used.

| Rule | Severity | Finds | Fix |
| --- | --- | --- | --- |
| U1 | Warning | an asset nothing reachable uses | `DeleteAsset` with the fix spec |
| U2 | Info | a scene outside Build Settings that nothing in the build uses, with `-buildonly` | add it to Build Settings, or delete it |

| Argument | Effect |
| --- | --- |
| `-scandir=<dirs>` | which assets to list when none are named, default `Assets` |
| `-buildonly` | only the enabled Build Settings scenes are roots, instead of every scene |
| `-rules=U1` | only these rules |

An asset is used when a root reaches it, directly or through other assets. Roots: every scene (the enabled Build Settings scenes with `-buildonly`), everything under a `Resources`, `StreamingAssets`, `Editor`, `Editor Default Resources` or `Gizmos` folder, every asset `ProjectSettings/*.asset` names (render pipeline, preloaded assets, package settings), Build Profiles and their scenes (Unity 6, with `-buildonly` too), Addressables entries, folders included, and assets with an AssetBundle name. With the editor open, what a scene or the Prefab Mode prefab with unsaved changes uses counts as used too, though the saved files do not show it yet. Project settings and Addressables are read through the loaded objects, so binary serialization works as well. Code, shaders, shader includes, plugins and files Unity imports as no asset type are never listed, because code loads them by name. An asset loaded only by a path or name string from code (`AssetDatabase.LoadAssetAtPath`, `Shader.Find`, an address string) is listed too: read the list before deleting. The report's `UnusedBytes` adds up the file sizes.
