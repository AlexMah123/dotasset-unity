# Import

Builds new assets from a spec. Changing existing assets is [Edit](Edit.md), moving and deleting is [Migrate](Migrate.md).

## CreateAsset

```bash
python dotasset.py CreateAsset --args '-spec="C:/temp/create.json"'
```

Import writes without `-apply` (it is accepted and ignored): creating is not destructive, and an existing path is never overwritten. It is skipped with a warning and counted under `already existed`.

The arguments are `-spec=<path>` and `-atomic`: when one entry fails, what the run already created is removed again.

Entries run in order, so a later entry can use what an earlier one created. Each entry is all or nothing: a failing entry leaves no file behind and the run continues with the next. Folders that a `Path` needs are created. A path under `ProjectSettings/` is refused (exit 2).

```json
{
  "Assets": [
    { "Kind": "Folder", "Path": "Assets/Data/Items" },

    { "Kind": "ScriptableObject", "Type": "ItemDefinition", "Path": "Assets/Data/Items/Sword.asset",
      "Properties": { "displayName": "Sword", "damage": 12, "icon": "Assets/UI/sword.png" } },

    { "Kind": "Material", "Path": "Assets/Materials/Rust.mat", "Shader": "Universal Render Pipeline/Lit",
      "Properties": { "_BaseColor": "#8A4B2A", "_Smoothness": 0.2, "_BaseMap": "Assets/Textures/Rust.png" },
      "EnableKeywords": ["_NORMALMAP"] },

    { "Kind": "Material", "Path": "Assets/Materials/RustDark.mat", "Parent": "Assets/Materials/Rust.mat",
      "Properties": { "_BaseColor": "#3A2010" } },

    { "Kind": "Prefab", "Path": "Assets/Prefabs/Crate.prefab", "Root": "Crate",
      "Components": [ "BoxCollider", { "Type": "Rigidbody", "Properties": { "m_Mass": 5 } } ],
      "Ops": [
        { "Op": "AddGameObject", "Parent": "Crate", "Name": "Mesh", "Components": ["MeshFilter", "MeshRenderer"] },
        { "Op": "Set", "Path": "Crate/Mesh", "Component": "MeshRenderer",
          "Properties": { "m_Materials": ["Assets/Materials/Rust.mat"] } }
      ] },

    { "Kind": "PrefabVariant", "Path": "Assets/Prefabs/HeavyCrate.prefab", "Base": "Assets/Prefabs/Crate.prefab",
      "Ops": [ { "Op": "Set", "Path": "HeavyCrate", "Component": "Rigidbody", "Properties": { "m_Mass": 50 } } ] },

    { "Kind": "AnimationClip", "Path": "Assets/Anim/DoorOpen.anim", "FrameRate": 30,
      "Ops": [ { "Op": "SetCurve", "Path": "Panel", "Type": "Transform", "Property": "m_LocalPosition.y",
                 "Keys": [ { "Time": 0, "Value": 0 }, { "Time": 0.5, "Value": 2 } ] } ] },

    { "Kind": "AnimatorController", "Path": "Assets/Anim/Door.controller",
      "Ops": [
        { "Op": "AddParameter", "Name": "Open", "Type": "Bool" },
        { "Op": "AddState", "Path": "Closed", "Motion": "Assets/Anim/DoorClosed.anim", "Default": true },
        { "Op": "AddState", "Path": "Opened", "Motion": "Assets/Anim/DoorOpen.anim" },
        { "Op": "AddTransition", "From": "Closed", "To": "Opened", "Conditions": [ { "Parameter": "Open", "Mode": "If" } ] }
      ] },

    { "Kind": "Scene", "Path": "Assets/Scenes/Sandbox.unity", "Setup": "Default", "AddToBuild": true,
      "Ops": [ { "Op": "AddPrefabInstance", "Prefab": "Assets/Prefabs/Crate.prefab", "Name": "Crate" } ] }
  ]
}
```

| Kind | Keys |
| --- | --- |
| `Folder` | `Path` |
| `ScriptableObject` | `Type` (class name, full name, or the `.cs` path), `Properties`, `ArrayOps` ([value format](Export.md#value-format)) |
| `Material` | `Shader` (name or shader asset path; default: the render pipeline's default material shader, `Standard` without one), and every [EditMaterial](Edit.md#editmaterial) key: `Parent`, `Properties`, `EnableKeywords`, `DisableKeywords`, `RenderQueue`, ... |
| `Prefab` | `Root` (the root's name while the ops run, default the file name; Unity names a saved prefab's root after its file, so keep them equal), `RectTransform: true` for UI, `Components` (type names, or `{Type, Properties}`), `Ops` ([hierarchy ops](Edit.md#hierarchy-ops)) |
| `PrefabVariant` | `Base` (prefab or model), `Ops`. The variant's root is named after the file |
| `AnimatorController` | `Ops` ([controller ops](Edit.md#editanimatorcontroller)) |
| `AnimationClip` | `FrameRate`, `Legacy` (`true` for the legacy Animation component), `Settings` and `Ops` ([clip ops](Edit.md#editanimationclip)). The path ends in `.anim`. The clip is filled before it is written, so a failed op leaves no file |
| `Scene` | `Setup`: `Empty` (default) or `Default` (camera and light), in any case, anything else fails the entry, `Ops` (hierarchy ops, `Parent` omitted means a scene root), `AddToBuild` (appends it to the Build Settings scene list, `UndoRun` takes it out again) |

Paths must be under `Assets/`. Every entry's `Kind`, `Path` and keys are checked before anything is created, and a mistake in any entry is refused with exit 2, so a misspelt `Propeties` cannot be dropped silently and a bad third entry leaves the first two uncreated. A path with a `.` or `..` segment, or starting `assets/` in the wrong case, is refused too.

A value of the wrong type or shape (`"AddToBuild": "yes"`, `"SiblingIndex": "last"`, `"Components": "BoxCollider"`) fails its entry with a message naming the key, and nothing of that entry is created. The other entries still run. The accepted forms are the ones in [Edit.md](Edit.md).

## Slice a sprite sheet

Slicing changes import settings, so it is an [EditImporter](Edit.md#editimporter) spec and needs `-apply`. For a texture that is not sliced yet, with two 32 by 32 frames side by side:

```json
{
  "Targets": [
    {
      "AssetPath": "Assets/Art/Hero.png",
      "Texture": { "TextureType": "Sprite", "SpriteMode": "Multiple" },
      "Properties": {
        "m_SpriteSheet.m_Sprites": [
          { "m_Name": "walk_0", "m_Rect": [0, 0, 32, 32], "m_Alignment": 9, "m_Pivot": [0.5, 0] },
          { "m_Name": "walk_1", "m_Rect": [32, 0, 32, 32], "m_Alignment": 9, "m_Pivot": [0.5, 0] }
        ]
      }
    }
  ]
}
```

`m_Rect` is `[x, y, width, height]` in pixels from the bottom left corner. `m_Alignment` `9` takes the pivot from `m_Pivot`, here bottom center, as fractions of the frame. Unity gives each sprite its ids.

This is for the first slicing. A sheet that already has sprites needs the ids of each, see [EditImporter](Edit.md#editimporter).

## Exit codes

| Code | Meaning |
| --- | --- |
| 0 | every entry created or already existed |
| 1 | at least one entry failed, the others were created (with `-atomic` they are removed again) |
| 2 | the spec could not be read, or has an unknown key |

The wrapper can also return 4, unknown: it lost track of a run that could still write. See [AI-Guide.md](AI-Guide.md#reading-results).
