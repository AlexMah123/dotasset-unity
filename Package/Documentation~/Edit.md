# Edit

Changes existing assets to match an intent. Creating is [Import](Import.md), moves and project-wide reference changes are [Migrate](Migrate.md).

## Runs

| RunName | Edits | All or nothing per |
| --- | --- | --- |
| `EditPrefab` | GameObjects, components, properties, nested instances of prefabs | prefab |
| `EditScene` | the same in scenes | scene |
| `EditAsset` | serialized properties of ScriptableObjects and other asset objects | object |
| `EditProjectSettings` | the settings files under `ProjectSettings/`: name, bundle id, physics, quality, input | file |
| `EditMaterial` | shader properties, textures, keywords, render queue, shader, variant parent | material |
| `EditImporter` | texture import settings (typed), any importer field (raw), then reimport | asset |
| `EditAnimatorController` | parameters, layers, sub-state machines, states, blend trees, transitions | controller |
| `EditAnimationClip` | float and object reference curves, keys, events, clip settings, frame rate | clip |

```bash
python dotasset.py EditPrefab --args '-spec="C:/temp/player.json"'           # dry run: every op runs, nothing is saved
python dotasset.py EditPrefab --args '-spec="C:/temp/player.json" -apply'    # write
```

Every property written is read back once Unity has applied it. When a value is not what the spec wrote, because `OnValidate`, a setter or a range check changed it, the target fails with both values and nothing of it is saved. Write a value the object keeps, or fix the `OnValidate`. A target also fails, and is not written, when another program holds its file and the journal cannot copy it.

A target whose values are already what the spec says is not saved: `EditPrefab`, `EditScene` and `EditAsset` log "the values are already there, not saved", so rerunning a spec that only sets values leaves the files and their modification times alone. Ops that add are not repeatable: a second `AddGameObject`, `AddPrefabInstance`, `AddComponent` (where Unity allows two), `AddTransition` or `ArrayOps` `Append` / `Insert` adds another one, and `AddParameter`, `AddLayer`, `AddStateMachine` and `AddState` fail because it exists. After a lost result, export before you rerun.

Every Edit run takes `-spec=<path>`, `-apply` and `-atomic` (when one target fails, put back every file the run wrote). The spec is `{"Targets": [ ... ]}`. Unknown keys in a target are refused (exit 2) before anything runs.

