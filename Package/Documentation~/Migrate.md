# Migrate

Asset-level moves and project-wide reference changes, the repairs after a rename or a script change. Every Migrate run is a dry run until `-apply`. A dry run returns its plan, one `{Action, Path, Detail}` entry per file it would `copy`, `move`, `delete`, `rewrite` or `resave` (`Plan` in `--json`, `plan:` lines otherwise, at most 500 entries, then `PlanTruncated`, while `PlanTotals` and the first `plan:` line count them all). Migrate runs take `-maxarray=N` and `-maxstring=N` as [Edit runs](Edit.md) do, for the values a plan shows. A write that reaches the asset database or `Assets/` during a dry run anyway is refused, logged as `the dry run tried to <action> <path>`, and fails the run (exit 1). A path under `ProjectSettings/` is refused (exit 2), dry runs included.

## Runs

| RunName | Does |
| --- | --- |
| `MoveAsset` | moves or renames assets and folders, GUIDs kept, path strings in code flagged |
| `DuplicateAsset` | copies an asset or folder with new GUIDs |
| `DeleteAsset` | deletes only what no asset under `-scandir` and no project setting, Build Settings scene, Addressables entry or AssetBundle references (`-force` overrides), to the trash by default |
| `ResaveAsset` | reserializes assets: after an upgrade, before a diff. After a field rename use `RenameField` |
| `RemapReference` | repoints every reference from one asset to another, prefab instances included |
| `RemapScript` | repoints components and ScriptableObjects from one script GUID to another script |
| `RenameField` | renames a serialized field of a script and the scripts that inherit it, in assets and prefab overrides, values kept |
| `RenameSerializeReferenceType` | repoints `[SerializeReference]` data from an old type name to a compiled type, values kept |
| `RemoveMissingScripts` | removes Missing Script components from prefabs and scenes, and sub-objects with a missing script from `.asset` files |
| `RebindAnimation` | rewrites curve paths or property names in clips (`.anim`, and inside `.controller` and `.playable` files) after a GameObject, bone or animated field was renamed or moved |
| `RenameShaderProperty` | renames a saved shader property in `.mat` files, values kept |
| `UndoRun` | puts back every file an earlier writing run wrote, from its journal |

## Which one after a change

