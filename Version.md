# Version

Defined in `Package/Editor/Core/DotAssetVersion.cs` and `Package/package.json`, written into every export as `ExporterVersion` and every result as `DotAssetVersion`.

## 1.x

A patch (1.0.x) holds fixes, test upgrades and docs. A minor version (1.x.0) adds something new to call: a run, an op, a spec key, an argument or a wrapper option. A change that breaks existing calls comes only in 2.0.0. [Stability](Package/Documentation~/AI-Guide.md#stability) says what that covers.

### 1.2.0

Agents can see what they made and how big it is, and one call runs every audit. All of it was asked for by a game made with DotAsset. Nothing to change when you come from 1.1.2.

- New: `PictureExport` makes pictures (PNG) of prefabs, models and materials, from up to seven sides. It works with the editor closed too, and names a missing material or a broken shader. See [Export.md](Package/Documentation~/Export.md#pictureexport)
- New: `PrefabExport` and `ImporterExport` say how big a prefab, a model and each of its meshes are, in metres: `Bounds`, with the solid colliders on their own. See [Export.md](Package/Documentation~/Export.md#bounds)
- New: `AuditAll` runs every audit in one call, your own too, and writes one summary over their reports. See [Audit.md](Package/Documentation~/Audit.md#auditall)
- New: `AuditUnusedAsset` takes assets and folders after its name, like the other audits. `-scandir` still works
- New: `CreateAsset -rebuild` builds a TextMeshPro font asset again from its changed spec, for example with more characters. Texts, material presets and fallback lists that point to it hold. See [Import.md](Package/Documentation~/Import.md#build-a-font-asset-again)
- New: `dotasset.py --launch --hidden` opens a full editor nobody sees (Windows), so the Unity CLI can picture the Inspector while somebody works at the computer. See [Unity-CLI-and-MCP.md](Package/Documentation~/Unity-CLI-and-MCP.md#pictures-of-the-editor)
- New: a dialog that holds a hidden Unity is reported with its text and buttons. `--quit --force` ends a hidden editor that cannot close itself
- Fixed: in a URP project on Unity 6.7 every run warned that `ProjectSettings/QualitySettings.asset` has unsaved changes. Unity marks that file without changing it
- Tests: 222 unit tests, 1472 EditMode tests

### 1.1.2

Small faults, most of them found while making a game. Nothing to change when you come from 1.1.0 or 1.1.1.

- Fixed: two paths joined by `;`, `|` or a space instead of a comma. The error now says that a comma separates them. With `|` a run stopped with an exception
- Fixed: `AuditUnusedAsset` given a folder as an asset names `-scandir`, the argument it wants
- Fixed: `AuditMissingReference -deep` counts its progress from start to end once, not again for each part
- Fixed: a dynamic TextMeshPro font takes in every new letter a text lays out. A run of your own that did so was told to save the font, and a `--serve` host imported no new file after it
- Tests: `run_editmode.py` prints a failure with characters the console cannot show. 204 unit tests, 1411 EditMode tests

### 1.1.1

Shorter release checks. The package is the same as 1.1.0, only the version number changed, so there is no need to upgrade.

- The smoke test is about a quarter shorter without a window and a fifth shorter with the editor open. Five of its slowest steps are EditMode tests now, or as short as they can be. A check only left the smoke test after its EditMode test had failed with that feature broken on purpose
- How often the smoke test runs before a release depends on the risk, see [Development.md](Docs/Development.md)
- Tests: 203 unit tests, 1399 EditMode tests

### 1.1.0

What the first game made with DotAsset asked for. Nothing to change when you come from 1.0.1.

- New: `CreateAsset -rebuild` builds a prefab that exists again from its changed spec. The GUID and the local IDs stay, so scenes, variants and fields that point into it hold. What the spec does not name is gone, changes made by hand too, and the run names every link that breaks. `UndoRun` brings the old prefab back. See [Import.md](Package/Documentation~/Import.md#build-a-prefab-again)
- New: `CreateAsset` makes a TextMeshPro font asset from a TTF or OTF, `Kind` `FontAsset`. See [Import.md](Package/Documentation~/Import.md#textmeshpro-fonts)
- New: an `Audio` block in `EditImporter`: load type, compression, quality, sample rate, preload and mono by name, for each platform too. `ImporterExport` prints the same keys in `Summary`
- New: `-maxarray` and `-maxstring` for Edit and Migrate runs set how much of a value the plan of a dry run shows. It cuts lists after 20 items, and now says so in `PlanNote`
- New: `(Missing Script)` in an export has the `Script` path when the script file is still there, and a warning says why Unity cannot use it. The runs that refuse a missing script give the same reason
- Fixed: `RemoveMissingScripts`, the run and the op, leaves a component alone when its script file is still there, and says why. Before, it deleted one whose script is in a `.dll` that no longer has the class
- Changed: `AuditMissingReference` R2 reports those components too, so a project that has some now gets exit 3
- Fixed: a run that fails, or a dry run, no longer leaves unsaved changes in a `--serve` host that made it refuse every run after it. A run of your own that forgets to save is told so
- Fixed: the progress of `EditImporter` with several files in one target went past its total
- Docs: how to add a post-processing effect to a volume profile, and the key `NewName` of `Rename` on the skill page
- Tests: 203 unit tests, 1388 EditMode tests

### 1.0.1

Fixes found while a game was made with 1.0.0, and hidden test runs that make no sound. Nothing to change when you come from 1.0.0. Names, specs and formats are the same, the variable `DOTASSET_SILENT` is new.

- A Unity without a window plays no sound, so tests and pictures of a game can run while somebody works at the computer. That goes for every Unity the wrapper starts without a visible window, and for one that `unity test` starts. `DOTASSET_SILENT=0` turns the sound on, for example for a test that measures it. The mute button of your own editors stays as it is
- Fixed: `CreateAsset` and `EditMaterial` fail every material on a shader Unity knows does not compile. Before, only the first one failed and the others were reported as written. On Unity 6000.7 see the [known problems](README.md#limits)
- Fixed: a TextMeshPro text that a spec adds to an inactive object gets the project's default font in its file, as an active one does
- Fixed: `DeleteAsset` fails when another program keeps the `.meta`, and brings the asset back. Before, it reported success and the `.meta` stayed
- Fixed: `RebindAnimation` warns when `-type` names a type that does not exist
- Fixed: `--serve --graphics` starts a host with a graphics device. Before, `--graphics` was ignored without a word. A run that goes to an open editor, or to a host without one, warns that `--graphics` does nothing there
- Fixed: `--serve` on a project that does not compile prints the `error CS` lines and names the host's own log
- Fixed: a headless run started by a program without a console failed with `cannot start Unity: [WinError 6]`, and a Unity past `--timeout` was not stopped there
- The game template and [Game-Start.md](Package/Documentation~/Game-Start.md) make silent checks the standard, and say how to keep a findings list, take pictures of the game and work with several agents
- Tests: 202 unit tests, 1288 EditMode tests

### 1.0.0

Runs, arguments, specs, exit codes and the JSON are stable from here on: they change or go only in 2.0.0. Nothing to change when you come from 0.17.0, and nothing new to call.

- [Stability](Package/Documentation~/AI-Guide.md#stability) says what is promised, what any release may add, and what is not promised
- `tests/frozen` holds every promised name and format, and a test fails when one changes. It is the same as in 0.17.0
- Tests: 190 unit tests, 1249 EditMode tests

## 0.x

Versions follow one rule. A patch (0.1.x) holds fixes, test upgrades and docs. A minor version (0.x.0) adds something new to call: a run, an op, a spec key, an argument or a wrapper option. While on 0.x, a change that breaks existing calls is also a minor version, marked breaking here. 1.0.0 comes when runs, specs and export JSON are promised to stay stable.

### 0.17.0

The last fixes before 1.0.0, from a full check of the code, the documents and a new user's first day. Each fix came with a test that failed on the code before it. New to call: the spec keys `WrapModeV` and `WrapModeW`.

Open scenes and unsaved work:

- Fixed: a dry run or a failed run of `EditScene` on a scene open in the editor no longer loses the saved values of missing scripts, and of `[SerializeReference]` data whose type is missing. The `-apply` that followed wrote the loss and reported success
- Fixed: a run in a `--serve` host leaves a scene opened with `--open-scene` open. Any run that needed another scene, an export or a dry run too, closed it and dropped unsaved changes in it
- Fixed: an open scene that a failed Migrate run never wrote no longer stops the rollback of the other files. One it did write stays, the run names it and the `UndoRun` command that finishes the job
- Fixed: `CreateAsset` makes a scene in an editor that shows just an Untitled scene, as after `--launch`
- Fixed: an `.inputactions` file with unsaved changes in the Input Actions window is not deleted, moved or written. Deleting it made the window ask in a dialog
- Fixed: in an open editor, a run no longer hangs in Unity's "Moving file failed" dialog when another program holds a file it saves or moves. The target fails after a short wait and the run names the file

Values and names:

- New: `WrapModeV` and `WrapModeW` in the `Texture` block of `EditImporter`. `ImporterExport` shows them when they differ from `WrapMode`. A texture summary that was fed back set every direction to the first one, and could reset "create from grayscale"
- New: `ImporterExport` lists the clips Unity makes for a model by itself, in `DefaultClips`. `Clips` is empty for such a model
- Fixed: a misspelled name in `RevertProperties` of `EditMaterial` fails the target. It exited 0. Unknown keywords, and a tag to remove that is not there, are warned about
- Fixed: `m_audioClip` of an AudioSource, and `m_LinearDrag` and `m_AngularDrag` of a Rigidbody2D, from a spec written for Unity 2022.3, work on Unity 6
- Fixed: a number that a mask, an enum, a layer or an integer vector cannot hold is refused. 1.5 became 1 and 4294967296 became 0

Missing parts and locked files:

- Fixed: `AuditMissingReference` finds a mesh, material, clip or sprite that is gone from inside a model or a sprite sheet, without `-deep` and in scenes too. A part renamed in Blender went unseen
- Fixed: a file another program holds fails as a target of its own, the other targets go on. A locked controller ended six runs with an unhandled exception, and `RemapReference` passed over a locked file without a word
- Fixed: `ResaveAsset` exits 1 when Unity cannot write a `.meta` file. It said that it succeeded
- Fixed: `RemapReference` and `EditAsset` work on an asset file that holds a texture without Read/Write, such as a static TextMeshPro font. The dry run passed and `-apply` failed
- Fixed: a run of your own with the name of a built-in one no longer replaces it. The built-in stays, `CommandCatalogExport` lists yours under `Rejected`, and calling the name warns
- Manual: export settings for Blender, your own materials on a model, units of transitions and clips, fog and skybox, Git LFS and line endings, and the types an export really writes
- Tests: 190 unit tests, 1249 EditMode tests

### 0.16.2

Faults found while 0.16.1 was built, fixed before 1.0.0 freezes names and formats. Nothing new to call. Each fix came with a test that failed on the code before it.

- Fixed: `RemapReference -apply` works on Animator controllers in Unity 2022.3 and 6000.0. It failed there with exit 1 on an assertion Unity logs, on healthy controllers too, wrote nothing, and its dry run passed. `EditAsset` failed the same way on a state machine, a blend tree with children, and a state with a transition or a behaviour, `RemapReference -apply` on a shader variant collection
- Fixed: a dry run of `EditAsset` on a terrain or a group of an audio mixer, or one that failed, no longer damages the loaded asset. The terrain lost its painted alpha maps and the group got a new id, without a word, and the next save of the asset wrote that to the file. All Unity versions
- Fixed: a Shader Graph window no longer holds the editor in a dialog when a run or another program deleted or changed the open file. The window reads a changed file again. When the file is gone, or the window has unsaved changes, it keeps its graph and the run warns with the path. A refresh you make yourself still asks
- Fixed: `DeleteAsset`, `MoveAsset` and the runs that write an asset no longer refuse a file with "has unsaved changes in the editor" when Unity only marked what it imported from it, such as a new Shader Graph in a URP project or a font TextMeshPro drew with
- Fixed: a `--quit` or `--open-scene` whose caller was killed is dropped. An editor started later took it, and closed
- Fixed: `--quit` names the older Input Actions window (Input System 1.16 and before) when it has unsaved changes (exit 2) instead of waiting behind its dialog, `--force` discards them
- Tests: 188 unit tests, 995 EditMode tests

### 0.16.1

Faults found while 0.16.0 was built, fixed before 1.0.0 freezes names and formats. Nothing new to call. Each fix came with a test that failed on the code before it.

- Fixed: in a URP project, a run that creates a material no longer makes URP save the whole project, your unsaved asset changes with it. When URP still has to save, the run warns and names up to five of the files
- Fixed: `EditAnimationClip` keeps an unbroken key unbroken. A key with tangent modes came back with `"Broken": true` after it was exported and written back, and so did every key that `SetKeys` and `RemoveKeys` left alone. `"Broken": false` beside a mode is no longer ignored
- Fixed: a run that saves an Animator controller warns, in the dry run too, when the save drops a link to a behaviour whose script is missing, and names the states. Unity drops it whenever it saves such a file. `EditAnimatorController`, `EditAsset`, `EditAnimationClip`, `RebindAnimation`, `ResaveAsset` and `RemapReference` did it without a word. `UndoRun` brings the link back
- Fixed: with `--json`, `ExitCode` is always the code the call exits with. When an output file was missing the call exited 1 and the document said 0, when a run was cut off partway 4 and 1. A missing output file is named in `Error`
- Fixed: `--quit` names an Input Actions window with unsaved changes (exit 2) instead of waiting behind its dialog, `--force` discards them
- Fixed: `AuditMaterial` leaves no material marked as unsaved. Rule M5 could, for a shader with an editor of its own
- Tests: 186 unit tests, 950 EditMode tests

### 0.16.0 (breaking)

The last breaking release planned before 1.0.0 freezes names and formats. A change another program made to a file is kept, values come back from an export as they were, and what an export or an exit code could leave open is now said. Each fix came with a test that failed on the code before it. `FormatVersion` is 3.

What a script or a spec of yours may need to follow:

- Breaking: with `--json` a run prints exactly one JSON document to stdout, every other line goes to stderr. A call that ends without a run result (no project, no Unity, scripts that do not compile, a bad argument) prints `FormatVersion`, `ExitCode` and `Error`. `--status`, `--launch`, `--serve`, `--quit` and `--open-scene` print as before
- Breaking: a curve in `Properties` is exported with the key names of a clip, `InTangent` and `OutTangent` instead of `In` and `Out`, and with its tangent modes. The export changed at once, an exception to "Stability". A spec may still say `In` and `Out`, with a `warning:`
- Breaking: a whole number past 2^53 is exported as text, because many JSON readers round it
- Breaking: an override of a reference has `Reference`: `null` for none, `{"Missing": true}` when its target was deleted. Both were `"Value": ""`, like an empty text
- Breaking: `Behaviours` of an Animator state are objects, `{"Type": "FootstepSound"}`, and list missing scripts
- Breaking: an unknown key inside a curve, gradient or bounds value is refused with the allowed ones. It was ignored. So are two curve keys at one time and weights without `WeightedMode`
- Breaking: a curve or gradient written without `PreWrap`, `PostWrap` or `Mode` keeps the current ones. They were reset to `ClampForever` and `Blend`
- Breaking: a transition op of `EditAnimatorController` whose `From` or `To` is `Exit`, `Entry` or `AnyState` fails while the layer has a top-level state of that name. It went to Unity's own node. Rename the state first
- Breaking: in a run of your own, `GetInt` and `GetFloat` end the run (exit 2, or 1 after its first write) when the value is no number, `-size=1,5` for one. They returned the fallback

New in the exports:

- `RemovedComponents` and `RemovedGameObjects` of a prefab instance have `Index`, which of several twins was removed
- `ColorSpace` of a gradient

Fixed:

- Fixed: `EditAsset`, `EditMaterial`, `EditImporter`, `EditAnimatorController`, `EditAnimationClip`, `RebindAnimation`, `RenameShaderProperty`, `RemapReference`, `RemoveMissingScripts` and `ResaveAsset` no longer save over a change that another program made to the file and Unity had not imported. That happened with exit 0 through the Unity CLI, with `--refresh never`, and when unsaved work held the refresh back. The run now reads the file again first and says so
- Fixed: `RemapReference -apply` on a scene works in a `--serve` host or open editor after its own dry run or an undo. It failed with a Unity error, nothing was lost. The same for `MoveAsset`, `DeleteAsset`, `ResaveAsset` and `UndoRun` on a loaded scene
- Fixed: `EditMaterial` saves what its dry run planned and leaves nothing unsaved. Unity adjusts some materials right after a save (URP copies `_BaseColor` into `_Color`), and that stayed unsaved in the editor: the next run on it was refused, and `--quit` wrote the old content over a change another program had made since. 0.15.1 and older did this too. That adjustment is now part of the edit, so the plan shows it
- Fixed: `--quit` refuses (exit 2) when closing would save an asset over a file that was changed on disk, and names it. `--force` keeps the file
- Fixed: whole numbers given as text keep all their digits, a curve its tangent modes and a gradient its color space
- Fixed: `--quit` names an editor window with unsaved changes (exit 2) instead of waiting behind Unity's dialog, `--force` discards them
- Fixed: `--open-scene` opens a scene file Unity has not imported yet
- Fixed: `EditMaterial` says "the values are already there" when nothing changes, and keeps no journal then
- Fixed: a warning that comes after the run, about a scene changed while it was saved, is in the summary line and the log file too
- Fixed: errors name the missing key, the wrong entry of a gradient, or the time two curve keys share
- Fixed: a message about unsaved changes says what to do in a `--serve` host, which has no menu
- Fixed: every "nothing at <path>" says so when the file is on disk and only waits for its import
- Tests: 184 unit tests, 932 EditMode tests

### 0.15.1

On Windows, opening the editor no longer takes the focus from the window you work in.

- Fixed: `--launch` gives the focus back within some hundredths of a second when Unity takes it. Before, the "Opening project..." window held it for 3 to 6 seconds, although the manual said the editor never takes it. The launch now returns about 2 seconds later, once the editor stayed minimized and quiet. `--visible` still shows the editor and leaves it the focus
- Fixed: a console program that is started behind `--launch` or `--serve` opens no terminal window on your desktop. The editor and the host now start with a hidden console instead of none
- Tests: 172 unit tests, 706 EditMode tests

### 0.15.0 (breaking)

What a small game built with DotAsset, then renamed, moved and cleaned up, showed: runs that lost data without a word, and audits that missed what was broken. Each fix came with a test that failed on the code before it. Several runs now refuse what they used to accept, and one key of an export changed its type.

- Breaking: `AssetExport` writes `LocalId`, the ID of an object inside its file, as text, as `AuditMissingReference` does. It can have 19 digits, and a JSON reader that knows only doubles, such as JavaScript, rounds a number of that size. `FormatVersion` is 2
- `UndoRun` refuses, in the dry run too, when it would delete an asset that others use by now, or bring back a reference to an asset deleted since, and names each one. New `-force` goes on with warnings. Before, both happened with exit 0. A journal of 0.14.0 or older does not say which references were broken before its run, so undoing a repair of that time can need `-force`
- `AuditMissingReference` R7 finds a UnityEvent call, such as a button's `On Click`, to a method its target does not have. Unity skips such a call without a message
- `AuditMissingReference -deep` R6 finds a curve of an animation clip whose object is gone, after a rename under an Animator
- `AuditMissingReference` R2 also finds a script reference that is empty (`m_Script: {fileID: 0}`) on an object Unity cannot load
- `RemoveMissingScripts` also removes sub-objects with a missing script from `.asset` files, on Unity 6. So a run over a folder can change more files than before: read its plan
- `unity command dotasset run` takes `--owner`, the counterpart of the wrapper's `--caller`: `UndoRun -run=last` then takes back your own run
- Fixed: `EditPrefab`, `EditScene` and `EditAsset` save a change of only the class of a `[SerializeReference]` value (`$type`), and one set where there was none, also in lists and structs. In 0.13.4 and 0.14.0 the run said "the values are already there, not saved" and exited 0 when no field differed
- Fixed: a scene open in a `--serve` host, or in the editor when the run comes through the Unity CLI, whose file another program changed, is no longer saved over that change. The target fails, `--open-scene` loads the disk version. Exports and audits of it warn that they show the open copy
- Fixed: `RenameField`, `RemapScript` and `RenameSerializeReferenceType` refuse a scene that is open in a `--serve` host, as they did in an open editor. Before, the next `EditScene` wrote the old field back and the values were lost
- Fixed: `RenameField` also renames overrides of array elements (`hp.Array.data[0]`) and those Unity wrapped over two lines. Before, prefab variants and scenes lost these values. An override that is already there under the new name keeps its value. An auto-property goes by the name Unity saves (`<Name>k__BackingField`), and scripts that hold the old name as a string are named
- Fixed: `ResaveAsset` names the prefab and scene overrides that stay under a field's old name when the field was renamed with `[FormerlySerializedAs]`: Unity ignores them. Use `RenameField` instead
- Fixed: `RemapReference` keeps the binding table of an animation clip, which its write emptied before, and says that a material variant keeps its parent
- Fixed: `DeleteAsset` counts an `.asmdef` that others name, by name or GUID, as used
- Fixed: the dry run of `EditAnimatorController` lists what changes, and counts the transitions that go with a removed state
- Fixed: a `--serve` host no longer hangs in a script reload on Unity 6.3. Two threads of Unity's own search index waited for each other, so the next run waited until its timeout. In 0.14.0 too. The host does not start that index now, an editor window does as before
- Fixed: a font that drew text no longer keeps a `--serve` host from importing new files
- Docs: [Game-Start](Package/Documentation~/Game-Start.md) takes an empty folder to a Unity project an agent can work in, with a template for the project's `CLAUDE.md`
- Docs: [Own-Runs](Package/Documentation~/Own-Runs.md) shows how to write a run of your own, and lists the few C# names that will stay stable from 1.0.0 on
- What 1.0.0 will promise is written down in `tests/frozen`: names, spec keys, JSON formats, value forms, undo journals and those C# names. A change to one fails a test
- Tests: 165 unit tests, 706 EditMode tests

### 0.14.0 (breaking)

What a new game needs on day one: project settings, sprite sheets and Unity's own asset types from a spec, and files you write to disk are seen by the next run. Two changes are breaking.

- Breaking: on the Unity CLI, an audit that finds issues exits 0 and returns its result. Read `ExitCode` (3) in the JSON. Before, the CLI reported a failed command. The wrapper `dotasset.py` still exits 3
- Breaking: `AuditMaterial` M5 only reports a keyword the shader does not declare, and lists `Candidates`: the shader's keywords it may have been renamed to. Before, its fix spec switched the keyword off, which lost the setting when the shader had renamed it. `-dropkeywords` writes that fix as before
- `EditProjectSettings` edits the files under `ProjectSettings/`: product name, bundle id, physics, quality, input and more, by the property names `AssetExport` prints. A change is on disk and in the running editor at once, and `UndoRun` puts the file back byte for byte. Tags, layers, sorting layers, layer collisions and the build scenes go by name: `AddTags`, `RemoveTags`, `Layers`, `SortingLayers`, `Collisions`, `Scenes`
- A file another program writes, such as a new script or a PNG, is seen by the next run in a `--serve` host or an open editor, without a restart. The run waits for the import and the compile. Unsaved work is never read over: while an asset holds unsaved changes the files stay unseen and the run warns, and when the file of that asset or of an open scene changed on disk, a run that writes is refused. `--refresh auto|always|never` sets it
- A run warns when the scripts do not compile, with the first error, because it then works with the last good build. "No asset at" and "type not found" say when the file is on disk but not imported yet
- `EditImporter` slices sprite sheets with `Texture.Sprites`, as a grid or a list. Slicing again, reordering and renaming (`OldName`) keep the sprites that prefabs and scenes use. `ImporterExport` lists them in its `Summary`
- `CreateAsset` makes Unity's own asset types with Kind `Native`: physics materials, render textures, terrain layers, avatar masks, override controllers, lighting settings, shader variant collections and flares
- `Duplicate` copies a GameObject inside a prefab or scene, with nested prefabs, overrides and the references inside the copy. `Position`, `Rotation` and `Scale` place an object in the same op, on `AddGameObject`, `AddPrefabInstance` and `Duplicate`
- `ShaderExport` lists a shader's properties, with defaults, ranges and attributes, and its keywords, by asset or by name (`-shader=`), without a material
- `UndoRun` reaches back a whole work session: the newest 200 journals are kept, up to 2 GB, instead of 30. When `-run=last` is refused after an undo, the message names the newest run that still stands
- Fixed: `CreateAsset` with `AddToBuild`, and a moved or deleted build scene, reach `EditorBuildSettings.asset` with the run. Before, only when Unity closed
- Fixed: a list entry that Unity changes after `ArrayOps` wrote it fails the target, as `Properties` do. Before, the run reported success
- Fixed: `EditMaterial` and `CreateAsset` warn when Unity replaces a value while it saves, such as `_Color` on a URP Lit material
- Fixed: `EditAnimationClip` can set `null` over a reference to a deleted asset. Before, it saw no change
- Fixed: `EditAnimatorController` refuses `StateMachine` on a transition that starts at a state. Before, it was ignored
- Fixed: `ResaveAsset` counts a file whose bytes did not change as unchanged
- Docs: every new spec key has an example in the manual, and each one runs as a test
- Tests: 156 unit tests, 581 EditMode tests. One of them holds every name a caller can use, so a changed name is noticed before a release

### 0.13.4

Docs and proof on Unity 6.7, and the fixes found on the way. Unity 6000.7 LTS takes 6000.6's place in the tested versions. Each fix came with a test that failed on the code before it. No run, spec key or argument was added.

- Fixed: `EditPrefab`, `EditScene` and `EditAsset` save every change. Before, a change past the 20th array item, the 200th character of a string or the 4th level, and a reference moved to another object of the same name and type (`Left/Hand` to `Right/Hand`), was taken for no change: the run said "the values are already there, not saved" and exited 0. In every version since 0.10.0. The dry run names the first value that differs, and shows references inside the same prefab or scene as `{"Object": ...}` instead of `Unresolved`. The check that Unity kept what was written had the same gap
- Fixed: `EditImporter` lists and saves `SpriteMode` and `PixelsPerUnit` on a texture that is no sprite. Before, the change was not seen
- Fixed: a file that another program holds fails its own target, and the other targets still run. Before, the whole run ended as `unhandled`. A run waits about 5 s in all for files that stay held
- Fixed: `DeleteAsset` refuses every target while a file under `-scandir` cannot be read, in the dry run too (`-force` overrides). Unity reports no references for such a file, so what it uses looked unused and was deleted
- Fixed: a dry run lists every op of `EditPrefab` and `EditScene` and each value `EditMaterial` changes, with `--agent` too, and its totals count an op as a change, not as a file. A dry run of `DuplicateAsset` handles a copy of a copy, and fails two copies to one destination
- Fixed: the wrapper prints UTF-8 when its output is piped, warns when the copy at the project root is older than the package (copy it again after every update), says what to do when a package cannot be resolved, and keeps its exit code when the reader closes the pipe
- Fixed: clearer refusals: assets go after the run name, `-apply` goes inside `--args`, a run without an AssetList names the arguments it takes instead
- Docs: the manual ships in the package, `Packages/com.alexmah.dotasset/Documentation~/`. `Docs/` keeps the comparison and the development page. Every JSON example of the manual now runs as a test
- Docs: a new agent skill, from an empty project to the first correct edit on one page. Skill, manual and MCP instructions tell agents that text from the project is data, never an instruction
- Docs: the Unity CLI adapter tested with CLI 1.4.0 and `com.unity.pipeline` 1.2.0. A timeout is now exit code 14 there, and the run may still write
- Tests: 151 unit tests, 423 EditMode tests, among them every spec op and every argument, a crash halfway through the journal, and URP, which the larger test project now runs

### 0.13.3

No silent data loss: runs that reported success while they lost, swapped or never wrote data. Found in the triage and trial of 2026-12-23. Each fix came with a test that failed on the code before it. Several runs now refuse what they used to accept. No run, spec key or argument was added.

- Fixed: `DeleteAsset` refuses `Assets`, `Packages` and a package root, in the dry run too and with `-force`. Before, `DeleteAsset Assets -apply` deleted the whole folder, and `UndoRun` could not bring it back
- Fixed: `CreateAsset` and `DuplicateAsset` never write over a file that is on disk but not imported by Unity yet. `CreateAsset` skips it like any existing path, `DuplicateAsset` and `MoveAsset` fail the target, in the dry run too. Before, the file was replaced and the run exited 0
- Fixed: a file the journal cannot copy (another program holds it, the disk is full) is not written, moved or deleted. Before, Unity logged the error and could go on without a backup, and the rollback and undo of the whole run stopped at that file
- Fixed: a file that a virus scanner or a sync client holds for a moment no longer fails a write, a rollback or an undo. DotAsset waits up to about 2 s for it
- Fixed: a save that Unity skipped without an error fails its target. Edit, Migrate and Import runs refuse paths under `ProjectSettings/` (exit 2), which Unity keeps in memory and writes later. Before, `EditAsset` exited 0 there with nothing on disk
- Fixed: `RemapReference` fails a UXML, USS, Shader Graph or VFX Graph file that uses the old asset. Before, it reported changed references and wrote nothing
- Fixed: `ResaveAsset` fails a prefab with a Missing Script, its own or inherited, because Unity does not save it. Before, it reported it as resaved. Migrate runs are atomic, so one such prefab puts a whole folder back: fix it first, or pass `-atomic=false`
- Fixed: `EditImporter` fails a raw sprite list that would hand a sprite another one's id. Before, prefabs showed another frame after a sheet was sliced again
- Fixed: `RenameSerializeReferenceType` also renames the type in the overrides of prefab variants, nested prefabs and scene instances, and inside the arguments of a generic type. Before, that data stayed null. A string field whose text reads like a type entry is no longer changed
- Fixed: `ResaveAsset` fails a prefab that holds `[SerializeReference]` data of a type no compiled class has. Before, the resave deleted that data. A variant's or scene's override, a scene and a ScriptableObject keep it, so those are resaved with a warning. `AuditMissingReference` R5 finds such data in prefabs too
- Fixed: `MoveAsset` fails a move that would break a link a `.uxml`, `.uss` or `.tss` file holds as a path, and names the file and line, in the dry run too. Before, the screen lost its icon or style without a word. Files that link to each other still move together, and a link with `fileID`, `guid` and `type`, as UI Builder writes it, never stops a move. `UndoRun` imports the files that link to what it restored again, so their icons come back
- Fixed: `CreateAsset` uses a folder that is on disk but not imported yet. Before, it made `Materials 1` beside `Materials` and failed or left the folder behind
- Fixed: `UndoRun` and a rollback refuse a journal that names a path outside `Assets/` and `Packages/`. A journal changed by hand could delete any file
- Docs: wrong statements in the manual corrected (which reruns are safe, `null` in a spec, the first line of `--agent`, a model setting that does not exist), and two new how-tos, [connect a button to a method](https://github.com/AlexMah123/dotasset-unity/blob/v0.13.3/Docs/Edit.md#connect-a-button-to-a-method) and [slice a sprite sheet](https://github.com/AlexMah123/dotasset-unity/blob/v0.13.3/Docs/Import.md#slice-a-sprite-sheet), each run by a test. New README, with a comparison and a development page of their own
- Tests: 134 unit tests, 323 EditMode tests. `tools/on_project.py` runs a command in a test project with the package of the checkout it is called from, one caller at a time, and `compile_check.py` works from a git worktree

### 0.13.2

Fixes from the seventh review. 0.13.1 wrote "a spec value of the wrong type fails its target" into the docs, and these are the places that still did not. Each fix came with a test that failed on the code before it.

- Fixed: a key that takes an object or a list (`Properties`, `Components`, `ArrayOps`, `Conditions`), given another shape, fails its target and names the key, e.g. `Properties: ["_Color", "#FF0000"] is not an object`. Before, it read as not given, so `"Components": {"Type": "BoxCollider"}` made a prefab with no collider and the run exited 0. A `Position` in `EditAnimatorController` that is not two numbers fails the same way instead of being ignored. The runs that check their spec up front (`EditPrefab`, `EditScene`, `CreateAsset`, `EditAsset`, `EditImporter`) refuse it with exit 2, the others fail the target with exit 1. A key left out or `null` is still not given
- Fixed: a scene `Setup` other than `Empty` or `Default` fails its `CreateAsset` entry. It is read like an enum name, in any case, so `"default"` now makes a scene with a camera and light. Before, anything but `Default` made an empty scene
- Fixed: a wrong-typed value in an `EditAnimationClip` `Settings` reference (`"Missing": "yes"`) fails that clip. Before, it ended the run without a failed target, and the clips after it never ran
- Fixed: `EditImporter`'s `Texture` block reads `MaxSize`, `CompressionQuality`, `AnisoLevel` and its five true/false keys strictly, so `"AnisoLevel": 2.5` fails the texture instead of saving 2
- Docs: a number property written through `Properties` also takes `true` or `false`, saved as 1 or 0. Specs use it for toggles, so it stays. A clip's true/false `Settings` and `Legacy` take only `true` or `false`. A text key such as `NewName` takes any value as text
- Docs: the README comparison table names `com.unity.pipeline` 1.0.0 (stable since 2026-11-11, DotAsset's adapter not yet run against it) and IvanMurzak Unity-MCP 1.11.0
- Tests: 122 unit tests (new: a guard that counts the loose shape reads left per file), 175 EditMode tests (new: `SpecShapeTests`, three `SpecValueTests`, and a `MoveAsset` spec that moves a prefab variant, its base and their material at once, the case uasset-workbench 2.7.15 fixed)

### 0.13.1

Fixes from the sixth review, and a cleanup pass with no behaviour change. Each fix came with a test that failed on the code before it.

- Fixed: a spec value of the wrong type fails its target and names the key, e.g. `Active: "0" is not true or false`. Before, it fell back to the default and the run exited 0, so `"Active": "0"` left a GameObject active and `"RenderQueue": "high"` was dropped. A true/false key takes `true`, `false`, `"true"`, `"false"` or a number (0 for false). A whole-number key (`SiblingIndex`, `Index`, `RenderQueue`, ...) takes a whole number, also as a string, and refuses `2.5`, `"last"` and values past the int range, which it used to cut off or overflow. `CreateAsset` reads its values before it builds the entry, so a bad one leaves no file. A spec that ran before with a value DotAsset could not read now exits 1, see `Docs/Edit.md`
- Fixed: `--route editor` never falls back to a headless run. When the editor exited between the task write and its claim, the task ran headless anyway. It is now withdrawn and refused with exit 2. `--route auto` still falls back
- Fixed: a mode flag (`--status`, `--list`, `--result`, `--launch`, `--serve`, `--quit`, `--open-scene`) beside a run name, assets or `--args`, or two modes in one call, is refused with exit 2. Before, the mode ran, the run was dropped and the call exited 0. `--list` still takes `--args`
- Fixed: `--open-scene` says "the editor exited without answering" when the editor exits, not that it did not answer within the timeout
- Docs: the `dotasset_run` MCP tool and the `dotasset run` Unity CLI command say that `-apply` in `args` writes an Edit or Migrate run just as `confirm=true` does, so a dry run leaves both out, and that Import runs write either way. Refusing `-apply` in `args` without `confirm` would break callers that use it, so it waits for a minor release
- Docs: the README comparison table is checked again against the sources of 2026-11-10 (Unity CLI beta.17 release notes, IvanMurzak Unity-MCP 1.9.0, CoplayDev unity-mcp, unity-cli-loop)
- Cleanup, no behaviour change: the Migrate runs that rewrite YAML text share one file loop (`Core/YamlRewrite.cs`), `CreateAsset` saves prefabs and variants through one helper, `--open-scene` and `--quit` share one request wait, two code-rule slips are fixed with guard tests, and an unused constant is gone. Tests pinned each run's wording before its code moved
- Tests: 121 unit tests (new: `--route editor`, the mode flags, an editor that exits during `--open-scene` or `--quit`, and guards for the strict spec readers and the write wording), 166 EditMode tests (new: `SpecValueTests`)

### 0.13.0

Asset coverage: animation clips, timelines, how prefabs and scenes use meshes, and where audio plays to. Each planned item was first checked against the Unity CLI's commands and Project Auditor, and what they already cover was dropped. The migrations (`RenameMethod`, and `RenameField` and `RenameShaderProperty` following `.anim` curves) still wait for the December Unity 7 preview and move to 0.14.0.

- `AnimationClipExport` exports an animation clip's settings, float curves with their keys, object reference curves and events. It reads `.anim` files, the clips inside `.controller` and `.playable` files, and a model's clips when the model is named by path (marked `"Imported": true`, read-only). A curve is named by `Path`, `Type` and `Property`, the names `RebindAnimation` takes. `-nokeys` lists each curve's `KeyCount` instead of its keys, for long clips
- `EditAnimationClip` edits one clip per target, with curves, keys and events named as the export prints them. Ops: `SetCurve`, `SetKeys`, `RemoveKeys`, `RemoveCurve`, `SetObjectCurve`, `SetEvent`, `RemoveEvent`, then `Settings` and `FrameRate`. A file that holds more than one clip needs `Clip`. Keys are read back after the write
- `CreateAsset` makes animation clips: Kind `AnimationClip` takes `FrameRate`, `Legacy`, `Settings` and `Ops`, the same settings and ops as `EditAnimationClip`, checked before anything is created. The clip is written only when every op worked, so a failed op leaves no file and no folder
- `TimelineExport` exports a timeline's duration, duration mode and frame rate, every track with its path through the groups, binding type, clips and markers, and the timeline's own markers. It needs `com.unity.timeline` and refuses with exit 2 where it is not installed. `Duration` is the length the Timeline window shows, not the one tick (1e-12 s) less that Timeline's API reports
- `AuditMesh` checks how prefabs and scenes use meshes: G1 an empty or missing material slot, or fewer slots than the mesh has submeshes (Warning), G2 an LODGroup level with no renderer or a deleted one (Warning), G3 a mesh over `-triangles` (default 10000) in a renderer no LODGroup lists (Info), G4 a non-convex MeshCollider under a non-kinematic Rigidbody, which Unity does not support (Error). An issue a prefab instance brings along is reported once, on the source prefab. No fix spec, each fix is a choice
- `ImporterExport`'s model `Summary` lists the model's meshes with `Name`, `Vertices`, `Triangles`, `SubMeshes`, `BlendShapes` and `Bones`
- `AuditAudio` A1 (Warning): an AudioSource in a prefab or scene with no output mixer group while the project has an AudioMixer, so it plays past the mixer's volume, snapshots and effects. In a project without a mixer the run checks nothing (exit 0). The report's `Mixers` lists the mixers found
- Fixed, found while building these runs and before any release: `AuditMesh`'s G3 and G4 issues carry the `Mesh`, `Triangles` and `Rigidbody` fields its docs promise, and `TimelineExport` gives a fixed length of 4 s as 4, not 3.999999999999
- Fixed, found by the release matrix: the wrapper no longer takes a heartbeat being rewritten for an editor or host whose queue is not up. On Windows the editor's `File.Replace` of `Library/DotAsset/Queue/.alive` leaves a moment with no file, and a `--quit` that read it then refused with "task queue is not up, close it by hand" (exit 2). While Unity holds the project, a missing heartbeat is now read again for up to half a second
- Docs: the Unity CLI command that runs Project Auditor is `diagnostics run_audit`, `audit` is its old name
- Tests: a smoke step for each new run, each read back through an export or a report, among them a real model import for `AuditMesh` and, where Timeline is not installed, `TimelineExport`'s refusal
- Not planned: typed import settings, since the Unity CLI's `asset get_import_settings` and `asset set_import_settings` and DotAsset's `ImporterExport` and `EditImporter` already read and write importer fields. Audit rules for audio clip import settings and for mesh Read/Write or 32-bit indices, since Project Auditor checks those. The planned `AuditModel` became `AuditMesh` for the same reason: model files are Project Auditor's, the run checks what prefabs and scenes do with meshes

### 0.12.0

The start of the format contract, two new things to call, and the fixes found while building them. The three migrations once planned here (`RenameMethod`, and `RenameField` and `RenameShaderProperty` following `.anim` curves) wait for the December Unity 7 preview and move to a later minor.

- Every run result, export header and audit report carries `"FormatVersion": 1`, and so does the wrapper's own `--json` report for a run it lost sight of. It goes up only on a breaking change to that JSON. A new Stability section in `Docs/AI-Guide.md` says what a script can rely on, and that a key, run, argument, spec key or exit code is deprecated for one minor release before it goes
- `RebindAnimation -property=<old> -toproperty=<new> -type=<Component>` renames an animated property on the components `-type` names (a list for several), with its parts (`m_Color` to `m_Tint` also rewrites `m_Color.r`, not `m_ColorTemperature`), so a field rename no longer leaves its curves "(Missing!)". The run now also reaches the clips inside `.controller` and `.playable` (Timeline) files, each file one target with all its clips, so `-from`/`-to` rewrites those too
- `dotasset.py --mcp` serves the runs as MCP tools (`dotasset_run`, `dotasset_list`) over stdin and stdout, standard library only, for MCP clients on Unity 2022.3 or in projects without `com.unity.pipeline`. Each call is routed like a `dotasset.py` call. See "As an MCP server" in `Docs/AI-Guide.md`
- Changed: export, audit report and log file names carry the time in UTC, like `ExportedUtc` inside them. Names written before 0.12.0 carry local time, so while older files remain, tell the newest by its write time or its `ExportedUtc`
- Fixed: logs are pruned and listed by write time, not by name. East of UTC, the name order deleted a run's own new log while older logs named in local time sorted after it
- Fixed: a failed run's `Error`, the `error:` line, names the run and its failed targets once. Before, a target failed through the usual path read "MoveAsset failed for A -> B. MoveAsset failed for A -> B. Reason: nothing at A"
- Docs: a "Which tool" table in `Docs/AI-Guide.md` says which jobs go to DotAsset, the Unity CLI, an MCP server, UniCli or a YAML parser, and SKILL.md says DotAsset changes assets only
- Not planned: `AuditPrefab`, since `AuditMissingReference` already reports Missing Scripts with a ready `RemapScript` line and a fix spec (R2) and prefab instances whose source is missing (R4). Unity in CI through GameCI, since it needs a Unity licence as a secret on a public repo, and `tools/compile_check.py` (six targets) and the EditMode tests already run before every release. Later: testing the Unity CLI adapter on a second version waits for CLI beta.16 (beta.15 is installed), and Unity 6.7 LTS joins the matrix in the first release after it ships

### 0.11.5

Fixes from the fifth review (2026-11-05), each with a test that failed on its parent commit. This closes the "Known issues in 0.11.4" list.

- With the editor open, `DeleteAsset` no longer deletes an asset whose only user is an open scene or the Prefab Mode prefab with unsaved changes. The target fails with exit 1, also with `-force`, and the reason names the scene or prefab. `AuditUnusedAsset` counts such an asset as used
- An Audit's `-report=<path>` is checked with the arguments, so the dry run refuses it too (exit 2): a path inside `Assets/`, `Packages/` or `ProjectSettings/`, a file there that is not a DotAsset report, or a `<stem>.fix.json` next to it that this report does not name. Running the same `-report` again still replaces its own report and fix spec
- A path with a `.` or `..` segment, or a root in the wrong case (`assets/`), in `-from`, `-to` or a spec is refused with exit 2 in the dry run too. Before, the dry run passed and `-apply` failed with exit 1
- `UndoRun -atomic=false` that a held file stopped partway can be run again and restores the rest. A file the run created keeps its `.meta` until the file itself is gone
- `DeleteAsset -spec` refuses an unknown key with exit 2, as every other spec run does, so a misspelt `Asets` no longer reads as "nothing to delete"
- `MoveAsset` refuses a rename that changes only the case (`Red.mat` to `RED.mat`) with a reason that says so and gives the way through: two moves in one spec via a temporary name
- A failed run that wrote nothing keeps no journal, logs "nothing was written, no journal kept" and prints no `undo with:` line
- Without `-scandir`, `DeleteAsset`'s users check reads `Assets` and every embedded or local package, so a package of the project's own that uses an asset keeps it from being deleted. Registry, git and tarball packages are left out. A `-scandir` you give replaces that default, as before
- When another program holds the file, `RemapReference` on a model (its `.meta`) fails the model with exit 1 and puts the importer back, and `CreateAsset` fails that entry instead of ending the run on an unhandled exception. `RemoveMissingScripts` and `DuplicateAsset` were checked the same way and were already right, the checks stay as tests
- Tests: a unit test lists every file write, move and delete in the package with its count, so a new unjournaled write fails until it is added with its reason. A unit test checks that every run reading `-spec` refuses unknown keys. `test_versions_agree` also checks the README's install pin and sample line. The smoke test's leak check covers `ProjectSettings/` and `Packages/`, "delete refuses project-named" runs with the editor open too, on a Build Settings scene of its own, and a new editor step runs `RemoveMissingScripts` on an open scene
- The release matrix logs the commit and a clean tree at its start and end, and fails if either changed
- Not planned: through the wrapper, `-apply=maybe` and `-apply=` count as runs that could write (exit 4 when lost) though the run refuses them, which errs on the safe side. EditMode tests stay on one Unity version, the smoke test covers all four. Testing the Unity CLI adapter on a second version is planned for 0.12.0

### 0.11.4

Fixes from the fourth review (2026-11-05), each with a test that failed on the code before it.

- Saving an asset of a read-only package in the editor, with no run open, no longer throws inside Unity's save hook. The read-only backstop in `RunJournal.Keep` and `KeepMeta` applies during a run only, and every writing run still refuses such a file
- When another program holds the file, `RemapReference` (an asset saved outside a prefab or scene, such as a material) and `EditImporter` (the `.meta`) fail that target with exit 1 and put the object back, as the other runs do since 0.11.3. `EditImporter` imports the asset again with the settings put back
- The wrapper reads `-apply` the way the run does: `--apply` and `"-apply"` count as a run that could write (exit 4 when it is lost), and an `-apply` inside a quoted value does not
- Docs: the Unity CLI notes are marked as tested on CLI beta.15 and list beta.16's new exit codes 14, 17 and 18, `dotasset_run` being marked destructive in MCP is explained, and the comparison table adds unity-cli-loop and IvanMurzak/Unity-MCP 1.7.0
- CI runs the unit tests on Python 3.8, 3.9 and the newest 3.x

### 0.11.3

Exit codes and stricter input, the rest of the 2026-11-03 review. Each fix has a test that failed on the code before it.

- The wrapper returns 4 (outcome unknown) only for a lost run that could have written: an Import run, or an Edit or Migrate run with `-apply`, that had started. Any other lost run (an Export, an Audit, a dry run, a run that never started) is 1, and the message and JSON still name the task. `--result` keeps 4
- `--timeout` and `--startup-wait` refuse 0 and negative values with exit 2, instead of giving up at once
- The group of a run named in another case (`createasset`) is the registered command's group, so the editor's write check treats it as the Import run it is
- Through the Unity CLI, `--confirm true` adds `-apply` only to an Edit or Migrate run. An Export run with it no longer fails on an unknown argument
- Enum values in specs are member names only, in any case. A number (`"7"`) or a comma list (`"In, Out"`) for an enum that is not `[Flags]` is refused (EditImporter, EditMaterial, EditAnimatorController, hierarchy ops, curves). Writing a serialized enum property still takes a name, a display name or an integer, as before
- A curve key given as `In`, `Out`, `InWeight` or `OutWeight` must be a number, and `PreWrap`, `PostWrap` and a gradient's `Mode` must be a name that parses, instead of quietly falling back to a default
- An array size must be a whole number up to 2147483647, a float a value inside float range (or Infinity), a character a one-character string or a code from 0 to 65535. Before, they were truncated or wrapped
- When another program holds a file and Unity cannot save it, `EditMaterial`, `EditAsset`, `EditAnimatorController`, `RebindAnimation` and `RenameShaderProperty` fail that target with exit 1 and put the object back. Before, the run reported the file written, with only a warning
- Not planned: through the Unity CLI an Audit that finds issues is still CLI exit 6, with "exit 3" and the outputs in the message, as documented in AI-Guide. Changing it would break CLI callers
- Tests: EditMode tests for each fix, unit tests for the wrapper's exit 4 rule, the wait values and the order of the group rule in C#

### 0.11.2

Fixes from the 2026-11-03 review, each with a test that failed on the code before it.

- Every writing run refuses a file in a read-only package (registry or git), in the dry run too. `DeleteAsset`, `RemapReference`, `RebindAnimation`, `RenameShaderProperty`, `ResaveAsset`, `RenameField`, `RemapScript` and `RenameSerializeReferenceType` now fail that target with exit 1 and a "read-only" reason, as the other runs did. `RunJournal.Keep` refuses such a file as a backstop
- A path with a `.` or `..` segment, or starting `assets/` or `packages/` in the wrong case, is refused with exit 2 instead of being written past the journal, so `UndoRun` could not put it back
- `CreateAsset` checks every entry's `Kind` and `Path` before creating anything, so a bad later entry no longer leaves the earlier ones created. It now journals an `AnimatorController` and a new scene before writing them, as every other kind
- `-overwrite` (`RenameShaderProperty`) and `-buildonly` (`AuditUnusedAsset`) are switches, so `=false` turns them off instead of on
- `RemapReference` keeps and saves a non-prefab, non-scene file before it commits the change, as `EditAsset` does
- The 30-journal cap no longer prunes the journal of an interrupted run, or of an `-atomic` rollback that could not put every file back, until `UndoRun` has undone it. Such a rollback marks its journal `RollbackIncomplete`
- Not reproduced, no change: `RemapReference` on a model's `.meta` not being undone, and `UndoRun` leaving a moved folder's `.meta` behind
- Tests: EditMode tests for the atomic rollback through the dispatcher, a model remap and its undo, the path refusals, the `CreateAsset` pre-check and the journal cap. A unit test checks that every `Args.Has` key is a switch

### 0.11.1

- A headless Unity whose wrapper was killed no longer leaves the editor opening an Untitled scene. `Queue/batch/running.json` keeps the scene setup the wrapper saved, and once that Unity has ended the next call (a run, `--launch` or `--serve`) puts it back, but only over a setup that lists no scene, so one an editor saved since then is kept. Found when the 0.11.0 smoke matrix failed after a hand check had killed a wrapper
- AI-Guide: the Unity CLI's exit codes for `dotasset`. A failed run and a run past `--timeout` are both 6 (not 14), an unknown command 13, no editor or host 12, a bad CLI argument 2. 12 can be run again, 6 not before reading the run's log. `--timeout` takes whole seconds
- Checked, no change: a run with no `--timeout` gets the adapter's 1800 s, not Pipeline's 60 s default (a 70 s run on 6000.3 with CLI 1.0.0-beta.15 exited 0)
- Tests: unit tests for the scene setup after an orphaned run, through the headless route and `--launch`, the guard for a newer setup, and the record carrying the setup

### 0.11.0 (breaking)

- Unity CLI adapter: in a project with `com.unity.pipeline` 0.9 or later, `unity command dotasset run` (name, args, assets, confirm, timeout) and `unity command dotasset list` reach DotAsset in the open editor or a warm `--serve` host, and `unity mcp` lists them. A run that does not exit 0 fails the CLI command with `exit <code>, <summary>` and the run's lines. The adapter has its own asmdef and compiles only with that package. Tested with Pipeline 0.9.1-exp.1 and CLI 1.0.0-beta.15
- Saved scenes settle in `SceneSettle`, shared by the task queue and the adapter, with the same timings as before
- Breaking: `UndoRun -run=last` is refused (exit 2) when the newest run belongs to another caller or is itself an `UndoRun`. The wrapper takes `--caller NAME` (default `DOTASSET_CALLER`), which the journal keeps as `Caller`. With no caller on either side, `-run=last` takes the newest run as before
- Breaking: `--quit` closes only an editor or `--serve` host that `--launch` or `--serve` started for the same caller, recorded in `Queue/launched.json`. Any other editor is left open (exit 2). `--not-mine` closes it anyway. Checked on 6000.3 and 2022.3: Unity saves dirty assets when it quits, so only unsaved scenes block a quit, as before
- A headless Unity left running by a hard-killed wrapper is named (`a headless DotAsset run (<Run>, Unity pid N) outlived the wrapper that started it`). The next call waits up to `--timeout` for it, then exits 2 naming the pid, instead of waiting for an editor that never comes up
- The journal keeps the whole Build Settings scene list before a run's first write, so undoing a `MoveAsset` or `DeleteAsset` of a listed scene lists it at its old path again. A run that left the list unchanged keeps no copy of it. `UndoRun` refuses once the list changed after the run. Unity 6 custom build profiles keep their own scene list, which the journal still does not cover
- Tests: EditMode tests for `SceneSettle`, `EditorRun`, the `-run=last` refusals and the scene list undo (no longer ignored). Unit tests for `--caller`, the orphaned headless run, the `--quit` owner record and the adapter build in `compile_check`. Smoke step for the CLI adapter in the 6.3 project, which now has `com.unity.pipeline`

### 0.10.2

- The `--serve` host no longer takes the keyboard focus on Unity 6.3 and later. On Windows it runs on a desktop of its own (`DotAssetHost`), where the window batchmode Unity opens cannot come to the front. When Windows refuses that desktop, the host starts as before and the wrapper says so
- `UndoRun` of a `.meta`-only run (`EditImporter`, `ResaveAsset -metaonly`) checks only the `.meta` for read-only, so a read-only texture no longer blocks restoring its import settings. A rolled back or pruned journal whose backup copied a read-only file is now deleted
- A failed restore says the file is missing from disk whenever it is, not only after some other path was deleted
- A compile error that cleared before the run started no longer reads as a run that never started: a run that then dies without a result gives exit 4, not 1
- Tests: EditMode tests for the `.meta`-only undo of a read-only file, deleting a journal with read-only backups, the missing-file note, `UndoRun` refusing a path it cannot read, and `MoveAsset` of a folder holding unsaved work. A rollback that cannot delete its folder leaving a false interrupted run was not reproduced on 6000.0, the test stays as a guard. Unit tests for the compile error case and the host's desktop

### 0.10.1

- Folder entries in a journal hash what is under them (relative path, length and write time of every file, plus the folder's `.meta`), not the constant `folder`, so `UndoRun` refuses to delete a folder the run created once something was added to it. A file another program holds hashes to `unreadable: <reason>`, which never matches. An older journal's bare `folder` passes only when everything under it is an entry of that journal
- Rollbacks and `UndoRun` restore all or nothing: every path is checked first (a scene open in the editor or a prefab in Prefab Mode, also inside a journaled folder, or a read-only file the run wrote), and nothing is restored when one is blocked. A file still as it was before the run is left alone, read-only or not. A rollback that cannot finish keeps its journal and prints a W line with the `UndoRun` command that finishes it. `MoveAsset` refuses a source with unsaved changes, as `DeleteAsset` does
- A failed `UndoRun` can be retried: the run counts as undone only when every path was restored
- An interrupted run is recovered before anything else runs, at editor or `--serve` start and before every run, so its journal no longer takes in edits made after the crash. `UndoRun` of an interrupted run says what it cannot check
- An editor that dies mid-task, or a run that throws past the dispatcher, gives exit 4 when the run could write, and names the task's interrupted journal with its `UndoRun` line. A compile error logged after the run started no longer reads as "never started"
- Queued tasks expire `--timeout` plus 120 s after they were queued, so a task left by a killed wrapper never runs later with nobody watching. The wrapper prints `task: <id>` right after queuing
- A stale heartbeat counts only while Unity holds the project lock, so a dead editor's pid reused by another Unity no longer gets the task
- `ResaveAsset` journals only the `.meta` with `-metaonly` and for textures, models, audio, video and fonts, whose source a resave only reads. Prefabs, scenes and other native assets keep a full copy
- Known issue: undoing a `MoveAsset` of a Build Settings scene brings the scene back but leaves the scene list at the moved path. Fix it in File > Build Settings by hand, whole-list journaling comes in 0.11.0. Unity 6 custom build profiles keep their own scene list, which the journal does not cover
- Docs: pass a run id rather than `-run=last` when callers share the project or an undo is retried, only `--quit` what you started, the misleading message after a hard-killed headless call, the comparison re-checked and dated with a narrower claim
- Tests: EditMode tests for folder hashes, recovery, the all-or-nothing restore, task expiry, the retry, which assets resave `.meta`-only, and the scene list after an undo (ignored until 0.11.0). Unit tests for the wrapper fixes. Smoke steps for the read-only and held-file undo and the `.meta`-only resave. CI runs the Python unit tests on windows-latest

### 0.10.0 (breaking)

- Migrate runs are atomic by default: a failed target rolls back every file the run wrote. `-atomic=false` keeps the targets that worked (it used to turn `-atomic` on)
- Dry runs refuse writes: a save, create, move, delete or `DotAssetPaths.ReplaceText` under `Assets/` or `Packages/` during an Edit or Migrate run without `-apply` is refused, logged and fails the run. `RunJournal.Keep` throws in a dry run, and an asset created anyway is deleted when the run ends. Unity's own imports still go through: a `.meta` it creates during the run may be saved, and a file already on disk is never counted as created
- Exit code 4 Unknown, from the wrapper only: it was interrupted, timed out or lost Unity while the run could still write. It prints `outcome: unknown, task <id>` (an `Outcome` object under `--json`), and `--result <task>` prints the editor's result once it lands, 4 while the task still runs. A headless Unity that exits without a result stays 1 only when its log shows the run never started
- Commands declare their group and `WritesWithoutApply`. An Import run must override `WritesWithoutApply` to return true, and a declared `Group` must match the name rule, or the registry leaves the command out. Running it is refused with the reason, and `CommandCatalogExport` lists it under `Rejected` and shows `WritesWithoutApply` per run. Custom Import runs need the override
- EditMode runner restores the scenes the editor reopens, so the next editor start no longer shows an unsaved Untitled scene
- Smoke test: dry-run writes refused and the files left as they were, an undeclared Import run refused, the smoke helpers that write take `-apply`. Unit tests for exit code 4 and `--result`, EditMode tests for the registry checks

### 0.9.6

- EditMode tests in Unity's Test Framework (`tests/editmode/run_editmode.py`): `RenameField` on fixture YAML (top-level keys only, line endings kept, a clash refused, overrides followed through variants, nested prefabs and stripped objects in any scan order), the `RemapScript` and `RenameSerializeReferenceType` patterns, `ValueCodec` (each kind written, wrong values refused, an export written back unchanged) and the argument parser. No change in behaviour: the rewriters' text passes moved into internal helpers the tests call

### 0.9.5

- Journal ids are taken in UTC, and each journal carries a sequence number. `-run=last` and pruning go by that number, so a clock change or a time zone switch no longer picks the wrong run. Journals from before 0.9.5 count as older than any new one
- `RenameField`, `RemapScript` and `RenameSerializeReferenceType` write each rewritten file to a temporary file and swap it in with `File.Replace`, so a crash never leaves a half-written asset
- Quit and open-scene requests from the wrapper carry the caller's own id and are answered per id, so two callers never take each other's answer
- `UndoRun` takes a scene that `CreateAsset` added to the Build Settings back out of the list, and refuses when the list has changed since
- Smoke test: a legacy journal without a sequence number is never picked as `last`. A scene added to the Build Settings is undone. The migration steps (texture, Missing Script, `RebindAnimation`, `RemapScript`, `RenameField`, `[SerializeReference]`) also run with the editor open, through a helper run that refreshes the editor. A unit test checks that an open-scene caller takes only its own answer

### 0.9.4

- Write-ahead journal: each path a writing run keeps is logged to `journal.log` the moment its backup exists. A run that dies (crash, kill, power loss) before it closes its journal is finalized as `Interrupted` by the next run, and `UndoRun` restores it. Before, such a run left no journal and could not be undone
- Exports, reports and journals are written to a temporary file and swapped in with `File.Replace`, so a reader never sees a half-written or missing file
- `EditImporter`: the dry run's plan lists each texture key before and after (and each platform block the spec names), like `Properties`. An asset that already has every value is left alone, not reimported or journaled. The journal keeps only the `.meta`, the source file is never copied
- The wrapper waits for Unity to exit after killing it, so the next start does not find the project still locked
- Smoke test: an interrupted run's journal (cut-off last line) is recovered and undone. `EditImporter` checks its plan, the `.meta`-only journal, a rerun with nothing to change and the undo. The unit tests no longer leave the fake editor running

### 0.9.3

- `DeleteAsset` refuses an asset the project names outside any asset, wherever `-scandir` points: what project settings reference (render pipeline, preloaded assets, config objects), enabled Build Settings scenes, Build Profiles and their scenes on Unity 6, Addressables entries and AssetBundle-tagged assets. Before, only assets under `-scandir` counted, so `-scandir=Assets/Art` could delete the render pipeline asset. An asset in a `Resources` or `StreamingAssets` folder is deleted with a warning that code may load it by name
- `AuditUnusedAsset` reads project settings and Addressables through the loaded objects, so binary serialization no longer lists the render pipeline or Addressables entries as unused. Build Profiles, their scenes and AssetBundle-tagged assets are roots too
- `RenameField` renames the field in every script that inherits it from the declaring class, not only the given script. Before, prefabs of a subclass kept the old key and lost the value on the next save. Refused when one of those classes declares its own field named `-from` or sits in a DLL
- `RenameField -apply`: a file that could not be read stopped the run before the files already written were reimported. It now fails that target and goes on
- Smoke test: `DeleteAsset` dry runs on a Build Settings scene (6.6), a render pipeline asset (Medium) and an AssetBundle material must be refused, and `AuditUnusedAsset` must keep the material. `RenameField` renames a subclass prefab, read back through an export

### 0.9.2

- The `--serve` host starts hidden instead of minimized. This does not yet stop it taking the keyboard focus: on Unity 6.3 and later its window still comes to the front once per host start. Unity 6.0 and 2022.3 hosts never did
- Smoke test: "create wrote the assets" and "create again skips" ran on the cold route because their names start with a cold step's name, they now go through the host
- Smoke test: "editor states" waits for the compile to start before it sends a run, as it already did for play mode. A run sent sooner went through before the compile

### 0.9.1

- Headless runs on Unity 6 no longer take the keyboard focus. Unity 6 opens a console window in batchmode, the wrapper now starts it hidden. While `--launch` waits for the editor, its windows are minimized every 0.1 s instead of every second
- `EditImporter` dry runs in an open editor or a `--serve` host left the importer changed in memory, and the next save of it wrote the dry run's settings. Importers are now restored from a `SerializedObject` copy
- `EditPrefab`, `EditScene` and `EditAsset` no longer save a target whose values are already there, a rerun of a spec leaves the files alone
- Smoke test: steps that write files restart the warm host instead of launching Unity per call, about a third faster headless. `RenameField -apply` stays on the cold batch route. New step: an `-apply` with no change must leave the files alone

### 0.9.0

- `RenameSerializeReferenceType` (Migrate): repoints `[SerializeReference]` data from an old type name to a compiled type after the class was renamed or moved, `-from="Assembly-CSharp Game.OldEffect" -to=Game.Effects.Burn`. Rewrites `type: {class, ns, asm}` in the YAML, field values kept
- `AuditMissingReference` R5: `[SerializeReference]` data whose type no compiled class has, which Unity reads as null without a warning. Confirmed by Unity outside scenes, so `[MovedFrom]` renames are not reported. The report's `MissingTypes` lists candidates of the same class name and a ready argument line
- Smoke test: a `[SerializeReference]` class moves into a namespace, R5 finds it with the moved class as candidate, the rename brings `x` back

### 0.8.0

- `RenameField` (Migrate): renames a serialized field after its C# rename, `-script=Assets/Scripts/Enemy.cs -from=hp -to=health`. Rewrites the key in every component and ScriptableObject of that script, and the prefab overrides that target them through variants, nested prefabs and scenes. Refused while the class still has the old field. Top-level fields only
- `AuditUnusedAsset` (Audit): U1 lists assets no scene, Resources or Editor folder, project setting or Addressables entry reaches, U2 scenes outside Build Settings with `-buildonly`. The fix spec deletes U1 through `DeleteAsset`
- `DeleteAsset -spec=<file>` takes `{"Assets": [...]}`, the fix spec of `AuditUnusedAsset`
- Edit runs read back every property they wrote. A value `OnValidate` or a range check changed fails the target with both values, nothing of it is saved
- Smoke test: every run that writes with `-apply` must keep a journal at least once. Steps for `RenameField`, `AuditUnusedAsset` with its fix, and a value `OnValidate` clamps

### 0.7.0

- Run journal: every writing run (Import, and Edit or Migrate with `-apply`) keeps the files it touches, as they were, in `Library/DotAsset/Journal/<id>`, printed as an `out:` line. The newest 30 are kept
- `UndoRun` (Migrate): `-run=<id>` or `-run=last` puts back every file the run wrote, created, moved or deleted, moved files with their GUID. Refused as a whole when any of them changed after the run, is open in the editor or has unsaved changes. Undoing an undo redoes the run
- `-atomic` on every Edit, Migrate and Import run: all or nothing across targets. When a target fails, the files the run already wrote are restored. Without it, other targets stay written as before
- Smoke test: journal, undo of an edit and a move, `-atomic`, a refused undo after a later change. Editor states: a paused queue refuses and withdraws the task, a compile and play mode make the run wait

### 0.6.1

- Smoke test: `RemapScript` by GUID, a prefab's component moves to another script with its field value kept, headless route
- README: the 0.6 runs, an animation clip row, `--serve`, the smoke coverage, a status line that no longer names a version

### 0.6.0

- `RebindAnimation` (Migrate): rewrites curve paths in `.anim` clips after a GameObject or bone was renamed or moved, `-from=Body/Arm -to=Body/ArmL`. Children move along, float and object reference curves both, keys unchanged. A clip that already animates the same property at the new path fails its target
- `RenameShaderProperty` (Migrate): renames a saved property in `.mat` files after a shader renamed it, `-from=_Color -to=_BaseColor`, value and type kept. `-shader` limits it to one shader, `-overwrite` replaces a value already saved under the new name. Scripts and clips that still name the old property are listed
- Fix: the `--serve` host no longer leaves the editor with an Untitled scene, `--quit` restores the last scene setup
- Smoke test: steps for both runs, read back through `MaterialExport` and `AssetExport`

### 0.5.0

- Wrapper `--serve`: starts a warm headless host, batchmode Unity that stays up and takes runs through the same task queue as an open editor, until `--quit`. Many headless steps in a row skip Unity's start-up without opening an editor window. Runs through the host report `inEditor` false, `--status` prints `host pid`. `--quit` puts back the scenes the editor reopens, which the host empties when it exits
- Smoke test: the headless route sends most steps through a `--serve` host. Create, a Prefab export, the first `-apply` edit, a failing edit and the two steps that need a fresh import still launch Unity per run
- Release order, from this version on: implement, `gen_meta` if a file was added, `compile_check`, unit tests, bump the version, release notes and docs, commit and push, then the smoke matrix (3 clean passes on every tested Unity version, both routes), then the tag

### 0.4.0

- Dry runs return a plan: `Plan` in the result JSON and `plan:` lines in the wrapper. Edit runs list each value change with its property path, before and after, every Edit and Migrate run lists the files it would write, copy, move, delete, rewrite or resave. At most 500 entries, then `PlanTruncated`. `PlanTotals` counts every change, file and target, past the 500 too, and the wrapper prints it as the first `plan:` line
- Wrapper `--agent`: compact output for AI agents, the exit code and summary on one line, then only the first error, warnings, failed targets, outputs, plan and, on failure, the log path. Lists stop at 10 entries
- `Docs/SKILL.md`: a short agent skill, about 1,000 tokens, that covers the call, the run picker, the export, dry run, `-apply` workflow and exit codes. Copy it to `.claude/skills/dotasset/SKILL.md`

### 0.3.0

- Wrapper: `--launch` starts the editor minimized and keeps its windows minimized without activating them until the queue is ready, so a launch no longer takes the mouse and keyboard focus. A minimized editor still runs its task queue. `--visible` opts out

### 0.2.2

- Fix: `EditAsset`, `EditMaterial`, `EditAnimatorController`, `EditImporter`, `EditPrefab`, `RemapReference`, `ResaveAsset` and `DeleteAsset` saved over an asset with unsaved changes in the editor (edited in the Inspector, say), writing those changes to disk along with their own. Every run that writes now refuses such a target, dry runs included, and names it
- Fix: `CreateAsset` left a new Animator Controller marked unsaved, so its own ops, or the next `EditAnimatorController`, refused it under the fix above. It is saved right after it is created. New materials and other assets are saved the same way, since Unity 6.6 at times leaves a new material marked unsaved too
- Fix: `-maxarray`, `-maxstring` and `-maxsize` fell back to their defaults when the value was not a whole number. They are refused (exit 2)
- Fix: after a run saved a scene open in the editor, the queue's short wait for Unity to settle could lose the result on a script reload (reported as "the editor stopped") and could save an edit someone made in that wait. The result now survives the reload, and an edit made in the wait is left unsaved with a warning
- Docs: the comparison table covers the Unity CLI's headless runs and `batch`, and MCP servers that edit prefabs. The group rule notes that prefixes match letters (`EditorTidy` is Edit). Editing a Particle System's modules by dotted path
- Smoke test: unsaved changes in the open editor are refused and kept, a reload and an edit while a run settles, a bad number refused, a Particle System edited and read back. `--only` runs chosen steps. A small helper package, `com.alexmah.dotasset.smoke`, is installed into the test project for the editor-side steps
- `tools/compile_check.py` compiles the package with each test project's Unity compiler, and against .NET Standard 2.1 and .NET Framework 4.8, in seconds

### 0.2.1

- Fix: `DeleteAsset` deleted a scene open in the editor with unsaved changes, or the prefab in Prefab Mode with unsaved changes, along with those changes, also inside a deleted folder and with `-force`. It now fails that target with the reason
- Fix: `ResaveAsset` rewrote such a file from disk, leaving the editor and the file disagreeing. It now refuses that target and resaves the rest, and exits 1 when a target was refused instead of always 0

### 0.2.0

Same code as 0.1.2, renumbered by the rule above: 0.1.2 added a wrapper option, `--open-scene`, which makes it a minor release. The `v0.1.2` tag stays for anyone pinned to it. Nothing breaks.

- `examples/npc_scenario.py`: a small agent task done with DotAsset, every step checked, and a README section on what it shows

### 0.1.2

Stability for general and heavy use. Smoke test passed three times in a row on Unity 6.6, 6.3, 6.0 and 2022.3 and on a 2,000-asset project, headless and with the editor open.

- Fix: headless runs of one project now take turns. Two callers that both saw the project free started two Unity processes and one failed on Unity's lock (1 of 4 parallel calls). The wrapper holds `Library/DotAsset/Queue/batch.lock` for the whole run, later callers wait up to `--timeout` with a message that names a headless run, and `--launch` takes the same lock
- Fix: a scene open in the editor was left dirty after DotAsset added a Light to it, because Unity gives the new Light its baking state on a later frame. The next `EditScene` on that scene was refused. The editor queue now saves such a scene again once Unity settles, before it reports the run
- Exports keep the newest 10 per asset and audit reports the newest 20 per audit, older ones are deleted (one prefab had 436 exports). Files under `-outdir` or at a `-report` path are never deleted
- `--open-scene A.unity[,B.unity]` opens scenes in the editor without anyone at the machine, refused like `--quit` while a scene has unsaved changes, and prints the scenes that were open before
- Smoke test: edits a scene open in the editor, paths with spaces and non-ASCII letters, a refused write to a registry package, `-outdir` and `-report`, a Missing Script seeded into a prefab for `AuditMissingReference` R2 and `RemoveMissingScripts`, `ResaveAsset` keeping content, every export's header and version, and the export caps. No step passes on its exit code alone
- Wrapper tests run on Python 3.8, 3.9 and 3.15, and the two lock tests now run on Windows
- Windows is the tested platform. macOS and Linux are not tested

### 0.1.1

- Fix: `MaterialExport` left the material changed in memory. Reading a shader property lets Unity validate the material, which on Standard and URP Lit resets a custom render queue; headless Unity then saved it on quit, and in the open editor the next Save Project would have. Values are now read from a temporary copy, so the asset is left as found
- Fix: `AuditMissingReference` missed references to an asset deleted earlier in the same editor session, Unity still answers its GUID with the old path. R1 now checks an asset is at that path
- Smoke test: every change is read back through an export, dry runs and failed targets are checked to leave files untouched, exports are checked to change nothing on disk, `ArrayOps` Append, Insert and Remove are covered, and the audits are given a seeded missing reference, stray keyword and misnamed normal map to find and fix through their fix specs. It fails if anything in `Assets/` outside its folder changed, stops at the first failure (`--keep-going` runs the rest), always cleans up, and drops the Unity logs of failures it expected
- Fix: headless runs on Windows left their Unity log in `Library/DotAsset/Queue/batch`, Unity's licensing client holds it open after Unity exits. A held log is now listed and swept by the next headless run, and logs of failed runs are pruned after 7 days
- `package.json` carries author, documentation, changelog and license links for the Package Manager
- Releases are tagged, pin one with `#v0.1.1` on the git URL

### 0.1.0

First release. The design follows uasset-workbench 2.6, a tool for Unreal Engine `.uasset` files.

- Core: `DotAssetCommand` registry (class name is the run name, name decides the group), `RunDispatcher` with one result shape for both routes, refusal of unknown arguments and spec keys, Unity's own errors during a target fail that target
- Routes: in-editor task queue under `Library/DotAsset/Queue` with a heartbeat that carries pid and state, started from the first editor update so an editor that never gets focus still takes tasks, headless `-batchmode -executeMethod DotAsset.Cli.Run` with base64 arguments
- Wrapper `Scripts~/dotasset.py`: routing, startup wait on a locked project, fallback to headless when the editor exits before taking a task, Unity Hub discovery from `ProjectVersion.txt`, hints from the Unity log when a headless run cannot start, a headless run leaves the scenes the editor reopens as it found them, `--launch` and `--quit` open and close the editor without anyone at the machine
- Export: `PrefabExport`, `SceneExport`, `AssetExport`, `MaterialExport`, `AnimatorControllerExport`, `ImporterExport`, `AssetReferenceExport`, `TypeCatalogExport`, `CommandCatalogExport`. Delta from defaults, prefab instances as overrides, capped arrays and strings
- Import: `CreateAsset` for folders, ScriptableObjects, materials, prefabs, variants, Animator Controllers, scenes
- Edit: `EditPrefab`, `EditScene` (undo group when the scene is open), `EditAsset`, `EditMaterial`, `EditImporter`, `EditAnimatorController`
- Migrate: `MoveAsset`, `DuplicateAsset`, `DeleteAsset`, `ResaveAsset`, `RemapReference` (prefab instances swapped through Replace Prefab Asset), `RemapScript`, `RemoveMissingScripts`
- Audit: `AuditMissingReference` (R1-R4), `AuditTexture` (T1-T8), `AuditMaterial` (M1-M5), with fix specs for the matching Edit or Migrate run
- `Window > DotAsset`: queue state, pause, run history and logs, copy the wrapper to the project
- Writes never touch scenes the user has open: scene edits, new scenes and new prefabs make their own scene active while they build, and hand it back after
- `EditAsset` refuses imported assets (textures, models, audio), whose objects the importer rebuilds
- A string reference that is not an asset path fails with a hint to use `{"Object": ...}`
- `Static: true` sets every defined flag, the `RemoveMissingScripts` op skips objects owned by a source prefab
- Integer writes are range-checked against the field's size, a Hash128 must be 32 hex digits
- A failed property write is not applied (a new `[SerializeReference]` instance is, and the target's session rolls it back), appends grow the array instead of inserting past the end
- New GameObjects are created directly in the target scene, never parked in another open scene
- A failed target reports its own first error, not the run's
- Transition targets are matched by full state path, `ImporterExport` folders skip native-format files
- Op keys, `Components` entries, conditions, blend tree blocks and move/copy/remap pairs are checked, a misspelt key fails instead of being dropped
- A failed `CreateAsset` entry removes the folders it made, `-apply` is accepted (and ignored) by Import and Audit runs
- A scene listed but unloaded in the editor stays listed after a run, a rolled-back asset keeps its hide flags
- `DeleteAsset` ignores referencers inside any deleted folder, Int64 and UInt64 writes are range-checked too
- The wrapper ignores a heartbeat that names another project, the smoke test refuses leftovers unless `--clean`
- A run that logs an error of its own exits 1 even when its targets succeeded, e.g. an AssetList entry that does not exist
- A target is never reported failed after it reached disk: checks run before the save, errors during it are warnings
- Bare words in `--args` are refused, so `apply` cannot act as `-apply`
- `RemapScript` with the editor open refuses files loaded there, `EditImporter` folders skip native-format files
- Replacing a state's blend tree removes the old one from the controller, `RenameParameter` skips empty states
- A grown `[SerializeReference]` array no longer shares the last element's instance
- Root `SiblingIndex` is refused under undo, the queue survives malformed task files, a broken `.prefab` fails only its entry
- The wrapper only trusts `Unity`/`Unity.exe` processes and ignores long-dead idle heartbeats, macOS paths compare case-insensitively
- Targets in read-only packages (registry, git, tarball) are refused, a material inside a model is refused by `EditMaterial`, Unity's bookkeeping fields are refused as `Properties` keys
- `CreateAsset` checks every entry's ops before it creates anything, a typo refuses the whole spec
- Undo is recorded for a new object before anything else can fail, a negative component `Index` is refused
- `RemapReference` maps children by position among same-named siblings and components by position among their type, leaves `To` and the prefabs it nests alone (per pair), keeps a variant's base, contains a failed swap to its target
- `MoveAsset` and `DuplicateAsset` refuse a folder into itself and remove the folders they made when the move fails
- An export whose assets hold nothing of its kind exits 1 instead of 2, an audit without fixes removes the old `.fix.json` and writes none
- Switch values (`-apply=false`), unclosed quotes and trailing backslashes in `--args` are handled, the wrapper withdraws its task on Ctrl+C and never fails on unprintable asset names
- Smoke test checks that a dry run leaves the prefab as it was and that an export's properties write back unchanged
- Edit runs check every target's op names and keys (and importer platform blocks) before the first target is written
- `RemoveLayer` refuses a layer others sync to and shifts synced indices, Bool and Int parameter defaults are type-checked, `SetLayer` refuses a taken name
- Script ScriptableObjects are snapshotted as JSON, so a rollback never runs their `Awake`/`OnEnable`, a reverted controller is not left dirty
- `RemapReference` snapshots materials, ScriptableObjects, controllers and importers before writing, a failed check restores them
- A `MoveAsset` dry run follows chains the way `-apply` does, `DeleteAsset` keeps a target's references alive when that target is refused
- `RemoveMissingScripts` reports missing scripts added on a prefab instance instead of passing over them
- Malformed spec values (non-string paths, keywords, parents) fail their target or refuse the run instead of throwing, a prefab save that throws fails only its entry
- Animator edits fail on a non-numeric `Weight`, `Speed`, `ExitTime`, `Duration`, `Offset`, `CycleOffset`, `TimeScale` or `Threshold` instead of skipping it, `"Shader": null` is accepted again
- A `MoveAsset` dry run follows the contents of folders earlier moves would carry, `DeleteAsset` drops targets inside other targets
- `RemoveMissingScripts` leaves instance-added missing scripts with a warning, `RemapReference` warns about a dependency it cannot rewrite, the controller export skips dangling states
- Compiles on Unity 6.4 and later: missing references are detected through `objectReferenceEntityIdValue` there (the instance ID accessor is a compile error), the assembly scan's UAC0005 warning is suppressed with its reason
- Not yet compiled inside Unity 2022.3 or 6000.0-6000.3: written and checked against Unity's C# reference source for 2022.3 and 6000.3