A spec value of the wrong type fails its target and names the key, e.g. `Active: "0" is not true or false`. It never falls back to the default. A true/false key takes `true` or `false` (also `"true"`, `"false"` and a number, 0 for false). A whole-number key such as `SiblingIndex`, `Index` or `RenderQueue` takes a whole number, also as a string (`3` or `"3"`, not `2.5` or `"last"`). A key that takes an object or a list (`Properties`, `Components`, `ArrayOps`, `Conditions`) refuses another shape, e.g. `Properties: ["_Color", "#FF0000"] is not an object`, and a `Position` takes two numbers. For these keys, one left out or set to `null` counts as not given. A reference key (`Motion`, `AvatarMask`, a material's `Parent`, an object curve `Value`) takes `null` as clear, and other keys may refuse `null`, such as `Legacy` or a texture's `FilterMode` and `PixelsPerUnit`. `Legacy`, the true/false clip `Settings` and an event's `Int` take only the JSON type, not a string. A text key such as `NewName` takes any value as text. `CreateAsset` checks its values the same way.

A number property written through `Properties` (a float or integer field, a material float) also takes `true` or `false`, saved as 1 or 0, so a toggle can be written either way.

A dry run executes everything a real run does and checks it just as hard; it only skips the save and then drops the changes. It works on both routes, including a scene open in the editor (the changes are reverted through undo). The framework also guards the dry run itself: a save, create, move, delete or file rewrite under `Assets/` or `Packages/` that slips through is refused, logged as `the dry run tried to <action> <path>`, and fails the run (exit 1).

A dry run also returns its plan: `Plan` in the `--json` result and `plan:` lines in the wrapper's output. A value change is `{Target, Object, Property, Before, After}`, where `Property` is the serialized property path. `Before` and `After` are shortened (20 array items, 200 characters, 4 levels), the comparison is not: when the two would look the same, the entry names the first value inside that differs, such as `items.Array.data[24]`, and a long string is shown from shortly before the difference (`[from character 280]...`). A file the run would write is `{Action, Path, Detail}`. A structural op is listed too, in the order the ops run: every `EditPrefab` and `EditScene` op but `Set` as `{Action: "op", Path, Detail}` with the line the run logs (`deleted Crate/Mesh`, `removed BoxCollider from Crate`). `EditAnimatorController` lists as `op` what it adds, removes or renames (`added state Base Layer/Ajar`, `renamed parameter Open to IsOpen, 1 use(s) updated`), and as value changes what it sets, under the op's key names: `Object` is the parameter, the layer, the state (`Base Layer/Locomotion/Run`), the state machine (`Property` `DefaultState`) or the transition (`Base Layer/Closed -> Opened`, with ` [1]` when `Index` picked it), a blend tree is the `Motion` value as its block, and a value that is already there is not listed. `EditMaterial` lists `write <file>` and then each value that changes, under the names `MaterialExport` prints (`_BaseColor`, `Keywords`, `RenderQueue`); a material nothing changes in plans nothing. The plan holds at most 500 entries, past that `PlanTruncated` is true. `-maxarray=N` and `-maxstring=N` set how many items and characters `Before` and `After` show, for every Edit run, what is written stays whole. When the plan cut something, `PlanNote` says so and the wrapper prints it as the last `plan:` line. `PlanTotals` (`{Changes, Files, Targets}`) always counts every entry, an op as a change, and the wrapper prints it as the first `plan:` line, so read that line for the size of the run and the entries as examples.

A scene open in the editor is edited in place on one undo group and saved. Some of what a run adds is completed by Unity on a later frame (a new Light gets its baking state), which marks the scene changed again; the editor queue saves it again before it reports the run, so the scene is left clean and the next edit is not refused. If someone edits the scene in that short wait, their changes are left unsaved and the run reports it with a warning. If Unity reloads scripts in that wait, the run still reports its own result, with a warning to check the scene. `--open-scene` opens a scene for this without anyone at the machine.

Failure: `<RunName> failed for <target>. Reason: <first error>`. Nothing of that target is saved, the other targets still run. Errors Unity itself logs while a target is written (a component that refuses to be removed, a script exception in `OnValidate`) also fail the target. So does a save that did not reach the disk, because another program holds the file or because Unity skipped it: the target fails, the object is put back, and the file stays as it was.

A target the open editor holds unsaved changes for (a material, controller or prefab edited in the Inspector before Save Project) is refused, dry runs included: saving it would write the user's changes out along with the run's. The file stays as it was and the changes stay in the editor; save or discard them, then run again.

A path under `ProjectSettings/` is refused (exit 2) by every Edit, Migrate and Import run but [`EditProjectSettings`](#editprojectsettings), dry runs included: Unity keeps those files in memory and writes them later, with no journal for `UndoRun`. Exports and audits still read them.

Targets in a package installed from the registry, git or a tarball are refused, Unity restores those packages. Embedded and local packages can be edited. Unity's bookkeeping fields (`m_GameObject`, `m_Children`, `m_Father`, `m_Component`, `m_PrefabInstance`, `m_Script` and the like) are refused as `Properties` keys, the hierarchy ops change structure.

## EditPrefab

```json
{
  "Targets": [
    {
      "AssetPath": "Assets/Prefabs/Player.prefab",
      "Ops": [
        { "Op": "AddGameObject", "Parent": "Player", "Name": "Hand.R", "Components": ["BoxCollider"] },
        { "Op": "Set", "Path": "Player/Hand.R", "Component": "Transform", "Properties": { "m_LocalPosition": [0.4, 1.2, 0] } },
        { "Op": "AddPrefabInstance", "Parent": "Player/Hand.R", "Prefab": "Assets/Prefabs/Gun.prefab", "Name": "Gun" },
        { "Op": "Set", "Path": "Player", "Component": "PlayerController",
          "Properties": { "speed": 7, "weapon": { "Object": "Player/Hand.R/Gun", "Component": "Gun" } } },
        { "Op": "Duplicate", "Path": "Player/Hand.R", "Name": "Hand.L", "Position": [-0.4, 1.2, 0] },
        { "Op": "RemoveComponent", "Path": "Player", "Type": "LegacyInput" }
      ]
    }
  ]
}
```

The prefab loads into an isolated preview scene (`PrefabUtility.LoadPrefabContents`), the ops run in order, and `SaveAsPrefabAsset` writes it only if every op succeeded. Refused: models (`.fbx`, use `EditImporter` or a variant) and a prefab open in Prefab Mode or edited in the Inspector with unsaved changes.

## EditScene

Same spec and ops, `AssetPath` a `.unity`.

- Not loaded: opens next to the user's scenes (headless: on its own) and closes again without saving unless the run writes.
- Loaded in the editor: edited in place. Every change records undo on one group, so a failed or dry run reverts it, and an applied run is a single Ctrl+Z named `DotAsset: EditScene`.
- Loaded in the editor with a missing script, or `[SerializeReference]` data of a missing type: Unity's undo does not bring their saved values back. So the ops run on a copy of the scene file out of sight, a dry run there alone and `-apply` there first. A run that fails there, or finds the file held by another program, leaves the open scene untouched. The plan, the log and the refusals are the same. A Ctrl+Z after an applied run is Unity's own undo and can lose such values.
- Loaded with unsaved changes: refused, save or discard them first.

A missing `Parent` in `AddGameObject` / `AddPrefabInstance` / `Reparent` means a scene root.

No run sets or shows a scene's fog, ambient light or skybox (Unity's `RenderSettings`), a run for them is planned. Until then use `unity command script eval` with the scene open (`dotasset.py --open-scene <scene>`), or a run of your own. The journal does not see what eval writes, so commit first:

```bash
unity command script eval --code 'UnityEngine.RenderSettings.fog = true; var s = UnityEngine.SceneManagement.SceneManager.GetActiveScene(); UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(s); UnityEditor.SceneManagement.EditorSceneManager.SaveScene(s); return s.path;'
```

The diff of a saved scene with a canvas can show more than the plan. Unity computes the RectTransform of a root canvas from the screen, and writes zeros for its scale, anchors, size and pivot when it saves the scene. It sets them again when it loads the scene. A second save changes nothing more.

## Hierarchy ops

Shared by `EditPrefab`, `EditScene` and `CreateAsset`. `Path` and `Parent` are [GameObject paths](Export.md#paths). The first failing op stops the target. Every op, `Components` entry, condition and blend tree child is checked against the keys listed here. An unknown op, op key or `Components` key refuses the whole run (exit 2) before any target is touched. An unknown key in a condition or blend tree child fails that target (exit 1). A key that should hold a number but holds something else fails its op, it is never skipped.

| Op | Keys | Does |
| --- | --- | --- |
| `AddGameObject` | `Parent`, `Name`, `Components`, `RectTransform`, `SiblingIndex`, `Position`, `Rotation`, `Scale`, `Active`, `Tag`, `Layer`, `Static` | new GameObject. `Components` lists type names or `{Type, Properties}`. Under a RectTransform parent it gets a RectTransform |
| `AddPrefabInstance` | `Parent`, `Prefab`, `Name`, `SiblingIndex`, `Position`, `Rotation`, `Scale`, `Active`, `Tag`, `Layer`, `Static` | nested prefab instance, linked to its source |
| `Duplicate` | `Path`, `Parent`, `Name`, `SiblingIndex`, `Position`, `Rotation`, `Scale`, `Active` | copy with everything below, see [Duplicate and placement](#duplicate-and-placement) |
| `Delete` | `Path` | removes the GameObject and its children. Refused for the prefab root and for objects inside a prefab instance |
| `Rename` | `Path`, `NewName` | |
| `Reparent` | `Path`, `Parent`, `SiblingIndex`, `WorldPositionStays` (default false) | `SiblingIndex` on a scene root is refused in a scene open in the editor, undo cannot restore root order |
| `SetGameObject` | `Path`, `Active`, `Tag`, `Layer` (name or 0-31), `Static` (`true`, `false`, or `["BatchingStatic", ...]`) | tags and layers must exist |
| `AddComponent` | `Path`, `Type`, `Properties` | refused when Unity refuses (DisallowMultipleComponent, a script that does not compile) |
| `RemoveComponent` | `Path`, `Type`, `Index` | refused while another component `[RequireComponent]`s it |
| `Set` | `Path`, `Component` (omit for the GameObject itself), `Index`, `Properties`, `ArrayOps` | writes properties. On a prefab instance this creates overrides |
| `RevertOverrides` | `Path`, `Component`, `Index` | reverts one object's overrides, or with no `Component` every override of the outermost instance at `Path` |
| `UnpackPrefab` | `Path`, `Completely` (default false) | unpacks an outermost instance root |
| `RemoveMissingScripts` | `Path` (default every root), `Recursive` (default true) | A GameObject with a script whose file is [still there](Migrate.md#missing-script) is left as it is, with a warning. In a prefab the op fails then, because Unity saves no prefab that keeps one |

`Properties` also takes the names Unity 2022.3 gave some fields Unity 6 renamed: `m_audioClip` of an AudioSource writes `m_Resource`, `m_LinearDrag` and `m_AngularDrag` of a Rigidbody2D write `m_LinearDamping` and `m_AngularDamping`. The plan shows the new name.

A TextMeshPro text added by a spec gets the default font of `TMP Settings`, as with Add Component in the editor, on an inactive object too. Without `TMP Settings` in the project it stays empty. For another font set it with the text, for example `"m_fontAsset": "Assets/Fonts/Title SDF.asset"`.

`Type` and `Component` take a short type name (`Rigidbody`), a full name (`UnityEngine.Rigidbody`), a base type when only one component fits (`Collider`), or a script path (`Assets/Scripts/Gun.cs`).

### Duplicate and placement

`Position`, `Rotation` and `Scale` place what `AddGameObject`, `AddPrefabInstance` and `Duplicate` add. They are local, as in the Inspector: `[x, y, z]`, `Rotation` in Euler degrees. `Position` is refused on a RectTransform and under one, place it with `Set` and `m_AnchoredPosition`.

`Duplicate` works like Ctrl+D: nested prefabs stay linked, overrides stay, references inside the copy point into the copy and references to the outside keep their target. Without `Parent` the copy has the original's parent (`"Parent": ""` puts it at the root of a scene), and without `SiblingIndex` it comes right after the original (the roots of a scene open in the editor keep the order Unity gives them). Without `Name` it gets Unity's numbering (`Orc (1)`), the log line names the path. A copy made inside a prefab instance is an added object there. The prefab root cannot be duplicated, and `Parent` cannot be inside the original.

```json
{ "Targets": [ { "AssetPath": "Assets/Prefabs/Crate.prefab", "Ops": [
  { "Op": "AddGameObject", "Parent": "Crate", "Name": "Lid", "Components": ["BoxCollider"], "Position": [0, 1, 0] },
  { "Op": "Duplicate", "Path": "Crate/Lid", "Name": "Lid2", "Position": [2, 1, 0], "Rotation": [0, 90, 0] }
] } ] }
```

### Properties

`{"<property path>": <value>}` in the [value format](Export.md#value-format). The keys are SerializedProperty paths, exactly as exports print them:

- script fields by field name: `speed`, `loadout.primary`, `waypoints[2]` (also `waypoints.Array.data[2]`)
- built-in components by their serialized names: `m_Mass`, `m_LocalPosition`, `m_Materials`. A key without `m_` is retried with it, so `mass` finds `m_Mass`
- the GameObject itself (no `Component`): `m_IsActive`, `m_Layer`, `m_TagString`, `m_StaticEditorFlags`, though `SetGameObject` is simpler
- nested structs by a dotted path, such as a Particle System's modules: `InitialModule.startLifetime.scalar`, `EmissionModule.rateOverTime.scalar`. A curve setting is its `scalar` for a constant value, `minScalar` and `scalar` for a random range between two constants, and `minMaxState` picks the mode (0 constant, 3 random between two constants)

An unknown key fails with the list of the object's real property names. `TypeCatalogExport -filter=<type>` lists them up front.

### ArrayOps

Single-entry changes without rewriting the array:

```json
"ArrayOps": [
  { "Property": "waypoints", "Append": [0, 0, 5] },
  { "Property": "waypoints", "Insert": 0, "Value": [0, 0, 0] },
  { "Property": "loot", "Remove": 3 }
]
```

Applied after `Properties`, in order. A new entry starts as a copy of its neighbour, as in the Inspector, so give every field that should differ, or the whole entry.

## Connect a button to a method

A button's `onClick` is a list of saved calls on its `Button` component. Append one with `ArrayOps`. This spec makes `Menu/PlayButton` call `Play()` of the `MainMenu` script on the prefab's root:

```json
{
  "Targets": [
    {
      "AssetPath": "Assets/Prefabs/Menu.prefab",
      "Ops": [
        { "Op": "Set", "Path": "Menu/PlayButton", "Component": "Button", "ArrayOps": [
          { "Property": "m_OnClick.m_PersistentCalls.m_Calls", "Append": {
            "m_Target": { "Object": "Menu", "Component": "MainMenu" },
            "m_TargetAssemblyTypeName": "MainMenu, Assembly-CSharp",
            "m_MethodName": "Play",
            "m_Mode": 1,
            "m_CallState": 2 } }
        ] }
      ]
    }
  ]
}
```

| Field | Value |
| --- | --- |
| `m_Target` | the object that has the method, as a [reference](Export.md#object-references) |
| `m_TargetAssemblyTypeName` | `<Namespace.Class>, <Assembly>` of that object. Scripts outside an assembly definition are in `Assembly-CSharp` |
| `m_MethodName` | a public method |
| `m_Mode` | `1`: the method takes no argument |
| `m_CallState` | `2`: runtime only, the Inspector's default. `1`: editor and runtime, so that `onClick.Invoke()` calls it outside play mode too |

An export shows `m_Mode` and `m_CallState` as names (`Void`, `RuntimeOnly`, `EditorAndRuntime`), a spec takes either form. The script's class and method names are not checked, a wrong one saves a button that does nothing. Each run appends another call, so read `PrefabExport` before you run it again.

## EditAsset

```json
{
  "Targets": [
    { "AssetPath": "Assets/Data/Items/Sword.asset", "Properties": { "damage": 15, "tags": ["melee", "blade"] } },
    { "AssetPath": "Assets/Data/Loot.asset", "ArrayOps": [ { "Property": "entries", "Append": { "item": "Assets/Data/Items/Sword.asset", "weight": 2 } } ] },
    { "AssetPath": "Assets/Data/Bundle.asset", "Sub": "Config", "SubType": "BundleConfig", "Properties": { "enabled": true } }
  ]
}
```

| Key | Meaning |
| --- | --- |
| `AssetPath` | the asset file. Prefabs and scenes are refused, use `EditPrefab` / `EditScene`. So are imported assets (textures, models, audio): their objects are rebuilt from the source file on every import, change them with `EditImporter` |
| `Sub`, `SubType` | a named sub-asset instead of the main object; `SubType` when names repeat |
| `Properties`, `ArrayOps` | as above |

A snapshot of the object is taken first and restored when the target fails or the run is dry. For a script's ScriptableObject the snapshot is its serialized JSON, so restoring it never runs `Awake` or `OnEnable`.

## EditProjectSettings

```json
{
  "Targets": [
    { "AssetPath": "ProjectSettings/ProjectSettings.asset",
      "Properties": { "productName": "My Game", "activeInputHandler": 1 },
      "ArrayOps": [ { "Property": "applicationIdentifier", "Append": { "first": "Android", "second": "com.example.game" } } ] },
    { "AssetPath": "ProjectSettings/DynamicsManager.asset", "Properties": { "m_Gravity": [0, -20, 0] } }
  ]
}
```

The property names are those of the export: `AssetExport ProjectSettings/DynamicsManager.asset`. Each file is written at once and takes effect in the running editor, no Save Project needed. `UndoRun` puts back the file and what the editor has in memory.

| Key | Meaning |
| --- | --- |
| `AssetPath` | an `.asset` file directly under `ProjectSettings/`, each once per spec. Any other path is refused (exit 2). A file Unity does not load as an asset (`PackageManagerSettings.asset`, a `.json`) fails with `<path> is not a settings file Unity loads as an asset` |
| `Properties`, `ArrayOps` | as above |
| the typed keys below | tags, layers, sorting layers, collisions and the build list by name |

- A file with unsaved changes, made in the Project Settings window or through a script, fails until they are saved (File > Save Project) or discarded.
- A map (`applicationIdentifier`, `scriptingDefineSymbols`, `buildNumber`) is a list of `{"first": key, "second": value}`. Unity sorts it by key, so the order you write does not matter. A key given twice fails. To change an entry that exists, write the whole map, or its path from the export (`applicationIdentifier[0].second`).
- `activeInputHandler` (0 old, 1 Input System package, 2 both) takes effect when the editor restarts. The run warns about it, and so does its undo.
- `scriptingDefineSymbols` does not compile scripts by itself. Unity uses the new symbols the next time it compiles, after a script changes or when the editor restarts, and the same goes for the undo.
- A project saved by an older Unity version may get fields this version added, with their defaults, as when Unity itself saves the file.

### Tags, layers, collisions and the build list

```json
{
  "Targets": [
    { "AssetPath": "ProjectSettings/TagManager.asset", "AddTags": ["Enemy"], "RemoveTags": ["Old"],
      "Layers": { "8": "Ground", "9": "Enemy" }, "SortingLayers": ["Background", "Default", "Characters"] },
    { "AssetPath": "ProjectSettings/DynamicsManager.asset",
      "Collisions": [ { "A": "Enemy", "B": "Enemy", "Collide": false } ] },
    { "AssetPath": "ProjectSettings/EditorBuildSettings.asset",
      "Scenes": [ "Assets/Scenes/Menu.unity", { "Path": "Assets/Scenes/Test.unity", "Enabled": false } ] }
  ]
}
```

They apply before `Properties` and `ArrayOps`, and a key on the wrong file refuses the run (exit 2) and names the right one.

| Key | File | Meaning |
| --- | --- | --- |
| `AddTags`, `RemoveTags` | `TagManager.asset` | names. A tag already there, or already gone, changes nothing (a warning names one that is gone). A name in both ends up added. Unity's own tags cannot be removed |
| `Layers` | `TagManager.asset` | `{"8": "Ground"}`, `""` clears. Layers 0, 1, 2, 4 and 5 are Unity's and refused. A name on two layers fails |
| `SortingLayers` | `TagManager.asset` | the whole list, back to front, with `Default` in it. A name that stays keeps its id. A layer left out is warned about: renderers on it lose it |
| `Collisions` | `DynamicsManager.asset` (3D), `Physics2DSettings.asset` (2D) | `[{"A": "Enemy", "B": 8, "Collide": false}]`, a layer name or 0-31. Pairs not named stay. Names set by an earlier target of the same spec count |
| `Scenes` | `EditorBuildSettings.asset` | replaces the whole list in order: paths, or `{"Path", "Enabled"}`. A path without a scene fails, and so does a Unity 6 project whose active build profile has its own scene list |

The plan and the log name layers and pairs (`Layers.8`, `Collisions.Enemy/Enemy`). `AssetExport` of these files stays raw.

## EditMaterial

A material inside a model (`.fbx`) is refused, it is rebuilt on every import. Extract it, or [remap it](Import.md#models-from-blender) in the model's importer with `EditImporter`.

```json
{
  "Targets": [
    {
      "AssetPath": "Assets/Materials/Rust.mat",
      "Properties": { "_BaseColor": [0.6, 0.3, 0.2, 1], "_Smoothness": 0.25,
                      "_BaseMap": { "Texture": "Assets/Textures/Rust.png", "Scale": [2, 2], "Offset": [0, 0] } },
      "EnableKeywords": ["_NORMALMAP"],
      "DisableKeywords": ["_EMISSION"],
      "RenderQueue": -1
    }
  ]
}
```

After `Properties` and `RevertProperties` the shader's own validation runs, as it does in the Inspector: URP Lit copies `_BaseColor` into `_Color`. The dry run plans what it changes and the file holds it. When it replaces a value you set, the run warns (`Unity replaced _Color while saving`), in a dry run too, and exits 0, the rest is saved. Set `_BaseColor`. `CreateAsset` warns the same way.

| Key | Meaning |
| --- | --- |
| `Shader` | shader name (`Universal Render Pipeline/Lit`) or shader asset path |
| `Parent` | a material path makes this a variant of it, `null` detaches |
| `Properties` | shader property names. Colors `[r,g,b,a]` or `"#hex"`, vectors `[x,y,z,w]`, floats and ranges numbers, ints integers, textures a reference or `{Texture, Scale, Offset}` (each optional) |
| `RevertProperties` | variant only: property names whose override is dropped. A name neither the shader nor the material's file knows fails the target |
| `EnableKeywords`, `DisableKeywords` | keyword names. Disabling also removes undeclared keywords from the saved lists. One the shader does not declare is enabled with a warning, one that neither the shader nor the material knows is a warning when disabled |
| `RenderQueue` | -1 for the shader's queue, up to 5000. Shaders whose editor sets the queue from the surface type (Standard, URP Lit) put it back the next time Unity validates the material, which any later property change does, here or in the Inspector |
| `EnableInstancing`, `DoubleSidedGI` | bool |
| `GlobalIlluminationFlags` | `None`, `RealtimeEmissive`, `BakedEmissive`, `EmissiveIsBlack`, `AnyEmissive` |
| `RemoveStaleProperties` | `true` drops saved values the shader does not declare |

`Shader` is applied first, so `Properties` can name the new shader's properties in the same target. A property the shader does not declare fails with the shader's property list.

## EditImporter

```json
{
  "Targets": [
    { "AssetPath": "Assets/Art/Rock_n.png", "Texture": { "TextureType": "NormalMap" } },
    { "AssetPaths": ["Assets/UI"], "Texture": { "Mipmaps": false, "Compression": "Compressed",
      "Platforms": { "Android": { "MaxSize": 1024, "Format": "ASTC_6x6" } } } },
    { "AssetPath": "Assets/Models/Hero.fbx", "Properties": { "m_GlobalScale": 0.01, "importAnimation": false } }
  ]
}
```

`AssetPath` names one asset, `AssetPaths` many; folders expand to the textures beneath them when there is a `Texture` block, to the audio files when there is an `Audio` block, to every asset with a source-file importer otherwise (textures, models, audio and the like, not `.mat`, `.prefab`, `.asset` or scripts). Each asset is reimported once after all its changes. Audio files have the [`Audio`](#audio) block. Models and other importers have no typed block, use `Properties`. The `Summary` `ImporterExport` prints for a model is there to read.

`Texture` keys (the same keys `ImporterExport` prints in `Summary`, so a summary edits and feeds back as is). A value from a list is a name in any case (`normalmap` works), never its number: `"7"` is refused, and a comma list only goes with flags. `TextureType` is applied first and `WrapMode` second, wherever they stand in the block. A value the texture already has is not written:

| Key | Values |
| --- | --- |
| `TextureType` | `Default`, `NormalMap`, `GUI`, `Sprite`, `Cursor`, `Cookie`, `Lightmap`, `SingleChannel`, ... |
| `TextureShape` | `Texture2D`, `TextureCube`, `Texture2DArray`, `Texture3D` |
| `sRGB`, `AlphaIsTransparency`, `ReadWrite`, `Mipmaps`, `CrunchedCompression` | bool |
| `AlphaSource` | `None`, `FromInput`, `FromGrayScale` |
| `MaxSize` | power of two, 32 to 16384 |
| `Compression` | `Uncompressed`, `Compressed`, `CompressedHQ`, `CompressedLQ` |
| `CompressionQuality`, `AnisoLevel` | int |
| `NPOTScale` | `None`, `ToNearest`, `ToLarger`, `ToSmaller` |
| `FilterMode` | `Point`, `Bilinear`, `Trilinear` |
| `WrapMode` | `Repeat`, `Clamp`, `Mirror`, `MirrorOnce`, for every direction |
| `WrapModeV`, `WrapModeW` | the same names, for the second and third direction when they differ from `WrapMode` |
| `SpriteMode` | `None`, `Single`, `Multiple`, `Polygon` |
| `PixelsPerUnit` | number |
| `Platforms` | `{"<platform>": {"Override" (default true), "MaxSize", "Format" (a TextureImporterFormat name), "Compression", "CompressionQuality", "CrunchedCompression"}}`. Platform names: `Standalone`, `Android`, `iPhone`, `WebGL`, ... |
| `Sprites` | the sprites of a sheet, a grid or a list, see [Sprite sheets](#sprite-sheets) |
| `SourceSize` | read-only, ignored |

`Properties` writes importer fields by serialized path, as `ImporterExport` lists them, for models, audio and anything else. These are not always the names in the `.meta` file: its `meshes.globalScale` is `m_GlobalScale` here. A dry run restores the importer from a snapshot and does not reimport.

The dry run's plan lists each value it would change, before and after: `Texture.<key>` for texture keys, `Texture.Platforms.<platform>` for a platform block, the serialized path for `Properties`. An asset that already has every value is left alone, not reimported or journaled. The journal keeps only the `.meta` (the source file is never written), so `UndoRun` puts the old settings back and reimports.

A prefab references a sprite of a sheet by its id, and in a raw `m_SpriteSheet.m_Sprites` list the id stays with the position, not the name. A list that would give a sprite another one's id fails the target. Use `Texture.Sprites`, it keeps the ids by name. A raw list has to give `m_InternalID` and `m_SpriteID` for every sprite: the old values as `ImporterExport -full` lists them, and new, unused ones for a new frame.

### Audio

`Audio` sets the import settings of audio files, with the names of the inspector. `ImporterExport` prints the same keys in `Summary`. A target has `Texture` or `Audio`, not both.

```json
{ "Targets": [ { "AssetPaths": ["Assets/Audio/Theme.wav"], "Audio": {
    "LoadType": "Streaming", "Compression": "Vorbis", "Quality": 0.7, "Preload": false,
    "Platforms": { "Android": { "SampleRateSetting": "OverrideSampleRate", "SampleRate": 22050 } } } } ] }
```

| Key | Values |
| --- | --- |
| `ForceToMono`, `Normalize`, `LoadInBackground`, `Ambisonic` | bool |
| `LoadType` | `DecompressOnLoad`, `CompressedInMemory`, `Streaming` |
| `Preload` | bool, Preload Audio Data. A new WAV can come in with it off |
| `Compression` | `PCM`, `Vorbis`, `ADPCM`, or another `AudioCompressionFormat` name the platform has |
| `Quality` | 0 to 1 |
| `SampleRateSetting` | `PreserveSampleRate`, `OptimizeSampleRate`, `OverrideSampleRate` |
| `SampleRate` | Hz, needs `OverrideSampleRate` |
| `Platforms` | `{"<platform>": {"Override" (default true), "LoadType", "Preload", "Compression", "Quality", "SampleRateSetting", "SampleRate"}}`. A new override starts from the default settings, `"Override": false` removes it. Platform names: `Standalone`, `Android`, `iPhone`, `WebGL`, ... A platform whose build support is not installed may refuse an override |

The plan lists `Audio.<key>` and `Audio.Platforms.<platform>`.

### Sprite sheets

`Texture.Sprites` slices a sheet, the first time and again later. It needs `TextureType` `Sprite` and `SpriteMode` `Multiple`, in the spec or already set. Either a grid:

```json
{ "Targets": [ { "AssetPath": "Assets/Art/Hero.png", "Texture": { "TextureType": "Sprite", "SpriteMode": "Multiple",
  "Sprites": { "Grid": { "CellSize": [32, 32], "Offset": [0, 0], "Padding": [0, 0] }, "Name": "walk_{0}", "Pivot": [0.5, 0] } } } ] }
```

or a list, as `ImporterExport` prints it in `Summary`:

```json
{ "Targets": [ { "AssetPath": "Assets/Textures/Rock.png", "Texture": { "TextureType": "Sprite", "SpriteMode": "Multiple",
  "Sprites": [ { "Name": "pebble", "Rect": [0, 0, 32, 32], "Pivot": [0.5, 0.5], "Border": [0, 0, 0, 0] },
               { "Name": "boulder", "Rect": [32, 0, 32, 32] } ] } } ] }
```

| Key | Meaning |
| --- | --- |
| `Grid` | `CellSize` `[width, height]` or `Count` `[columns, rows]`, plus `Offset` and `Padding` (default 0). Cells count from the top left, row by row. Only whole cells become sprites, empty ones too |
| `Name` (grid) | `{0}` is the cell's number from 0. Default `<file>_{0}` |
| `Name` | the sprite's name, once per list |
| `OldName` | the name the sprite had, it keeps its ids and references. Once renamed, the same spec changes nothing |
| `Rect` | `[x, y, width, height]` in pixels of the source image from the **bottom left**, whatever `MaxSize` is |
| `Pivot` | fractions of the sprite, default the centre |
| `Border` | `[left, bottom, right, top]` in pixels, default 0 |

- The list replaces all sprites of the sheet. A sprite it leaves out is gone, and the run warns: `walk_7 is gone, references to it break`.
- **A name the sheet has keeps its ids**, in any order, so a prefab that shows `walk_1` still shows `walk_1`. Only the keys given change, the outline, physics shape and bones stay. A new name needs a `Rect` and gets new ids.
- In a grid the number belongs to the place. More rows at the bottom keep every number, more columns or another cell size put other pictures under the old names: check the `Rect` changes in the plan, or use a list.
- A name used twice, a rect outside the image or without a size, or an unknown `OldName` fails the target. To swap two names, rename through a free one in two runs.
- The plan has one entry per sprite, `Texture.Sprites.<name>`, and `Texture.Sprites` when the order changes.

## EditAnimatorController

```json
{
  "Targets": [
    {
      "AssetPath": "Assets/Anim/Player.controller",
      "Ops": [
        { "Op": "AddParameter", "Name": "Grounded", "Type": "Bool", "Default": true },
        { "Op": "AddStateMachine", "Path": "Air" },
        { "Op": "AddState", "Path": "Air/Fall", "Motion": "Assets/Anim/Fall.anim", "Position": [300, 120] },
        { "Op": "AddTransition", "From": "AnyState", "To": "Air/Fall", "Duration": 0.1,
          "Conditions": [ { "Parameter": "Grounded", "Mode": "IfNot" } ] },
        { "Op": "SetState", "State": "Locomotion/Run", "Speed": 1.2,
          "Motion": { "BlendTree": "Run", "BlendType": "Simple1D", "Parameter": "Speed",
                      "Children": [ { "Motion": "Assets/Anim/Jog.anim", "Threshold": 0.5 }, { "Motion": "Assets/Anim/Sprint.anim", "Threshold": 1 } ] } },
        { "Op": "RenameParameter", "Name": "Speed", "NewName": "MoveSpeed" }
      ]
    }
  ]
}
```

Every op takes `Layer` (name or index, default 0). States are paths inside the layer: `Run`, or `Locomotion/Run` inside the sub-state machine `Locomotion`, exactly as `AnimatorControllerExport` prints them.

| Op | Keys |
| --- | --- |
| `AddParameter` | `Name`, `Type` (`Float`, `Int`, `Bool`, `Trigger`), `Default` |
| `SetParameter` | `Name`, `Default` |
| `RenameParameter` | `Name`, `NewName`. Also renames it in every condition, blend tree and state parameter field |
| `RemoveParameter` | `Name` |
| `AddLayer` | `Name`, `Weight`, `Blending` (`Override`, `Additive`), `IKPass`, `AvatarMask`. The new layer goes last, there is no `Layer` key |
| `SetLayer` | `Layer`, `NewName`, `Weight`, `Blending`, `IKPass`, `AvatarMask` (`null` clears). A `NewName` another layer already has is refused |
| `RemoveLayer` | `Layer`. Refused while another layer is synced to it; synced layers after it keep pointing at the right layer |
| `AddStateMachine` | `Path`, `Position` |
| `AddState` | `Path`, `Position`, and any `SetState` field |
| `SetState` | `State`, `NewName`, `Motion`, `Speed`, `Tag`, `WriteDefaultValues`, `SpeedParameter`, `TimeParameter`, `Mirror`, `MirrorParameter`, `CycleOffset`, `CycleOffsetParameter`, `IKOnFeet`, `Default`, `Properties` (raw serialized fields) |
| `RemoveState` | `State` |
| `SetDefaultState` | `State` |
| `AddTransition` | `From` (state path, `AnyState`, `Entry`), `To` (state path, `Exit`), `StateMachine` (whose AnyState or Entry, default the layer's top machine, refused with a state in `From`, also by `SetTransition` and `RemoveTransition`), and any `SetTransition` field except `Index` |
| `SetTransition` | `From`, `To`, `Index` (when several match), `Name`, `Solo`, `Mute`, `HasExitTime`, `ExitTime`, `Duration`, `FixedDuration`, `Offset`, `Interruption` (`None`, `Source`, `Destination`, `SourceThenDestination`, `DestinationThenSource`), `OrderedInterruption`, `CanTransitionToSelf`, `Conditions` (replaces all) |
| `RemoveTransition` | `From`, `To`, `Index` |

Units of a transition: `Duration` is in seconds when `FixedDuration` is true, else a share of the source state's length (0.25 is a quarter). `ExitTime` is a share of the source state's length (1 is once through), `Offset` a share of the target state's length.

A transition op whose `From` or `To` is `Exit`, `Entry` or `AnyState` fails while the layer has a top-level state of that name, rename the state first.

`Motion` is a clip path, `{"Asset": "Assets/Models/Hero.fbx", "Sub": "Run", "Type": "AnimationClip"}` for a clip inside a model, `null`, or a blend tree block as exported (`BlendTree`, `BlendType`, `Parameter`, `ParameterY`, `Children[]` with `Motion`, `Threshold` / `Position` / `DirectParameter`, `TimeScale`, `Mirror`; children can be blend trees).

Conditions: `{"Parameter", "Mode", "Threshold"}`. Modes: `If`, `IfNot` for Bool and Trigger (the default for them), `Greater`, `Less` for Float and Int (`Greater` is the default), `Equals`, `NotEqual` for Int. A mode that does not fit the parameter type is refused.

All changes of a target are recorded on one undo group and reverted when the target fails or the run is dry. A controller may appear in one target only.

A behaviour whose script is missing (`"Missing": true` under `Behaviours` in the export) does not survive a save. Unity drops the state's or sub-state machine's link to it when it loads the file, and keeps the unused object in the file. A run that saves such a controller warns, in the dry run too, and names them: `EditAnimatorController`, `EditAsset`, `EditAnimationClip`, `RebindAnimation`, `ResaveAsset` and `RemapReference`. `UndoRun` brings the links back, or restore the script first. The overrides of a synced layer are kept.

## EditAnimationClip

```json
{
  "Targets": [
    {
      "AssetPath": "Assets/Anim/Wave.anim",
      "Settings": { "LoopTime": true, "CycleOffset": 0.25 },
      "FrameRate": 60,
      "Ops": [
        { "Op": "SetKeys", "Path": "Body/Arm", "Type": "Transform", "Property": "m_LocalPosition.x",
          "Keys": [ { "Time": 0.5, "Value": 4 } ] },
        { "Op": "SetCurve", "Path": "Body/Trail", "Type": "GameObject", "Property": "m_IsActive",
          "Keys": [ { "Time": 0, "Value": true }, { "Time": 1, "Value": false, "InMode": "Constant", "OutMode": "Constant" } ] },
        { "Op": "SetObjectCurve", "Path": "Body", "Type": "MeshRenderer", "Property": "m_Materials.Array.data[0]",
          "Keys": [ { "Time": 0, "Value": "Assets/Materials/Red.mat" } ] },
        { "Op": "SetEvent", "Time": 0.4, "Function": "Footstep", "String": "left" },
        { "Op": "RemoveEvent", "Time": 0.9, "Function": "Footstep" }
      ]
    }
  ]
}
```

A target is one clip: an `.anim` file, or a clip inside a `.controller` or `.playable` (a Timeline recording) named with `"Clip"`. `"Clip"` is needed when the file holds more than one. A model's clips are refused, they come from its importer and a write would be lost on the next import: extract the clip to `.anim` first. A clip may appear in one target only.

Curves are named by `Path` (the object below the animated root, `""` for the root), `Type` and `Property`, keys and events by their time, all as `AnimationClipExport` prints them. Ops run first, then `Settings`, then `FrameRate`.

| Op | Keys |
| --- | --- |
| `SetCurve` | `Path`, `Type`, `Property`, `Keys`, `Check`. Creates the float curve or replaces all its keys |
| `SetKeys` | the same. Replaces the keys at the given times and keeps the rest |
| `RemoveKeys` | `Path`, `Type`, `Property`, `Times` (a list). A time without a key fails, so does removing every key (use `RemoveCurve`) |
| `RemoveCurve` | `Path`, `Type`, `Property`. A float or object reference curve |
| `SetObjectCurve` | `Path`, `Type`, `Property`, `Keys` (`Time`, `Value`: a reference or `null`), `Check`. Creates the curve or replaces all its keys |
| `SetEvent` | `Time`, `Function`, `Float`, `Int`, `String`, `Object`. Adds the event, or replaces the one with the same `Time` and `Function`. A parameter left out is cleared |
| `RemoveEvent` | `Time`, `Function`. Removes every event that matches, none fails |

A float key: `Time`, `Value` (a number, or `true`/`false` for `m_IsActive` and `m_Enabled`), `InTangent`, `OutTangent`, `InMode`, `OutMode` (`Free`, `Auto`, `Linear`, `Constant`, `ClampedAuto`), `Broken`, `WeightedMode` (`None`, `In`, `Out`, `Both`), `InWeight`, `OutWeight`. A side with no mode is `Free` when its tangent is given and `ClampedAuto` (the editor's default) otherwise. Two keys at one time fail. Unity marks a key broken when a mode is set on it. `Broken` decides otherwise, and a key that names both modes and both tangents without it, as the export does, is not broken. A key `SetKeys` or `RemoveKeys` keeps stays as it was. The keys are read back after the write, a key Unity did not keep fails the target. A curve in `Properties` (an `AnimationCurve` field) takes the same key names, but a side with neither mode nor tangent is flat there, see [Value format](Export.md#value-format).

`Check` (default `true`): a curve the clip does not have yet must bind to an animatable property of `Type` on a GameObject, so `m_LocalPositon.x` fails instead of becoming a curve that animates nothing. The check adds the component to an inactive temporary object, no script's `Awake` or `OnEnable` runs. A curve for a property only a configured object has (a blend shape weight, a material property under `material.`) fails the check, set `"Check": false` for it. So does the root's own `m_IsActive`, which Unity animates only below the root. With the check, a float property fails with `SetObjectCurve` and an object reference with `SetCurve`.

Every time in a clip, of keys, events, `StartTime`, `StopTime` and `AdditiveReferencePoseTime`, is in seconds. `CycleOffset` is a share of the clip.

`Settings` takes the `AnimationClipSettings` fields `AnimationClipExport` prints: `LoopTime`, `LoopBlend` (Loop Pose), `CycleOffset`, `StartTime`, `StopTime`, `Mirror`, `HeightFromFeet`, `Level`, `OrientationOffsetY`, `KeepOriginalOrientation`, `KeepOriginalPositionY`, `KeepOriginalPositionXZ`, `LoopBlendOrientation`, `LoopBlendPositionY`, `LoopBlendPositionXZ`, `AdditiveReferencePoseClip` (a clip, `null` clears), `AdditiveReferencePoseTime`. `FrameRate` is a number above 0. The true/false settings and `Legacy` take only `true` or `false`, not `"true"` or a number.

The dry run's plan names what changed in the export's terms: `FrameRate`, `Settings.<field>`, `Curves[<Path>|<Type>|<Property>]` and `ObjectCurves[...]` with their `[time, value]` pairs (a count and the time range past 8 keys, the full keys when only tangents changed), and `Events`. A clip that already matches is not saved. The clip is put back from a snapshot when the target fails or the run is dry.
