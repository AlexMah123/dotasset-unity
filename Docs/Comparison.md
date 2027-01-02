# DotAsset compared with other tools

Free and official tools checked 2026-12-24 and paid tools 2026-12-23, by reading documentation, vendor pages and source code. The DotAsset column is version 1.2.0, of 2027-01-02. No other tool was run for this page. Tools and prices change, so follow the links before you decide.

## What DotAsset adds

Many tools can edit scenes and prefabs, and several run without a window. DotAsset is built around changing assets safely when nobody is watching:

- The same commands work with the editor open or closed.
- Edit and Migrate runs are dry runs until you pass `-apply`. `CreateAsset` writes right away.
- A target that fails is not saved. A Migrate run that fails on one target puts back the others too.
- Every writing run keeps a journal, and [`UndoRun`](../Package/Documentation~/Migrate.md#undorun) puts the files back. The newest 200 journals are kept, up to 2 GB.
- It refuses to write over unsaved work in the editor.
- It has ready commands for moves, for swapping references and scripts, for field renames, and for deletes that check who still uses the asset.

We found no other tool that combines all of these. "Not documented" below means exactly that, not that a feature is missing.

## Free and official tools

| Tool (version) | Best for | Editor closed | How it treats writes | Limits next to DotAsset |
| :-- | :-- | :-- | :-- | :-- |
| [Unity CLI](https://docs.unity.com/en-us/unity-cli/use-unity-cli) (documentation of 1.3.0) with [com.unity.pipeline](https://docs.unity3d.com/Packages/com.unity.pipeline@1.2/manual/index.html) 1.2.0. Official | Installing editors, builds, tests, general editor work | Yes: `unity run --command` | Destructive and overwriting commands ask for `confirm` and offer `dry-run`. `job batch` groups scene changes into one Undo step with rollback. Asset file writes are not in Unity's Undo | Editor commands need Unity 6 or newer. We found no command that swaps references or renames serialized fields across a project |
| [Unity AI Assistant](https://docs.unity3d.com/Packages/com.unity.ai.assistant@2.23/manual/index.html) 2.23.0-pre.2. Official | Asking for changes inside the editor | Not documented | A Git checkpoint before each prompt. Going back also reverts every later change, yours included. Kept for one or two weeks | Not free: a paid plan and credits, with a trial for Personal ([pricing](https://unity.com/features/ai)) |
| [IvanMurzak/Unity-MCP](https://github.com/IvanMurzak/Unity-MCP) 2.2.0 | Agent work through queries, in an open editor or one without a window | Yes: its CLI starts one | `rql-mutate` has `dry_run`, is all or nothing per statement and uses Unity's Undo. It saves all unsaved assets, not only its own | A delete checks only the open scenes and the open prefab for users |
| [CoplayDev/unity-mcp](https://github.com/CoplayDev/unity-mcp) 10.3.0 | Broad interactive work in an open editor | Only with `UNITY_MCP_ALLOW_BATCH` (seen in its source) | Some tools have `dry_run`. `batch_execute` does not roll back | No project-wide swap of references and no journal found |
| [AnkleBreaker unity-mcp-plugin](https://github.com/AnkleBreaker-Studio/unity-mcp-plugin) 2.41.5 (its own licence asks for attribution) | Several agents and editors at once | Not documented | Named Undo groups for writes that support it, not for file changes | No project-wide swap of references found |
| [unity-cli-loop](https://github.com/hatayama/unity-cli-loop) 3.43.0 | An agent's loop of compiling, testing, logs and screenshots | Yes: `uloop launch --batch` | Asset changes go through C# that you write. No dry run or undo for them documented | No ready asset migrations |
| [UniCli](https://github.com/yucchiy/UniCli) 1.7.0 | Driving the editor from a terminal | Not documented | Refuses to drop unsaved scene changes by default. No dry run or undo documented | No ready asset migrations |
| [unityparser](https://pypi.org/project/unityparser) 4.0.0 | Reading and patching Unity YAML without Unity | Yes, needs no Unity | Writes the YAML file. Unity neither checks nor imports it | You write every change yourself |
| [Asset Usage Detector](https://github.com/yasirkula/UnityAssetUsageDetector) 2.6.3 | Finding where an asset is used, and replacing references from C# | Not documented | Its README advises a backup. Replacements bypass Unity's Undo (seen in its source) | Does not see `Resources.Load`. Some kinds of reference (Shader Graph, assembly definitions) cannot be replaced |
| [JetBrains Rider](https://github.com/JetBrains/resharper-unity/blob/master/CHANGELOG.md) | Renaming C# symbols: follows methods and properties used in Unity assets, and adds `FormerlySerializedAs` when a field is renamed | An IDE, not a Unity command | Its own refactoring | Free for non-commercial use and paid for commercial work, according to JetBrains. No other asset migrations found |

## Paid tools, feature by feature

DotAsset is a free alternative for some features of these tools, not a replacement for any of them. Most of them are windows to browse and click through. DotAsset has no such window.

| Tool | Regular price | Works without a window |
| :-- | :-- | :-- |
| [Odin Validator](https://odininspector.com/odin-validator) | €40 on top of Odin Inspector (€50), for revenue under $200K ([pricing](https://odininspector.com/pricing)) | A C# API for build pipelines |
| [Maintainer 2](https://assetstore.unity.com/packages/tools/utilities/maintainer-2-310179) | $30 | A public API ([manual](https://codestage.net/uas_files/maintainer/readme.pdf)) |
| [Asset Hunter PRO](https://assetstore.unity.com/packages/tools/utilities/asset-hunter-pro-135296) | $40 | Not documented |
| [Find Reference 2](https://assetstore.unity.com/packages/tools/utilities/find-reference-2-59092) | $50 | Not documented |
| [RefSafe Pro](https://theakashbhatt.com/refsafe-pro/) | $29.99 | Yes, a scan command |
| [Editor Doctor Pro](https://kronnect.com/docs/editor-doctor-pro/checks/) | $39.99 | Yes, a [command line](https://kronnect.com/docs/editor-doctor-pro/cli/) that reports |
| [GUID Fixer & Meta File Modifier](https://assetstore.unity.com/packages/tools/utilities/guid-fixer-meta-file-modifier-230484) | $19.99 | Not documented ([manual](https://kamgam.com/unity/GUIDFixerManual.pdf)) |
| [Relink](https://csaf.itch.io/relink) | $9.99 | Yes, check and apply |
| [Reserialize](https://csaf.itch.io/reserialize) | $14.99 | Yes |

The features of Find Reference 2 are taken from its [vendor page](https://vietlabs.wordpress.com/find-reference-2/), last updated in 2019.

"Yes" means that DotAsset does the job, not that it does it the same way.

| Job | Seen in | DotAsset | Run |
| :-- | :-- | :-- | :-- |
| Find missing references, scripts and prefab sources | Odin, Maintainer, RefSafe, Editor Doctor | **Yes**, as a report. Some checks need `-deep` | [AuditMissingReference](../Package/Documentation~/Audit.md#auditmissingreference) |
| Remove Missing Script components | Maintainer and others | **Yes**, except on objects that come from a prefab instance, which are reported | [RemoveMissingScripts](../Package/Documentation~/Migrate.md#removemissingscripts) |
| Point Missing Scripts at another script | GUID Fixer, by changing the script's GUID | **Yes**, by changing the references | [RemapScript](../Package/Documentation~/Migrate.md#remapscript) |
| Fix a missing reference to another kind of asset | RefSafe suggests replacements, Odin and Maintainer offer fixes | **No**, they are only reported | |
| Find what uses an asset | Maintainer, Find Reference 2, Asset Hunter | **Yes**, as JSON, no graph | [AssetReferenceExport](../Package/Documentation~/Export.md#assetreferenceexport) |
| Find unused assets | Maintainer, Asset Hunter, Find Reference 2, RefSafe, Editor Doctor | **Yes**, by following references from scenes, settings, Resources, Addressables and AssetBundles. It does not read a build report | [AuditUnusedAsset](../Package/Documentation~/Audit.md#auditunusedasset) |
| Delete them and get them back | Editor Doctor (trash), RefSafe (backup) | **Yes**: the system's trash by default, plus the journal | [DeleteAsset](../Package/Documentation~/Migrate.md#deleteasset), [UndoRun](../Package/Documentation~/Migrate.md#undorun) |
| Replace every reference to one asset with another | Find Reference 2 | **Yes**, in assets that Unity serializes, not in UXML, USS or Shader Graph files | [RemapReference](../Package/Documentation~/Migrate.md#remapreference) |
| Find duplicate files | Asset Hunter, Find Reference 2, RefSafe | **No**. When you know the pair, it can merge them | `RemapReference`, then `DeleteAsset` |
| Give assets new GUIDs | GUID Fixer, in place | **Part**: copies get new GUIDs, then you swap the references | [DuplicateAsset](../Package/Documentation~/Migrate.md#duplicateasset) |
| Rename a serialized field, prefab overrides included | Reserialize | **Yes** for top-level fields | [RenameField](../Package/Documentation~/Migrate.md#renamefield) |
| Repair `[SerializeReference]` data after a class was renamed | Relink | **Part**. It does not write `[MovedFrom]`, and suggests only classes with the same name | [RenameSerializeReferenceType](../Package/Documentation~/Migrate.md#renameserializereferencetype) |
| Check texture import settings, with fixes | Editor Doctor, RefSafe | **Yes**, eight rules | [AuditTexture](../Package/Documentation~/Audit.md#audittexture) |
| Check materials and shaders | Editor Doctor, Maintainer | **Part**: missing, broken or unsupported shaders, stale values, stray keywords | [AuditMaterial](../Package/Documentation~/Audit.md#auditmaterial) |
| Check audio and model import settings | Editor Doctor | **No**. `AuditAudio` checks mixer routing, `AuditMesh` checks how scenes and prefabs use meshes | [AuditAudio](../Package/Documentation~/Audit.md#auditaudio), [AuditMesh](../Package/Documentation~/Audit.md#auditmesh) |
| Find broken UnityEvents | Among Odin, Maintainer and RefSafe | **Part**: calls to a method that is gone or takes other parameters | [AuditMissingReference](../Package/Documentation~/Audit.md#auditmissingreference) R7 |
| Required fields, own rules, invalid layers, duplicate components | Odin, Maintainer, RefSafe | **No**. A rule of your own is [a run you write in C#](../Package/Documentation~/Own-Runs.md) | |
| Prefab override drift, code checks, naming rules | Editor Doctor, RefSafe | **No** | |
| Empty folders, build size report | Maintainer, RefSafe, Asset Hunter | **No**. The unused audit adds up the size of unused files | |
| Fail a build when something is found | RefSafe, Editor Doctor, Relink, Reserialize | **Yes**: exit code 3 and a JSON report. No threshold, no HTML or CSV | [Audit exit codes](../Package/Documentation~/Audit.md#exit-codes) |
| Check in the background, or before build and play | Odin | **No** | |

## When to use something else

- Compiling, tests, builds, play mode, packages: the Unity CLI, an MCP server, unity-cli-loop or UniCli. DotAsset does none of these and works beside them.
- Input Actions and Timeline tracks, which DotAsset 1.2.0 cannot edit: for Timeline the Unity CLI's `animation.timeline` commands or the Timeline extension of IvanMurzak/Unity-MCP, for Input Actions its InputSystem extension, or the editor.
- Exploring references by eye: Maintainer 2, Find Reference 2, Asset Hunter PRO or Asset Usage Detector.
- Validation rules that run while a team works: Odin Validator.
- Renaming a C# method that buttons call: Rider.

DotAsset is tested on Windows only, on Unity 2022.3, 6.0, 6.3 and 6.7. Runs without a window need a licensed Unity installation. Keep your project in version control.