| What changed | Run |
| --- | --- |
| An asset or folder needs a new path | `MoveAsset`. References are by GUID and survive; `Resources.Load` strings and hard-coded paths do not, the run lists the scripts that mention them |
| A C# field was renamed | `RenameField -script=Assets/Scripts/X.cs -from=oldName -to=newName -apply` after the C# rename, before Unity saves the assets. It is the one way that carries prefab overrides over. `[FormerlySerializedAs("oldName")]` is for assets outside the project, see [ResaveAsset](#resaveasset). Clips that animate the field: `RebindAnimation -property=oldName -toproperty=newName -type=X -apply` |
| A `.meta` was lost or regenerated, components show Missing Script | `AuditMissingReference` lists the old GUIDs, `RemapScript -from=<old guid> -to=Assets/Scripts/X.cs -apply` |
| Missing Script, but the script file is there | see [Missing Script](#missing-script). Remove nothing |
| A class behind a `[SerializeReference]` field was renamed or moved | `AuditMissingReference` R5 lists the old type names, `RenameSerializeReferenceType -from="<assembly> <old type>" -to=<new type> -apply` |
| A class moved to another file or assembly | `RemapScript -from=Assets/Old/X.cs -to=Assets/New/X.cs -apply` (by path while the old file still exists, by GUID after) |
| A method that buttons or other `UnityEvent`s call was renamed | They keep the old `m_MethodName` and do nothing. `AuditMissingReference` R7 lists them, `EditScene` or `EditPrefab` sets the new name |
| Two materials, textures or ScriptableObjects should become one | `RemapReference -from=<old> -to=<new> -apply`, then `DeleteAsset <old> -apply` |
| A prefab is replaced by another | `RemapReference` swaps its instances through Unity's Replace Prefab Asset and repoints fields that reference it |
| Leftover Missing Script components | `RemoveMissingScripts` |
| A GameObject or bone under an Animator was renamed or moved, clips show "(Missing!)" | `RebindAnimation -from=Body/Arm -to=Body/ArmL -apply` |
| An animated field or property was renamed, its curves show "(Missing!)" | `RebindAnimation -property=speed -toproperty=moveSpeed -type=Mover -apply` |
| A shader renamed a property, materials fall back to the default | `RenameShaderProperty -from=_Color -to=_BaseColor -apply` |

## MoveAsset

```bash
python dotasset.py MoveAsset --args '-from=Assets/Old/Gun.prefab -to=Assets/Weapons/Gun.prefab -apply'
python dotasset.py MoveAsset --args '-spec="C:/temp/moves.json" -apply'
```

```json
{ "Moves": [ { "From": "Assets/Art/Old", "To": "Assets/Art/Characters" }, { "From": "Assets/A.mat", "To": "Assets/Materials/A.mat" } ] }
```

Missing parent folders are created, and removed again when the move fails. `To` must not exist, and a folder cannot move into itself. Moves run in spec order, each one sees the project as the previous one left it, so a chain (`A` to `B`, then `B` to `C`) works and a swap needs a temporary name. So does a rename that changes only the case (`Red.mat` to `RED.mat`): one move is refused (exit 1) with a reason that says so, since Unity takes both names for the same asset. Move it to `Red_tmp.mat` and then to `RED.mat` in one spec. Each move goes through `AssetDatabase.MoveAsset`, which keeps the GUID and the `.meta`. The run warns for every `.cs` under `Assets` that contains the old path, or, under a `Resources` folder, the old `Resources.Load` path.

UI Toolkit files (`.uxml`, `.uss`, `.tss`) can link to a file by its path alone, and such a link breaks when the file moves. `MoveAsset` cannot rewrite those links yet, so it fails the target instead (exit 1, in the dry run too), before it writes anything:

- Something that moves is linked by path: `Assets/UI/Base.uss links to it by path, line 12`. Links from `Assets` and every embedded or local package count: `url(...)`, `@import`, `src="..."` and `project:` links, written from the project root (`/Assets/...`) or relative to the file.
- A file that moves has a relative link that would break: `its relative link to Assets/UI/Icon.png would break, line 12`.

Files that link to each other with relative links move together, as one folder or as several pairs of one spec: only the state after the last move counts, and the run then imports those files again. A link that also holds `fileID`, `guid` and `type`, as UI Builder writes it, never stops a move: Unity goes by the GUID and at most warns about the old path at the next import. For any other link, change it to that form by hand first. Comments, `resource(...)`, links with another scheme (`unity-theme:`, `http:`) and links that are broken already are skipped. With `-atomic=false`, when one move of a pair is made and the other then fails, a W line names the link that broke.

Not seen: a relative path in a UXML attribute other than `src`, paths with CSS escapes (`\`), and a high resolution `@2x` image, which Unity finds by its name beside the normal one. Move those two together.

## DuplicateAsset

`-from`, `-to`, or `-spec` with `{"Copies": [{"From", "To"}]}`. The copy gets new GUIDs; references inside a copied folder still point at the originals. Missing parent folders are created and removed again when the copy fails. A folder cannot be copied into itself. A dry run counts the copies before it, so a later one can copy an earlier one's result, and two to one destination fail.

## DeleteAsset

```bash
python dotasset.py DeleteAsset "Assets/Old/Unused.mat,Assets/Old/Props" --args "-apply"
```

Several paths are separated by a comma. Paths joined by `;` or a space are read as one path, and nothing is there.

| Argument | Effect |
| --- | --- |
| `-scandir=<dirs>` | where to look for referencers, default `Assets` and every embedded or local package |
| `-force` | delete even when referenced |
| `-permanent` | delete outright instead of moving to the OS trash |
| `-spec=<file>` | `{"Assets": [...]}`, the fix spec of `AuditUnusedAsset`, in place of or beside AssetList |

`Assets`, `Packages` and a package root (`Packages/<name>`, which for a `file:` package is a source folder outside the project) are refused, in the dry run too and with `-force`: `Assets is the whole project, delete the folders inside it` (or `is a whole package`), exit 1.

A folder counts as referenced when something outside it uses something inside it. Assets deleted in the same run do not count as referencers of each other. The dry run lists every referencer. An `.asmdef` counts as referenced by every other `.asmdef` and `.asmref` that names it, by name or as `GUID:<guid>`. While another program holds a file under `-scandir` so that it cannot be read, nobody knows what that file uses, so every target is refused, `-force` overrides.

Wherever `-scandir` points, an asset the project names outside any asset is refused too: what project settings reference (the render pipeline and its global settings, preloaded assets, config objects such as Input System settings), enabled Build Settings scenes, Build Profiles and the scenes they list (Unity 6), Addressables entries and AssetBundle-tagged assets. The warning names the setting. An asset in a `Resources` or `StreamingAssets` folder is deleted with a warning: code may load it by name, which no reference shows.

Not seen: references from code (`Resources.Load`, `AssetDatabase.LoadAssetAtPath`, string paths), references from assets outside `-scandir`. Without `-scandir` the check reads `Assets` and every embedded or local package (the log line `indexing references under` names them), packages from the registry, git or a tarball are left out. A `-scandir` you give replaces that default, so name the packages too when you narrow it: `-scandir=Assets/Art,Packages/com.example.tools`. Narrow it only when you know nothing outside those folders uses the targets.

A scene open in the editor with unsaved changes, the prefab open in Prefab Mode with unsaved changes, an `.inputactions` file with unsaved changes in the Input Actions window, or any asset with unsaved changes in the editor (a material edited in the Inspector) is never deleted, also when it sits in a folder being deleted and with `-force`: the target fails with the reason. The same goes for an asset that such an open scene or Prefab Mode prefab uses, though no saved file references it yet: the reason names the scene or prefab. Save or discard the changes, then delete. `ResaveAsset` refuses such a target the same way and resaves the rest.

When another program holds the `.meta`, the target fails with `<asset>.meta is still there`, and `-atomic`, the default, brings the asset back.

## ResaveAsset

```bash
python dotasset.py ResaveAsset --args "-dependson=Assets/Scripts/Inventory.cs -apply"
python dotasset.py ResaveAsset "Assets/Prefabs" --args "-type=GameObject -apply"
```

| Argument | Effect |
| --- | --- |
| AssetList | these assets, folders expanded |
| `-dependson=<paths>` | every asset under `-scandir` that directly uses one of these (a script, a material) |
| `-scandir=<dirs>` | alone: every asset under it. With `-dependson`: where to look |
| `-type=<type>` | keep only assets whose main object is this type |
| `-metaonly` | rewrite only the `.meta` files |

Uses `AssetDatabase.ForceReserializeAssets`. Scripts and folders are skipped.

A controller with a behaviour whose script is missing is resaved with a warning: the save drops the link to it, see [EditAnimatorController](Edit.md#editanimatorcontroller). `RebindAnimation` and `RemapReference` warn the same way when they save such a controller.

After a field rename use `RenameField`, not `[FormerlySerializedAs]` and a resave. The resave writes the new name only where the component itself is saved. An override in a prefab variant, on a nested instance or in a scene keeps the old name, and once the attribute is gone Unity ignores it and the value falls back to the prefab's, without an error. With `-dependson=<script>` the run warns, in the dry run too, for each prefab and scene under `-scandir` that overrides a field the script's class no longer has, and `RenameField` carries those overrides over. The exit code stays 0. Only top-level fields are looked at, and only components of that script, not of its subclasses. The attribute is for assets you cannot rewrite, those outside the project: keep it in the class as long as they exist.

A prefab with a Missing Script fails its target, in the dry run too: Unity does not save it, also when the script is inherited from a base or nested prefab, which the reason then names. Run `RemapScript` or `RemoveMissingScripts` first, or fix the script when the reason says that its file is there. Scenes with one are saved, and `-metaonly` does not write the prefab, so neither fails. Any other asset fails when Unity logs an error that names it and writes nothing.

A prefab that holds `[SerializeReference]` data of a type no compiled class has, on its own objects or inside a generic argument, fails its target too, in the dry run as well: Unity would replace that data with null in the file. Run `RenameSerializeReferenceType` first. An override in a prefab variant or a nested instance, a scene and a ScriptableObject keep such data through a resave, so they are resaved with a warning. For a scene the warning goes by its text, and a type covered by `[MovedFrom]` is named as well.

The run ends with `resaved N asset(s)`. A file whose bytes and `.meta` are what they were (Unity 6000.7 does not write one that would not change) counts as `unchanged` instead: `resaved 0 asset(s), 1 unchanged`.

## RemapReference

```bash
python dotasset.py RemapReference --args '-from=Assets/Materials/Old.mat -to=Assets/Materials/New.mat'
python dotasset.py RemapReference --args '-spec="C:/temp/remap.json" -apply'
```

```json
{ "Pairs": [ { "From": "Assets/Textures/Rock_old.png", "To": "Assets/Textures/Rock.png" } ] }
```

| Argument | Effect |
| --- | --- |
| `-from`, `-to` or `-spec` | the pairs |
| `-scandir=<dirs>` | where to look for referencers, default `Assets` |
| `-keepinstances` | prefab to prefab: leave instances of the old prefab alone |

- Candidates are the assets under `-scandir` that directly depend on a `From` asset. A file there that another program holds so that it cannot be read fails as a target of its own, in the dry run too: nobody knows whether it uses `From`.
- Every object reference in every object of a candidate is checked: prefabs (loaded in isolation), scenes (undo-recorded when open in the editor), materials, ScriptableObjects, controllers, and model importers (remapped materials).
- Sub-assets map by name and type: `Hero_old.fbx`'s mesh `Body` goes to `Hero.fbx`'s mesh `Body`. Children and components of a prefab map by hierarchy path. A reference to a sub-object with no counterpart fails that candidate, nothing in it changes.
- Inside prefab instances only overridden values are rewritten. Inherited values change when the source prefab, a candidate of its own, is fixed.
- Prefab to prefab: outermost instances of `From` are swapped with `PrefabUtility.ReplacePrefabAssetOfPrefabInstance`, which carries overrides across by name. Instances nested inside other instances are reported, swap them in that prefab.
- A prefab variant whose base is `From` keeps its base: the run warns and changes only the variant's references.
- A material variant whose parent is `From` keeps its parent: the run warns, and the variant still blocks `DeleteAsset`. `EditMaterial` with `Parent` changes it, its dry run shows the values that change with it.
- `To` itself, and the prefabs and models `To` nests or is a variant of, are left pointing at `From` with a warning: repointing them would nest `To` inside itself. Other assets `To` references are remapped, a cycle of plain field references is fine. With several pairs this is decided per pair.
- Children map by name and position among same-named siblings, components by type and position among that type.
- `From` and `To` must be the same kind of asset.
- A file a scripted importer makes from text (`.uss`, `.uxml`, `.shadergraph`, `.shadersubgraph`, `.vfx`) that uses `From` fails its target, in the dry run too: DotAsset cannot save changes to it yet. Change it by hand first, or leave it out with `-scandir`.

## RenameField

```bash
python dotasset.py RenameField --args '-script=Assets/Scripts/Enemy.cs -from=hp -to=health -apply'
```

| Argument | Effect |
| --- | --- |
| `-script` | the script whose field was renamed, by path or GUID |
| `-from` | the old serialized name |
| `-to` | the new name. For both, an auto-property (`[field: SerializeField] public float Max { get; private set; }`) goes by the name Unity saves, `<Max>k__BackingField` |
| `-scandir=<dirs>` | default `Assets` |

Rename the field in C# first, then run this before Unity saves the assets: Unity drops keys the class no longer has on the next save. It is refused while the class still has a field named `-from`, and warns when it has none named `-to`.

Every script whose class inherits the field from the class that declares it is renamed too, and logged: subclasses, the base class, and siblings of the given script. It is refused when one of those classes declares its own field named `-from`, or sits in a DLL (all classes in a DLL share one GUID). Without a compiled class, as when the script does not compile, only the given script is renamed and the run warns.

Rewrites the top-level key in every MonoBehaviour and ScriptableObject document that uses one of those scripts, and the `propertyPath` of prefab overrides that target one of its components, through variants, nested prefabs and scenes (`hp`, `hp.x` and `hp.Array.data[0]` alike). Overrides of other components with a field of the same name are left alone. An object that already has a `-to` key fails its file, so does a file loaded in the editor, as for `RemapScript`. Top-level fields only: a field inside a `[Serializable]` class, `[SerializeReference]` data and animation curves that name the field are not followed. Needs Asset Serialization Mode = Force Text.

Each `.cs` file under `-scandir` that holds the old name as a string (`FindProperty("hp")` in a custom inspector) gets a warning, in the dry run too. Change it by hand.

## RenameSerializeReferenceType

```bash
python dotasset.py RenameSerializeReferenceType --args '-from="Assembly-CSharp Game.OldEffect" -to=Game.Effects.Burn -apply'
```

| Argument | Effect |
| --- | --- |
| `-from` | the old type as `<assembly> <namespace>.<class>`, the form `AuditMissingReference` R5 and exports use. Without the assembly, any assembly matches. A nested class is `Outer/Inner` |
| `-to` | the compiled type the data should load as: a `[Serializable]` class, not abstract, generic or a `UnityEngine.Object` |
| `-scandir=<dirs>` | default `Assets` |

Rewrites the type name in every YAML asset and reimports the changed files: in `type: {class: ..., ns: ..., asm: ...}`, in the overrides of prefab variants, nested prefabs and scene instances (the value of `managedReferences[<id>]`), and in the arguments of a generic type (``Box`1[[Game.OldEffect, Assembly-CSharp]]``). Other text that reads the same, such as a string field, is left alone. A renamed generic class itself is not covered. Field values survive when the new class has fields of the same names.

Unity keeps the data of a type it cannot load in a ScriptableObject, a scene and an override, also through a resave, so this works long after the rename. A resave deletes a prefab's own data of such a type, `ResaveAsset` refuses that prefab until the rename is done. `[MovedFrom]` on the new class is the alternative that leaves the files alone. Files loaded in the editor fail their target, as for `RemapScript`. Needs Asset Serialization Mode = Force Text.

## RemapScript

```bash
python dotasset.py RemapScript --args '-from=4f2c9a1e0b8d4c7e9f3a2b1c0d9e8f7a -to=Assets/Scripts/Inventory.cs -apply'
```

| Argument | Effect |
| --- | --- |
| `-from` | the old script's GUID (32 hex digits), or its path while it still exists |
| `-to` | the script that should be used; its class must compile and match the file name |
| `-scandir=<dirs>` | default `Assets` |
| `-fromfileid` | the old reference's fileID, default `11500000` (a `.cs` script). Scripts inside a DLL use another fileID |

Rewrites `m_Script: {fileID: ..., guid: <old>, type: 3}` in every YAML asset (`.prefab`, `.unity`, `.asset`, `.controller`, ...) and reimports the changed files. Needs Asset Serialization Mode = Force Text. Field values survive when the new class has fields of the same names. A file that is loaded in the editor or in a `--serve` host (an open scene, a prefab in Prefab Mode, an asset with unsaved changes) fails its target, in the dry run too: the loaded copy would write the old GUID back on its next save. In a host only `--open-scene` leaves a scene open, a run closes the scenes it opens: open another one with `--open-scene`, or `--quit` the host, then run it again.

A button call (`UnityEvent`) keeps the old class name in `m_TargetAssemblyTypeName`. It still works, Unity goes by the target object, and `EditScene` or `EditPrefab` can `Set` that field.

## RebindAnimation

```bash
python dotasset.py RebindAnimation --args '-from=Body/Arm -to=Body/ArmL -scandir=Assets/Animations -apply'
python dotasset.py RebindAnimation --args '-property=speed -toproperty=moveSpeed -type=Mover -apply'
```

| Argument | Effect |
| --- | --- |
| `-from` | the old path, relative to the Animator, as the Animation window shows it |
| `-to` | the new path |
| `-property` | the old property name, as the curve saves it (`speed`, `m_Color`, `material._Color`) |
| `-toproperty` | the new property name |
| `-type=<types>` | needed with `-property`: the component whose property was renamed, by class name or full name. A list for several (`MeshRenderer,SkinnedMeshRenderer`). A name no type has gives a warning |
| `-scandir=<dirs>` | default `Assets`. An AssetList of clip files or folders replaces the scan |

Curves on `-from` and everything beneath it move: `Body/Arm` -> `Body/ArmL` also rewrites `Body/Arm/Hand`. A property rename takes its parts along: `m_Color` -> `m_Tint` also rewrites `m_Color.r`, but not `m_ColorTemperature`, and only on the components `-type` names, so a SpriteRenderer's `m_Color` stays when `-type=Light`. Both pairs in one run do both. Float and object reference curves (sprite swaps) both change, keys and tangents unchanged. A clip that already animates the same property at the new path or name fails its target instead of overwriting it.

Clips are read from `.anim` files and from inside `.controller` and `.playable` (Timeline) files, where they are sub-assets. Each file is one target, all its clips saved together. Clips inside model files are read-only and skipped, extract them to `.anim` first. The dry run plans one change per old path, and one per renamed property and type, with the curve count, plus `Clip` for a clip inside a controller or timeline. `AssetExport` on a clip shows the paths and names under `m_FloatCurves`, `m_PPtrCurves` and `m_EditorCurves`.

## RenameShaderProperty

```bash
python dotasset.py RenameShaderProperty --args '-from=_Color -to=_BaseColor -shader=Custom/Toon -apply'
```

| Argument | Effect |
| --- | --- |
| `-from` | the old property name, as the material saved it |
| `-to` | the new property name |
| `-shader=<name>` | only materials using this shader (exact name, `Universal Render Pipeline/Lit`) |
| `-overwrite` | replace a value the material already saves under `-to` |
| `-scandir=<dirs>` | default `Assets`. An AssetList of materials or folders replaces the scan |

Renames the entry in `m_SavedProperties` (textures with their scale and offset, floats, ints, colors), so the value and its type stay. A material that already saves `-to` fails its target unless `-overwrite`, and always when the two are of different types. A warning names materials whose shader does not declare `-to`. Only `.mat` files are written. After the run, scripts under `Assets` that mention `"<from>"` and clips that animate `material.<from>` are listed, change those by hand. `MaterialExport` shows the saved names.

## UndoRun

```bash
python dotasset.py UndoRun --args "-run=20261031-101500-123"
python dotasset.py UndoRun --args "-run=last -apply"
```

Every writing run keeps the files it touches, as they were before it, in `Library/DotAsset/Journal/<id>`. The run prints `out: .../Journal/<id>/journal.json` and logs `undo with: UndoRun --args "-run=<id> -apply"`. A failed run whose saves all failed before they reached disk keeps no journal, logs `nothing was written, no journal kept`, and offers no undo. The id is the run's start time in UTC, the order comes from a sequence number in each journal, so a clock change never reorders runs. The newest 200 journals are kept, an UndoRun's own journal among them. While the journal folder is larger than 2 GB the oldest go sooner, never the newest 30. The journal of an interrupted run, or of an `-atomic` rollback that could not put every file back, is kept past that until it is undone. `-run=last` takes the newest run, and is refused when that run is an undo (a retry would redo the run) or was started by another caller. After an undo the refusal names the newest run that still stands (the same caller's with `--caller`), so going back one more step is `-run=<that id>`. Callers name themselves with the wrapper's `--caller` or `DOTASSET_CALLER`, which the journal keeps. Without a caller on either side `-run=last` takes the newest run, as for one caller working alone. To redo a run, undo its undo by id.

- Files the run wrote come back with their old content and `.meta`, files it created are deleted, moved files return to their old path with their GUID, deleted files come back.
- A scene `CreateAsset` added to the Build Settings (`AddToBuild`) leaves the scene list again. Refused when the list changed after the run, including another active build profile on Unity 6. The dry run lists it as `remove from build`.
- Refused as a whole, nothing restored, when any of those paths changed after the run (an edit by hand, a later run), is a scene open in the editor or the prefab in Prefab Mode, or has unsaved changes in the editor. A path already as it was before the run (put back by an undo that stopped partway, or a created file that is gone again) is not a change, and may be open.
- Refused as a whole too, in the dry run and with exit 1, when the undo would break something else: it would delete an asset that others use by now (found as `DeleteAsset` finds them), or bring back a reference to an asset deleted since. W lines name each user and each GUID. Files the same undo deletes or restores do not count, nor does an Addressables entry of the folder it is in, nor a reference no asset had right after the run, so a `RemoveMissingScripts` can be taken back. `-force` goes on and keeps the W lines. The undo of an interrupted run or of an unfinished rollback only warns. `-force` does not override the refusal of a path that changed.
- Only the undo of a run that created assets searches the project, about half a second with 2,000 assets.
- Undoing a `RenameField` does not check whether the C# class still has the old name: rename it back in the script too, or the values are read as defaults.
- A journal with an entry that is not a path under `Assets/` or `Packages/`, a settings file `EditProjectSettings` wrote or a Build Settings entry is refused as a whole: `not a project asset path, the journal was changed by something else`.
- A `.uxml`, `.uss` or `.tss` file with a link to a restored file is imported again, its bytes untouched: Unity does not always do that by itself, after a move for one, and the file would stay without its icon or style. The log names each one.
- A run is undone once. The dry run lists each path as `rewrite`, `restore` (absent now) or `delete` (created by the run).
- The undo writes a journal of its own.
- When other callers share the project, set `--caller` (or `DOTASSET_CALLER`) on every call, so `-run=last` refuses their runs. A caller that sets none cannot be told apart from another that sets none, so the run's id stays the safe choice.
- A run that changed the Build Settings scene list, even as a side effect (a `MoveAsset` or `DeleteAsset` of a listed scene), journals the whole list as it was. The undo puts it back after the files, and is refused when the list changed after the run. The dry run lists it as `restore Build Settings scene list`. A run that left the list as it was keeps no copy, so a later list change never blocks its undo.
- On Unity 6, a custom build profile keeps its own scene list, which the journal neither checks nor restores. Check those profiles by hand after undoing a move or delete of a scene they list.
- A run that stopped before it finished (Unity crashed or was killed) still has its journal: each path is logged to `journal.log` as it is kept, and the next editor start, `--serve` host start or run (an export too) turns that into `journal.json` marked `"Interrupted": true`, with each path's state at that moment. An edit after that refuses the undo as usual. Undo it as any other run, a W line says it stopped before it finished: edits made outside Unity before the next start, and how far the last path it logged was written, are not checked.

Every Migrate run applies the same restore at the end of the run when a target failed: all or nothing across targets instead of per target. `-atomic=false` turns it off and keeps the targets that worked. An `UndoRun -atomic=false` that stops partway keeps the paths it already put back, and running it again restores the rest. Edit and Import runs restore the same way only with `-atomic`.

A scene open in the editor, or the prefab in Prefab Mode, is no obstacle as long as the run did not write its file. One the run did write cannot be put back while it is open, Unity would write its loaded copy back:

- A run that only rewrote files (`RemapReference`, `RemoveMissingScripts`, `ResaveAsset`) puts every other file back.
- A run that also created, moved or deleted something puts nothing back, half a move would leave two files with one GUID.

A read-only file the run wrote is treated the same way. Otherwise the restore stops at the first path it cannot write. In each of these cases the run keeps its journal, and W lines name each path that is not back, the reason, and the `UndoRun` command. Close the scene (or open another one with `--open-scene`) or Prefab Mode, then run that command, it puts back the rest.

## Missing Script

Unity shows a component as Missing Script in two cases. The exports, `AuditMissingReference` R2 and the reason of a run that fails tell them apart.

**No asset has the GUID of the script.** The `.cs` was deleted, or its `.meta` was lost. Use `RemapScript` with the GUID from the audit, or `RemoveMissingScripts`.

**The script file is there, but Unity knows no usable class in it.** The values are still in the asset, so `RemoveMissingScripts` leaves these components. An export has the path as `Script` beside `"Missing": true` and warns once per script. The text names the cause:

- The scripts do not compile. Fix the error it names.
- The file has no class of its own name, or the class is no `MonoBehaviour` (`ScriptableObject` for an asset). Rename or fix the class.
- Unity does not know the class although the file has it. Either an `#if` or the platforms of the `.asmdef` leave it out of the editor, or the `Library` folder does not fit the sources, as after a project was copied with an old `Library`. Then Unity has to import the scripts again. No run does that, and `--refresh always` does not either, because the files did not change. In an open editor, select the script folders in the Project window and choose Reimport. Without a window, close Unity with `--quit`, delete everything in `Library` except `Library/DotAsset` (it holds the journals for `UndoRun`), and run again. The next start imports the whole project and takes longer.

## RemoveMissingScripts

```bash
python dotasset.py RemoveMissingScripts "Assets/Prefabs" --args "-apply"
python dotasset.py RemoveMissingScripts --args '-spec="Library/DotAsset/Audit/AuditMissingReference_20261023-201500.fix.json" -apply'
```

Give at least one of AssetList, `-scandir`, or `-spec` with `{"Files": [...]}` (the fix spec `AuditMissingReference` writes); with none the run is refused rather than sweeping the whole project. An empty `Files` list does nothing. Missing scripts on objects inside a prefab instance are left alone and reported: those inherited from the source prefab with the source path to clean, those added as overrides on the instance (every component a variant adds is one) with a warning to remove them in the Inspector, unpack the instance, or `RemapScript` the GUID.

A GameObject that has a script whose file is [still there](#missing-script) is left as it is, with a warning that names the cause, together with any other missing script on it. The rest of a scene is cleaned. A prefab with such a GameObject stays as it is as a whole, because Unity saves no prefab that keeps a missing script. The run still exits 0, and its count leaves these out.

An `.asset` file loses the sub-objects whose script is missing, for example the overrides of a removed package in a volume profile. References to them inside the file become empty. The file stays as it is, with a warning, in three cases:

- Its main object is the one with the missing script. Use `RemapScript` with the GUID.
- The script of one of them is still in the project, but Unity finds no class for it. Fix the script, the data is intact.
- Unity is 2022.3, which has no call for this. It needs Unity 6.

## Exit codes

| Code | Meaning |
| --- | --- |
| 0 | done, or the dry run found nothing wrong |
| 1 | at least one target failed. Every file the run wrote is put back (when that cannot finish, the journal is kept and the `UndoRun` command that finishes it is printed), or with `-atomic=false` only the failed targets are left as they were |
| 2 | bad arguments or spec |

The wrapper can also return 4, unknown: it lost track of a run that could still write. See [AI-Guide.md](AI-Guide.md#reading-results).
