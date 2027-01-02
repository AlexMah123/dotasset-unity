# Export

Reads assets through Unity's serializer and writes grep-friendly JSON. Nothing is modified.

## Runs

| RunName | Exports | Entry assets |
| --- | --- | --- |
| `PrefabExport` | Prefab hierarchy, components, properties; variants and nested instances as overrides | `.prefab` (folders expand), models accepted by explicit path |
| `SceneExport` | Scene hierarchy in the same node format, prefab instances as overrides | `.unity` |
| `AssetExport` | ScriptableObjects, and the main object plus sub-assets of any other asset file | anything but scenes and prefabs or models. Folders skip scripts, a script given by path exports as its `MonoScript` |
| `MaterialExport` | Shader properties with values, keywords, render queue, variant parent, stale properties | `.mat` |
| `PictureExport` | Pictures (PNG) from one or more sides, see [PictureExport](#pictureexport) | `.prefab`, models, `.mat` (drawn on a sphere) |
| `ShaderExport` | A shader's properties with defaults, ranges and attributes, and its keywords, without a material | `.shader`, `.shadergraph` (folders expand), or `-shader=<name>` |
| `AnimatorControllerExport` | Parameters, layers, state machines, states, transitions, conditions, blend trees | `.controller` |
| `AnimationClipExport` | Clip settings, float curves with their keys, object reference curves, events | `.anim`, the clips inside `.controller` and `.playable` files, models by explicit path |
| `TimelineExport` | Timeline duration and frame rate, tracks with their binding types, clips and markers. Needs `com.unity.timeline`, refused (exit 2) without it | `.playable` files that are timelines |
| `ImporterExport` | Import settings (the `.meta`), with a typed summary for textures and models | textures, models, audio, any asset with an importer |
| `AssetReferenceExport` | Direct (and with `-recursive` transitive) dependencies, and what references the asset | any |
| `TypeCatalogExport` | Property paths, kinds, defaults, enum options of component and ScriptableObject types | none, `-filter=` |
| `CommandCatalogExport` | Every registered run with group, summary, arguments and `WritesWithoutApply` (true only for Import runs), plus `Rejected`: commands left out because their declared group or `WritesWithoutApply` disagrees with their name | none |

```bash
python dotasset.py PrefabExport "Assets/Prefabs/Player.prefab,Assets/Prefabs/Enemies"
```

Several assets per run, comma separated. A folder expands to the assets beneath it that the run handles.

## Arguments

Every export takes:

| Argument | Effect |
| --- | --- |
| `-full` | No delta: every property, every GameObject field, every material property, hidden sub-objects |
| `-maxarray=N` | Arrays longer than N (default 100) export their first N entries and `{"$truncated": <total>}` |
| `-maxstring=N` | Strings longer than N characters (default 4000) are cut and marked |
| `-outdir=<dir>` | Write under this folder instead of `Library/DotAsset/Export` |

N is a whole number of 0 or more. Anything else, such as `-maxarray=lots` or `-maxarray=1e3`, is refused (exit 2) rather than replaced by the default.

Per run:

| Run | Argument | Effect |
| --- | --- | --- |
| `PrefabExport`, `SceneExport` | `-expand` | Walk into prefab instances instead of exporting them as overrides |
| `PrefabExport`, `SceneExport` | `-subtree=<path>` | Export only that GameObject and its children |
| `AssetExport` | `-type=<type>` | When a folder is given, only assets whose main object is this type |
| `AssetExport` | `-nosub` | Main object only |
| `PictureExport` | `-view=<list>` | `corner` (default), `front`, `back`, `left`, `right`, `top`, `bottom`, one picture each |
| `PictureExport` | `-size=<pixels>` | Width and height of a picture, 64 to 2048, default 512 |
| `ShaderExport` | `-shader=<name>` | One shader by name, built-in ones included |
| `AnimationClipExport` | `-nokeys` | Every curve with its `KeyCount` instead of its keys, for a long clip |
| `AssetReferenceExport` | `-scandir=<dirs>` | Where to look for referencers, default `Assets` |
| `AssetReferenceExport` | `-recursive` | Add `DependenciesRecursive` and `ReferencedByRecursive` |
| `TypeCatalogExport` | `-filter=<text>` | Required. Types whose full name contains the text |
| `TypeCatalogExport` | `-kind=component\|scriptableobject\|all` | Default all |

## Output

`Library/DotAsset/Export/<AssetPath>_<YYYYMMDD-HHMMSS>.json`, the time in UTC, for example `Library/DotAsset/Export/Assets/Prefabs/Player.prefab_20261023-201500.json`. Exports not tied to one asset: `Export/<RunName>_<timestamp>.json`. Repeated exports never overwrite each other; read the newest. Before 0.12.0 the name carried local time, so while older files are still there, tell the newest by its write time or its `ExportedUtc`, not by its name. The newest 10 per asset are kept and older ones deleted, with their pictures, except under a folder given with `-outdir`, which is left alone.

The files are indented one property per line. Grep for what you need, then read that line range.

Every export starts with:

| Field | Meaning |
| --- | --- |
| `ExporterVersion` | DotAsset version |
| `FormatVersion` | The JSON format, 3. Goes up only on a breaking change, see [AI-Guide.md](AI-Guide.md#stability) |
| `ExportType` | The run name |
| `UnityVersion`, `ExportedUtc` | |
| `AssetPath`, `Guid` | |
| `DependencyHash` | Changes whenever the asset or anything it depends on changes. Compare it to tell a stale export |
| `Options` | The arguments the export ran with |

## Value format

The same format in every export and every edit, so an exported value can be written back as is.

| Kind | JSON |
| --- | --- |
| int, float, bool, string | as JSON. NaN and infinities as `"NaN"`, `"Infinity"`, `"-Infinity"`. A whole number past 2^53 (9007199254740992, either sign) as text, `"9007199254740993"`, because many JSON readers round it. Writes take every whole number both ways, digit by digit |
| enum | the name (`"Interpolate"`); the integer when no single name matches (flags). Writes take a name, a display name, an integer, or `"A|B"` for flags |
| Vector2/3/4, Rect | `[x, y]`, `[x, y, z]`, `[x, y, z, w]`, `[x, y, width, height]` |
| Vector2Int/3Int, RectInt | integer arrays |
| Color | `[r, g, b, a]`. Writes also take `"#RRGGBB"` and `"#RRGGBBAA"` |
| Quaternion | `[x, y, z, w]`. Writes also take `[x, y, z]` as Euler degrees |
| Bounds | `{"Center": [x, y, z], "Extents": [x, y, z]}`. Another key is refused |
| BoundsInt | `{"Position": [..], "Size": [..]}`. Another key is refused |
| LayerMask | the mask integer. Writes also take `["Default", "Water"]`, `"Everything"`, `"Nothing"` |
| AnimationCurve | `{"Keys": [{"Time", "Value", "InTangent", "OutTangent"}], "PreWrap", "PostWrap"}`, a key as in a [clip](#animationclipexport): keys with a tangent mode add `InMode`, `OutMode` and, when true, `Broken`, weighted keys add `WeightedMode`, `InWeight`, `OutWeight`. A constant key has the tangent `"Infinity"`. On a write every key given must parse (numbers for the tangents and weights, member names for the modes), a bad or unknown one refuses the value. A tangent given is saved as given, with a mode and no tangent Unity computes it, with neither the side is flat. A write needs `Keys`, at different times. `PreWrap` and `PostWrap` left out keep the current ones (`ClampForever` in a new asset, list element or `$type` instance). The old names `In` and `Out` still work with a `warning:`, until 2.0.0 |
| Gradient | `{"Mode": "Blend", "ColorSpace": "Linear", "Colors": [[t, r, g, b]], "Alphas": [[t, a]]}`. `ColorSpace` is `Uninitialized` (never set), `Gamma` or `Linear`. A write needs `Colors` and `Alphas`. `Mode` and `ColorSpace` left out keep the current ones (`Blend` and `Uninitialized` in a new asset, list element or `$type` instance). Another key is refused |
| Hash128 | 32-digit hex string |
| struct, `[Serializable]` class | an object of its fields. A write patches only the fields given |
| array, `List<T>` | a JSON array. A write replaces the whole array; `ArrayOps` edits single entries |
| deeper than a read goes (12 levels, 4 in a plan) | `{"$truncated": "depth"}` |
| `[SerializeReference]` | `{"$type": "<Assembly> <Namespace.Type>", ...fields}`, `null` for none. A write with a different `$type` creates that type |
| object reference | see below |
| Unity 6.3 `EntityId` | not supported yet, exports as `{"$unsupported": "EntityId"}` |

## Object references

| JSON | Means |
| --- | --- |
| `null` | no reference |
| `"Assets/Materials/Red.mat"` | the main asset at that path |
| `{"Asset": "Assets/Models/Hero.fbx", "Sub": "Body", "Type": "Mesh"}` | a sub-asset by name, `Type` when names repeat |
| `{"Asset": "Assets/Prefabs/Gun.prefab", "Object": "Gun/Barrel", "Component": "Transform"}` | a GameObject or component inside a prefab asset |
| `{"Object": "Player/Model", "Component": "Animator", "Index": 0}` | a GameObject or component in the same prefab or scene |
| `{"Guid": "6e1f...", "Sub": ...}` | an asset by GUID instead of path (write only) |
| `{"Missing": true}` | the reference points at something that no longer exists (export only) |
| `{"Unresolved": "<name>", "Type": ...}` | an object outside this prefab or scene, e.g. in another scene (export only) |
| `{"Asset": "Library/unity default resources", "Sub": "Cube", "Type": "Mesh"}` | a built-in resource |

Writes are forgiving where the field type makes the intent clear: a prefab path for a `Rigidbody` field takes the prefab root's `Rigidbody`, a texture path for a `Sprite` field takes the texture's only sprite.

## Paths

`Player/Model/Hand.R` names GameObjects from the root down, the root's own name included, in prefabs and scenes alike. When siblings share a name, `[i]` picks the i-th from 0: `Enemies/Grunt[2]`. A `/`, `[`, `]` or `\` inside a name is escaped with `\`. Components are addressed by type, plus `Index` among same-type components on that GameObject.

## PrefabExport and SceneExport

```json
{
  "ExporterVersion": "1.1.2",
  "FormatVersion": 3,
  "ExportType": "PrefabExport",
  "AssetPath": "Assets/Prefabs/Player.prefab",
  "PrefabAssetType": "Regular",
  "GameObjectCount": 3,
  "Bounds": { "Size": [0.8, 1.9, 0.6], "Center": [0, 0.95, 0], "Colliders": { "Size": [0.7, 1.8, 0.7], "Center": [0, 0.9, 0] } },
  "Hierarchy": [
    {
      "Path": "Player",
      "Tag": "Player",
      "Components": [
        { "Type": "Transform", "Properties": {} },
        { "Type": "Rigidbody", "Properties": { "m_Mass": 2, "m_Interpolate": "Interpolate" } },
        { "Type": "PlayerController", "Script": "Assets/Scripts/PlayerController.cs",
          "Properties": { "speed": 6.5, "weapon": { "Object": "Player/Hand/Gun" } } }
      ]
    },
    { "Path": "Player/Hand", "Components": [ { "Type": "Transform", "Properties": { "m_LocalPosition": [0.4, 1.2, 0] } } ] },
    {
      "Path": "Player/Hand/Gun",
      "PrefabInstance": {
        "Source": "Assets/Prefabs/Gun.prefab",
        "Overrides": [
          { "Object": "Player/Hand/Gun", "Component": "Transform", "Property": "m_LocalPosition.x", "Value": "0" },
          { "Object": "Player/Hand/Gun/Barrel", "Component": "MeshRenderer", "Property": "m_Materials.Array.data[0]",
            "Reference": "Assets/Materials/Chrome.mat" }
        ],
        "AddedComponents": [ { "Object": "Player/Hand/Gun", "Type": "AudioSource", "Properties": {} } ]
      }
    }
  ]
}
```

| Node field | Meaning |
| --- | --- |
| `Path` | GameObject path, see Paths |
| `Active`, `Tag`, `Layer`, `Static` | only when not the default (inactive, a tag, a layer other than Default, any static flag), all with `-full`. `Layer` is the name, or the number of a layer without one |
| `Components[]` | `Type`, `Index` when the type repeats, `Script` for scripts, `Properties` as the delta from a fresh component; `"(Missing Script)"` with `Missing: true` for a missing script, and then `Script` only when its file is still there, see [Missing Script](Migrate.md#missing-script) |
| `PrefabInstance` | on an instance root: `Source`, `Overrides[]` (`Object`, `Component`, `Property`, `Value` or `Reference`), `AddedComponents[]`, `RemovedComponents[]` (`Object`, `Type`, `Index`), `AddedGameObjects[]`, `RemovedGameObjects[]` (`Parent`, `Name`, `Index`). `Missing: true` when the source prefab is gone, `Nested: true` on an instance inside another instance (its overrides live on the outer one) |

Added GameObjects inside an instance export as nodes of their own after the instance root. A variant's root is an instance of its base, so a variant exports as `VariantOf`, with its overrides in the `PrefabInstance` of its root, `Hierarchy[0]`. `SceneExport` adds `BuildIndex`, `RootCount`, and `UnsavedChanges: true` when the scene is open in the editor with unsaved changes.

The Properties of a component are what a `Set` op takes. An override's `Value` is Unity's raw string; write it back with `Set` and a typed value. An override of a reference has `Reference` instead, in the value format: `null` for none, `{"Missing": true}` when its target was deleted.

`Index` of a removed component or GameObject counts twins in the source prefab, from 0, and is left out for the first: components of the same `Type` on the object, children of the same `Name` under the parent. So `"Name": "Bolt", "Index": 1` is `Bolt[1]` in a path of the source prefab.

## AssetExport

```json
{
  "MainType": "ItemDefinition",
  "Objects": [
    { "Name": "Sword", "Type": "ItemDefinition", "Main": true, "LocalId": "11400000",
      "Script": "Assets/Scripts/ItemDefinition.cs",
      "Properties": { "displayName": "Sword", "damage": 12, "icon": { "Asset": "Assets/UI/Icons.png", "Sub": "sword", "Type": "Sprite" } } }
  ]
}
```

`LocalId` is the object's ID inside the file, as text because it can have 19 digits. ScriptableObject properties are the delta from a fresh instance. Other objects export every property. Hidden sub-objects (the states inside a controller) are skipped unless `-full`.

## MaterialExport

```json
{
  "Shader": "Universal Render Pipeline/Lit",
  "ShaderSupported": true,
  "Parent": "Assets/Materials/Base.mat",
  "RenderQueue": 2000,
  "EnableInstancing": false,
  "Keywords": ["_NORMALMAP"],
  "Properties": { "_BaseColor": [1, 0, 0, 1], "_BaseMap": "Assets/Textures/Rust.png", "_Smoothness": 0.3 },
  "PropertyInfo": { "_Smoothness": { "Type": "Range", "Description": "Smoothness", "Range": [0, 1] } },
  "StaleProperties": ["_OldMask"],
  "UndeclaredKeywords": ["_LEGACY"]
}
```

`Properties` leaves out values at the shader default (all with `-full`) and is exactly what `EditMaterial` takes. A texture with tiling reads `{"Texture": ..., "Scale": [x, y], "Offset": [x, y]}`. Properties marked `[HideInInspector]` in the shader are left out unless `-full`. For a material variant, `Properties` holds only the variant's own overrides and `Inherited` the values it takes from its parent; `OverridesParent: true` in `PropertyInfo` marks the overrides. `StaleProperties` are saved values the shader no longer declares, `UndeclaredKeywords` are enabled keywords it does not declare; `AuditMaterial` flags both.

## ShaderExport

```bash
python dotasset.py ShaderExport "Assets/Shaders,Assets/Art/Water.shadergraph"
python dotasset.py ShaderExport --args '-shader="Universal Render Pipeline/Lit"'
```

Names a property before a material exists: URP Lit's color is `_BaseColor`. Give shader assets or folders, `-shader=<name>` for one shader by name, or both. With neither the run is refused (exit 2). A name Unity does not know fails (exit 1) and lists up to 10 names that contain the text after its last `/`.

```json
{
  "Shader": "Game/Toon",
  "ShaderAsset": "Assets/Shaders/Toon.shader",
  "RenderQueue": 2000,
  "PassCount": 2,
  "Properties": {
    "_Color": { "Type": "Color", "Description": "Tint", "Default": [1, 1, 1, 1] },
    "_Gloss": { "Type": "Range", "Description": "Gloss", "Default": 0.5, "Range": [0, 1] },
    "_BumpMap": { "Type": "Texture", "Description": "Normal", "Default": "bump", "Dimension": "Tex2D", "Flags": ["Normal"] },
    "_UseRim": { "Type": "Float", "Description": "Rim", "Default": 0, "Attributes": ["Toggle(_RIM)"] }
  },
  "Keywords": [ { "Name": "_RIM", "Type": "UserDefined", "Scope": "Local" } ]
}
```

`Properties` keeps the shader's order and lists hidden ones too, with `HideInInspector` in `Flags`. `Attributes` and `Flags` appear only when there are any: `Toggle(_RIM)` says that setting the property in an inspector enables the keyword `_RIM`. A texture's `Default` is the built-in texture's name. `Keywords` with `Scope` `Global` can be overridden by a global keyword, `Local` cannot. Unity's own `BuiltinDefault` keywords (stereo and such) need `-full`. `HasErrors: true` marks a shader that does not compile, `ShaderSupported` needs a graphics device. A built-in shader has no file, so no `AssetPath`, `Guid` or `ShaderAsset`, and its export file is named after the shader.

## PictureExport

```bash
python dotasset.py PictureExport Assets/Prefabs/Player.prefab --args "-view=corner,front"
```

Look at a prefab, model or material after changing it. The pictures lie beside the JSON with the view at the end of the name, and every path is printed as an `output:` line:

```jsonc
{
  "ExportType": "PictureExport", "AssetPath": "Assets/Prefabs/Player.prefab",
  "Size": 512,
  "Pictures": [
    { "View": "corner", "File": "Library/DotAsset/Export/Assets/Prefabs/Player.prefab_20261023-201500_corner.png" },
    { "View": "front", "File": "Library/DotAsset/Export/Assets/Prefabs/Player.prefab_20261023-201500_front.png" }
  ]
}
```

- The whole object is in every picture and fills it, a coin like an island. A picture says nothing about its size.
- `front` shows the +Z side, `corner` the same side from above and from its +X side. Sprites, quads and 3D text face -Z in Unity, flat objects are shown from there. In `top` and `bottom` +Z is up.
- The background is grey and the light comes from the camera. Open scenes, their light and post-processing play no part, so it does not show how the asset looks in the game.
- A prefab saved inactive is drawn as if it was active. LOD groups show their first level, particle systems their state after one second.
- It needs a graphics device. `dotasset.py` gives one to the Unity it starts for this run, and an open editor has one. A `--serve` host started without `--graphics` refuses the run (exit 2): `--quit` it, then `--serve --graphics`.
- An asset with nothing to see fails with the reason and writes no picture: no enabled renderer, a renderer without a mesh, a view from which it is transparent or has no thickness. UI prefabs (Canvas) fail too, pictures of UI are not supported.
- A missing material and a shader that does not compile, or belongs to another render pipeline, are drawn in magenta, with a `warning:` that names them.

## AnimatorControllerExport

```json
{
  "Parameters": [ { "Name": "Speed", "Type": "Float", "Default": 0 }, { "Name": "Jump", "Type": "Trigger" } ],
  "Layers": [
    {
      "Name": "Base Layer", "Index": 0, "Weight": 1, "Blending": "Override",
      "StateMachine": {
        "DefaultState": "Idle",
        "States": [
          { "Path": "Idle", "Motion": "Assets/Anim/Idle.anim", "Speed": 1,
            "Transitions": [ { "To": "Locomotion/Run", "HasExitTime": false, "Duration": 0.1, "FixedDuration": true,
                               "Conditions": [ { "Parameter": "Speed", "Mode": "Greater", "Threshold": 0.1 } ] } ] }
        ],
        "AnyStateTransitions": [ { "To": "Jump", "Conditions": [ { "Parameter": "Jump", "Mode": "If", "Threshold": 0 } ] } ],
        "StateMachines": [ { "Name": "Locomotion", "Path": "Locomotion", "States": [ { "Path": "Locomotion/Run",
          "Motion": { "BlendTree": "Run", "BlendType": "Simple1D", "Parameter": "Speed",
                      "Children": [ { "Motion": "Assets/Anim/Walk.anim", "Threshold": 0.5, "TimeScale": 1 } ] } } ] } ]
      }
    }
  ]
}
```

State `Path`s, transition `To`s and blend tree blocks are exactly what `EditAnimatorController` takes, in [the same units](Edit.md#editanimatorcontroller). Three things are export only: a transition's `ToStateMachine` (a transition into a sub-state machine), a sub-state machine's `ExitTransitions`, and `Behaviours`. `AddTransition` targets states and `Exit` only. A synced layer reports `SyncedLayer` instead of a state machine. A state with scripts lists them in `Behaviours`, one `{"Type": "FootstepSound"}` each, with `"Type": "(Missing Script)"` and `Missing: true` for a missing script (and `Script` when its file is still there). To add one, call `state.AddStateMachineBehaviour<T>()` in [a run of your own](Own-Runs.md).

## AnimationClipExport

```json
{
  "Clips": [
    {
      "Name": "Wave", "Length": 1, "FrameRate": 30, "Legacy": false,
      "Settings": { "LoopTime": true, "LoopBlend": false, "CycleOffset": 0, "StartTime": 0, "StopTime": 1, "Mirror": false, "...": "..." },
      "Curves": [ { "Path": "Body/Arm", "Type": "Transform", "Property": "m_LocalPosition.x",
                    "Keys": [ { "Time": 0, "Value": 0, "InTangent": 2, "OutTangent": 2 },
                              { "Time": 1, "Value": 2, "InTangent": 2, "OutTangent": 2 } ] } ],
      "ObjectCurves": [ { "Path": "Body", "Type": "MeshRenderer", "Property": "m_Materials.Array.data[0]",
                          "Keys": [ { "Time": 0.5, "Value": "Assets/Materials/Red.mat" } ] } ],
      "Events": [ { "Time": 0.25, "Function": "Step", "Int": 3 } ]
    }
  ]
}
```

`Clips` has one entry per clip: the clip of a `.anim`, the clips stored inside a `.controller` or a `.playable` (Timeline recordings), or the clips of a model named by path. A folder expands to `.anim` files and to the controllers and timelines that hold clips, and skips models. A model's export carries `"Imported": true`: its clips are read-only, extract one to `.anim` to change it.

`Settings` holds the fields of `AnimationClipSettings` (`LoopBlend` is the inspector's Loop Pose), plus `AdditiveReferencePoseClip` and `AdditiveReferencePoseTime` when the clip has an additive reference pose. A curve is named by `Path` (the GameObject path below the animated root, empty for the root), `Type` and `Property`, the same names `RebindAnimation` and `EditAnimationClip` take. A key carries `InMode` and `OutMode` (`Free`, `Auto`, `Linear`, `Constant`, `ClampedAuto`) only when one side is not `Free`, `Broken` when its tangents are split, and `WeightedMode`, `InWeight` and `OutWeight` only on a weighted key. A constant tangent reads `"Infinity"`. An event lists `Float`, `Int`, `String` and `Object` only when they are set. Keys are never cut by `-maxarray`, so for a long clip (motion capture, hundreds of curves) export with `-nokeys` first.

## TimelineExport

```json
{
  "Name": "Intro", "Duration": 2, "DurationMode": "BasedOnClips", "FrameRate": 60,
  "Tracks": [
    { "Path": "Group", "Type": "GroupTrack", "Clips": [], "Markers": [] },
    { "Path": "Group/Body", "Type": "AnimationTrack", "BindingType": "Animator",
      "Clips": [ { "Name": "Wave", "Start": 1, "End": 2, "Duration": 1, "ClipIn": 0, "TimeScale": 1,
                   "AssetType": "AnimationPlayableAsset", "Clip": "Assets/Animation/Wave.anim" } ],
      "Markers": [ { "Time": 0.5, "Type": "SignalEmitter", "Signal": "Assets/Cutscenes/Hit.signal" } ] },
    { "Path": "Lights", "Type": "ActivationTrack", "BindingType": "GameObject", "Muted": true,
      "Clips": [ { "Name": "Active", "Start": 0, "End": 5, "Duration": 5, "ClipIn": 0, "TimeScale": 1,
                   "AssetType": "ActivationPlayableAsset" } ], "Markers": [] }
  ],
  "Markers": [ { "Time": 2, "Type": "SignalEmitter", "Signal": "Assets/Cutscenes/Hit.signal" } ]
}
```

Times are in seconds. `Duration` is the length the Timeline window shows: the end of the last clip or marker on a track that is not muted, so the muted `Lights` above does not count, or the fixed length when `DurationMode` is `FixedLength`, which also adds `FixedDuration`. Timeline's own `duration` API stops one tick (1e-12 s) short of it, the export does not. `Tracks` is flat in timeline order, a child right after its parent, and `Path` joins the track names through their groups. Two tracks can share a name, so read them in order. `BindingType` is the type of object the track binds to. The bound object itself is stored in the `PlayableDirector` that plays the timeline, so read it from that scene or prefab with `SceneExport` or `PrefabExport` (its `m_SceneBindings`). `Muted` and `Locked` appear only when set, and so does `InfiniteClip`, the clip an animation track records into when it has no clips.

A clip always has its timing. `EaseInDuration`, `EaseOutDuration`, `BlendInDuration`, `BlendOutDuration`, `PreExtrapolationMode` and `PostExtrapolationMode` appear only when set. `Clip` is the animation or audio clip the clip asset plays. A clip asset whose type comes from outside the Timeline package (your own `PlayableAsset`) adds its fields as `Properties`, in the [value format](#value-format). The same goes for a marker. A signal emitter adds `Signal`, plus `Retroactive` and `EmitOnce` when they are set. `Markers` at the top level are the timeline's own markers, the ones on its marker track. The curves a timeline recorded are clips inside the `.playable` that `AnimationClipExport` reads, and `AssetExport` lists every object in the file through the serializer.

## Bounds

How big a thing is, so that you know how far apart to place it. `Size` and `Center` are in metres, along the world's axes.

`PrefabExport`'s `Bounds` is the box around what the prefab draws when it is placed at position 0 with the rotation and scale it has saved. `Center` is measured from the pivot (the root's position). With `-subtree` it is the box of that part, measured from that part's pivot. `Colliders` inside it is the same box over the solid colliders, 3D and 2D. To place two copies side by side on x without overlap, put their pivots at least `Size[0]` apart.

- Drawn: enabled mesh, skinned mesh and sprite renderers on active objects. The root counts as active even when it is saved inactive (pooled prefabs), and so does the part `-subtree` names.
- Not drawn: particles, trails, lines and 3D text have no fixed size, and UI (`RectTransform`) is sized by its canvas.
- Colliders: enabled Box, Sphere, Capsule, CharacterController, Mesh, Terrain, Box2D, Circle2D, Capsule2D, Polygon2D, Edge2D and Composite2D that are no triggers. Any other type, `WheelCollider` for one, is left out.
- A `MeshCollider` turned against the axes can get a larger box than Unity's, and so can a turned child of an unevenly scaled parent. A 2D `edgeRadius` is counted, `Collider2D.bounds` leaves it out.
- `Colliders` is missing without solid colliders, `Bounds` holds only `Colliders` when nothing is drawn, and it is missing when there is neither.

## ImporterExport

`Importer` names the importer type. `Properties` is every importer field through the serializer (the `.meta` contents), writable with `EditImporter`'s `Properties`. Textures add a `Summary` in `EditImporter`'s `Texture` keys:

```json
"Summary": { "SourceSize": [2048, 2048], "TextureType": "Default", "sRGB": true, "Mipmaps": true, "MaxSize": 2048,
             "Compression": "Compressed", "ReadWrite": false, "Platforms": { "Android": { "MaxSize": 1024, "Format": "ASTC_6x6" } } }
```

`WrapMode` is the first direction. `WrapModeV` and `WrapModeW` appear only when they differ from it.

A sheet (`SpriteMode` `Multiple`) also has `Sprites`, each with `Name`, `Rect`, `Pivot` and `Border`, in the form [`Texture.Sprites`](Edit.md#sprite-sheets) takes back. `-full` lists their ids in `Properties`.

Audio files add one in `EditImporter`'s [`Audio`](Edit.md#audio) keys:

```json
"Summary": { "ForceToMono": false, "Normalize": true, "LoadInBackground": false, "Ambisonic": false, "LoadType": "Streaming",
             "Preload": false, "Compression": "Vorbis", "Quality": 0.7, "SampleRateSetting": "PreserveSampleRate",
             "Platforms": { "Android": { "LoadType": "CompressedInMemory", "Preload": true, "Compression": "ADPCM",
                                         "Quality": 1, "SampleRateSetting": "PreserveSampleRate" } } }
```

`SampleRate` appears with `OverrideSampleRate`.

Models add one with scale, animation, mesh and material import settings, the clip list, [`Bounds`](#bounds) of the whole model, and `Meshes`, the meshes the import made:

```json
"Bounds": { "Size": [0.9, 1.8, 0.4], "Center": [0, 0.9, 0] },
"Meshes": [ { "Name": "Hero_Body", "Vertices": 8124, "Triangles": 12006, "SubMeshes": 2, "BlendShapes": 14, "Bones": 52,
              "Bounds": { "Size": [0.9, 1.6, 0.35], "Center": [0, 0.8, 0] } } ]
```

A mesh's `Bounds` is its own box (`mesh.bounds`), before the position, rotation and scale of the object that holds it. The model's `Bounds` has those applied.

`Clips` lists the clips set by hand. While it is empty, Unity makes a clip of each take in the file, and `DefaultClips` lists those with the same fields.

Triangles come from the index counts (a quad is two), so they need no Read/Write. `Bones` is the number of bind poses, 0 on a mesh that is not skinned.

## AssetReferenceExport

`Dependencies` (direct), `ReferencedBy` (direct, assets under `-scandir`), and with `-recursive` `DependenciesRecursive` and `ReferencedByRecursive`. Unity keeps only the forward direction, so the run indexes every asset under `-scandir` once; on a large project give a narrower `-scandir` when you can.

## TypeCatalogExport

```json
{ "Types": [ { "Name": "Rigidbody", "FullName": "UnityEngine.Rigidbody", "Kind": "Component",
    "Properties": [ { "Path": "m_Mass", "Kind": "Float", "Type": "float", "Default": 1 },
                    { "Path": "m_Interpolate", "Kind": "Enum", "Type": "Enum", "Options": ["None", "Interpolate", "Extrapolate"], "Default": "None" } ] } ] }
```

Up to 40 types, exact name matches first. Struct fields are listed under `Fields`, three levels deep. A type Unity cannot make, such as an abstract one, has `Error` instead of `Properties`.
