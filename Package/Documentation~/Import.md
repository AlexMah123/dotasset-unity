# Import

Builds new assets from a spec. Changing existing assets is [Edit](Edit.md), moving and deleting is [Migrate](Migrate.md).

## CreateAsset

```bash
python dotasset.py CreateAsset --args '-spec="C:/temp/create.json"'
```

Import writes without `-apply` (it is accepted and ignored): creating is not destructive, and an existing path is never overwritten, except a prefab or a font asset with `-rebuild`. It is skipped with a warning and counted under `already existed`.

The arguments are `-spec=<path>` and `-atomic`: when one entry fails, what the run already created is removed again.
`-rebuild` builds a [prefab](#build-a-prefab-again) or a [font asset](#build-a-font-asset-again) that exists again from its entry.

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
| `Native` | `Type` (one of the [native types](#native-types)), `Properties`, `ArrayOps`, as for `ScriptableObject` |
| `Material` | `Shader` (name or shader asset path; default: the render pipeline's default material shader, `Standard` without one), and every [EditMaterial](Edit.md#editmaterial) key: `Parent`, `Properties`, `EnableKeywords`, `DisableKeywords`, `RenderQueue`, ... |
| `Prefab` | `Root` (the root's name while the ops run, default the file name; Unity names a saved prefab's root after its file, so keep them equal), `RectTransform: true` for UI, `Components` (type names, or `{Type, Properties}`), `Ops` ([hierarchy ops](Edit.md#hierarchy-ops)) |
| `PrefabVariant` | `Base` (prefab or model), `Ops`. The variant's root is named after the file |
| `AnimatorController` | `Ops` ([controller ops](Edit.md#editanimatorcontroller)) |
| `AnimationClip` | `FrameRate`, `Legacy` (`true` for the legacy Animation component), `Settings` and `Ops` ([clip ops](Edit.md#editanimationclip)). The path ends in `.anim`. The clip is filled before it is written, so a failed op leaves no file |
| `Scene` | `Setup`: `Empty` (default) or `Default` (camera and light), in any case, anything else fails the entry, `Ops` (hierarchy ops, `Parent` omitted means a scene root), `AddToBuild` (appends it to the Build Settings scene list, `UndoRun` takes it out again). In an open editor that shows only an Untitled scene without unsaved changes, that scene makes room for the run and an Untitled scene comes back after it. With unsaved changes, or next to other scenes, the entry fails, open a saved scene with `--open-scene` first (`--force` discards the changes) |
| `FontAsset` | `Font` (a `.ttf` or `.otf`), `Characters`, `AtlasSize`, `Padding`, `PointSize`, `Fallbacks`, see [TextMeshPro fonts](#textmeshpro-fonts). The path ends in `.asset` |

Paths must be under `Assets/`. Every entry's `Kind`, `Path` and keys are checked before anything is created, and a mistake in any entry is refused with exit 2, so a misspelt `Propeties` cannot be dropped silently and a bad third entry leaves the first two uncreated. A path with a `.` or `..` segment, or starting `assets/` in the wrong case, is refused too.

A value of the wrong type or shape (`"AddToBuild": "yes"`, `"SiblingIndex": "last"`, `"Components": "BoxCollider"`) fails its entry with a message naming the key, and nothing of that entry is created. The other entries still run. The accepted forms are the ones in [Edit.md](Edit.md).

## Change what a spec made

`CreateAsset` builds an asset once. Run again with a changed spec, it skips the asset, because the path exists. The ops of the spec cannot be run on the asset either, since ops that add would [add a second time](Edit.md#runs). There are three ways:

- **Build it again** with `-rebuild`, for a [prefab](#build-a-prefab-again) or a [font asset](#build-a-font-asset-again). The GUID stays, and the links into the asset hold.
- **Change it in place** with [`EditPrefab`](Edit.md#editprefab) or [`EditScene`](Edit.md#editscene). The GUID stays, and so does every reference to the asset. This is the way for anything that something else uses.
- **Delete and create.** `DeleteAsset`, then `CreateAsset` with the changed spec. The new asset has a new GUID, so every scene, prefab and field that used the old one has lost it. This works when a spec builds those users too. Delete them all in one `DeleteAsset` run, then create them all again, the prefabs before the scene. `DeleteAsset` refuses a scene in the build list, and an asset that anything else still uses. Read what its dry run lists before you add `-force`.

Keep the spec, or the script that writes it, in version control when you mean to build the asset again.

### Build a prefab again

```bash
python dotasset.py CreateAsset --args '-spec="C:/temp/crate.json" -rebuild'
```

With `-rebuild`, an entry of `Kind` `Prefab` whose file exists is built from the spec like a new one and replaces what the file held. Say the spec in `crate.json` made the prefab, and now the mass is 8 instead of 5:

```json
{ "Assets": [
  { "Kind": "Prefab", "Path": "Assets/Prefabs/Crate.prefab", "Root": "Crate",
    "Components": [ "BoxCollider", { "Type": "Rigidbody", "Properties": { "m_Mass": 8 } } ],
    "Ops": [ { "Op": "AddGameObject", "Parent": "Crate", "Name": "Mesh", "Components": ["MeshFilter", "MeshRenderer"] } ] }
] }
```

Only the mass changes in the file. The spec needs every op that makes the prefab, not only the new ones.

**Kept:** the GUID, and the local ID of every GameObject and component that is in the same place before and after. So instances in scenes, variants with their overrides, and fields that name a component inside the prefab still work. The same place means the same path, for siblings of one name also the same order, and for components the same type and order.

**Lost:** everything the spec does not name. **Changes made by hand in the prefab, or by `EditPrefab`, are gone after a rebuild**, put them into the spec first. `UndoRun` brings the old prefab back.

The log warns, by path, about every link that may break:

| Warning | What it means |
| --- | --- |
| `gone, the spec does not name them: Crate/Lid` | Removed, with everything below it. A renamed or moved child counts as removed and new. To keep its links, rename or move it with `EditPrefab` first (`Rename`, `Reparent`), then rebuild from a spec that has it in the new place |
| `Crate/Lid has a new ID` | Something is still there under that path, but it is another thing: a nested prefab in place of a plain GameObject, or an instance of another prefab |
| `Crate had 3 children named Peg, now 2` | They keep their IDs in order. When the first one was removed, a link to it now means the next one. Different names avoid this |

A spec that changes nothing leaves the file alone, "the values are already there, not saved". An entry that fails leaves the old prefab as it was. An entry also fails for a prefab that is open in Prefab Mode or has unsaved changes, for a variant, and for a file another program holds. Only prefabs and [font assets](#build-a-font-asset-again) are built again, other kinds are skipped as without `-rebuild`, change those in place. The project must save its assets as text (Asset Serialization Mode `Force Text`), otherwise the run is refused (exit 2). The last line counts `rebuilt` and `unchanged` assets on their own.

## Native types

`Native` makes Unity's own asset types. The path must end in the type's extension, a different one is refused (exit 2).

| Type | Extension |
| --- | --- |
| `PhysicsMaterial` | `.physicMaterial` |
| `PhysicsMaterial2D` | `.physicsMaterial2D` |
| `RenderTexture` | `.renderTexture` |
| `CustomRenderTexture` | `.asset` |
| `TerrainLayer` | `.terrainlayer` |
| `AvatarMask` | `.mask` |
| `AnimatorOverrideController` | `.overrideController` |
| `LightingSettings` | `.lighting` |
| `ShaderVariantCollection` | `.shadervariants` |
| `Flare` | `.flare` |

`PhysicMaterial` and `PhysicsMaterial` mean the same on every Unity version. Write its fields without the `m_` prefix (`dynamicFriction`, `bounciness`): Unity 2022.3 names them so, Unity 6 has the prefix, and only the short form works on both. Any other type is refused (exit 2): a ScriptableObject type takes `Kind` `ScriptableObject`, materials, clips and controllers have their own kinds. Properties are written before the file exists, so a failed value leaves nothing. A `RenderTexture` starts as 256 by 256 with a 24 bit depth buffer, `m_Width` and `m_Height` change its size.

```json
{
  "Assets": [
    { "Kind": "Native", "Type": "PhysicsMaterial", "Path": "Assets/Physics/Ice.physicMaterial", "Properties": { "dynamicFriction": 0.02 } },
    { "Kind": "Native", "Type": "RenderTexture", "Path": "Assets/UI/Minimap.renderTexture", "Properties": { "m_Width": 512, "m_Height": 512 } },
    { "Kind": "AnimationClip", "Path": "Assets/Anim/Walk.anim" },
    { "Kind": "AnimationClip", "Path": "Assets/Anim/OrcWalk.anim" },
    { "Kind": "AnimatorController", "Path": "Assets/Anim/Enemy.controller",
      "Ops": [ { "Op": "AddState", "Path": "Walk", "Motion": "Assets/Anim/Walk.anim" } ] },
    { "Kind": "Native", "Type": "AnimatorOverrideController", "Path": "Assets/Anim/Orc.overrideController",
      "Properties": { "m_Controller": "Assets/Anim/Enemy.controller",
        "m_Clips": [ { "m_OriginalClip": "Assets/Anim/Walk.anim", "m_OverrideClip": "Assets/Anim/OrcWalk.anim" } ] } }
  ]
}
```

A `PanelSettings` is a `ScriptableObject`, not a native type. When one is created, Unity adds `Assets/UI Toolkit/UnityThemes` by itself.

### Post-processing effects

An effect of a volume profile is a `ScriptableObject` too. Make it as an asset of its own and name it in the profile's `components`. A value counts only with its `m_OverrideState` on:

```json
{ "Assets": [
  { "Kind": "ScriptableObject", "Type": "UnityEngine.Rendering.Universal.Bloom", "Path": "Assets/Settings/EveningBloom.asset",
    "Properties": { "active": true, "intensity": { "m_OverrideState": true, "m_Value": 1.5 } } },
  { "Kind": "ScriptableObject", "Type": "UnityEngine.Rendering.VolumeProfile", "Path": "Assets/Settings/Evening.asset",
    "Properties": { "components": ["Assets/Settings/EveningBloom.asset"] } }
] }
```

For a profile that exists, `EditAsset` adds the effect: `"ArrayOps": [ { "Property": "components", "Append": "Assets/Settings/EveningBloom.asset" } ]`. A profile holds one effect of each type. Unity's own Add Override keeps the effect inside the profile's file, `AssetExport` lists those as sub-assets and `EditAsset` changes them with `Sub`.

## TextMeshPro fonts

`FontAsset` makes the font asset a TextMeshPro text needs out of a font file, as Window > TextMeshPro > Font Asset Creator does. Only `Font` is needed:

```json
{
  "Assets": [
    { "Kind": "FontAsset", "Path": "Assets/Fonts/Digits SDF.asset", "Font": "Assets/Fonts/Title.ttf",
      "Characters": "0123456789", "AtlasSize": 256, "Padding": 5, "PointSize": 40 },
    { "Kind": "FontAsset", "Path": "Assets/Fonts/Title SDF.asset", "Font": "Assets/Fonts/Title.ttf",
      "Fallbacks": ["Assets/Fonts/Digits SDF.asset"] }
  ]
}
```

| Key | Value |
| --- | --- |
| `Characters` | The characters to put in, taken as they are: a text with spaces needs the space too. Default: printable ASCII, Latin-1, dashes, curly quotes, ellipsis, bullet and euro |
| `AtlasSize` | Width and height of the atlas in pixels, a power of two from 8 to 8192. Default 1024 |
| `Padding` | Pixels around each character, 0 to 64. Outlines and glows need the room. Default 9 |
| `PointSize` | Left out or 0: the largest size at which all characters fit on the one atlas, found by trying sizes. Given: that size, and the entry fails when they do not fit |
| `Fallbacks` | Font assets to look in for characters this one does not have |

The result is static: it holds these characters and no others, in one atlas (`SDFAA`), and the font file does not go into the build. Atlas and material are stored inside the asset. Characters the font does not have are named in one warning, and the entry still succeeds. A font whose import settings have Include Font Data off fails.

It needs TextMeshPro (`com.unity.textmeshpro` on Unity 2022.3, part of `com.unity.ugui` 2.0 on Unity 6) and its own assets in the project, imported once with Window > TextMeshPro > Import TMP Essential Resources. Without either the spec is refused (exit 2) with the reason. An existing font asset is skipped, unless you add `-rebuild`.

### Build a font asset again

To add characters to a font, put them into the spec and run it with `-rebuild`:

```bash
python dotasset.py CreateAsset --args '-spec="C:/temp/fonts.json" -rebuild'
```

The font asset is made from its entry as a new one is, and replaces what the file held. **Kept:** the GUID, and the local ID of the font asset, its atlas and its material. So texts, prefabs, scenes, fallback lists and material preset files that point to them hold. The log line counts the characters `added` and `gone`: a character that is no longer in `Characters` is gone. An entry without `Characters` gets the default set.

**Lost:** everything the spec does not name. The log warns by name about:

| Warning | What it means |
| --- | --- |
| `set by hand and now lost` | Values of the built-in material (outline, glow, shader, keywords), style weights and spacings, the font weight table, line measures, fallbacks the spec does not list |
| `gone: ...` | Other objects in the file, such as further atlas textures or a second material. References to them break |
| `material presets still hold the old _GradientScale, ...` | The padding or atlas size changed. The named `.mat` files draw from this atlas and keep the old values, set them to those of the built-in material with `EditMaterial` |

Glyphs and glyph pairs changed by hand are lost without a warning. `UndoRun` brings the old file back.

A spec that changes nothing leaves the file alone, "the values are already there, not saved". The scale ratios TextMeshPro writes into a material as it draws do not count. An entry that fails leaves the old file as it was. An entry also fails for an asset that is no TextMeshPro font asset, for one with unsaved changes, for a file another program holds, and for a dynamic font asset, which would become static. To do that on purpose, first set `m_AtlasPopulationMode` to `0` with `EditAsset`. The project must save its assets as text (Asset Serialization Mode `Force Text`).

## Slice a sprite sheet

Slicing changes import settings, so it is an [EditImporter](Edit.md#sprite-sheets) spec and needs `-apply`. For frames of 32 by 32 pixels:

```json
{
  "Targets": [
    {
      "AssetPath": "Assets/Art/Hero.png",
      "Texture": {
        "TextureType": "Sprite", "SpriteMode": "Multiple",
        "Sprites": { "Grid": { "CellSize": [32, 32] }, "Name": "walk_{0}", "Pivot": [0.5, 0] }
      }
    }
  ]
}
```

The cells count from the top left, row by row: `walk_0`, `walk_1` and so on. The pivot is the bottom centre, as fractions of the frame. Run it again when the image grew by rows at the bottom, sprites in use keep their ids. For frames of different sizes give a list with a `Rect` each, see [Sprite sheets](Edit.md#sprite-sheets).

## Models from Blender

Unity imports a model from its file, no run creates one. An FBX with Blender's default export settings arrives turned -90 degrees around X and at scale 100. Export it with these settings, and it arrives upright at scale 1:

```python
bpy.ops.export_scene.fbx(filepath="C:/Game/Assets/Models/Hero.fbx", apply_scale_options="FBX_SCALE_ALL", bake_space_transform=True)
```

In the export window they are Apply Scalings: FBX All, and Apply Transform. `PrefabExport` on the model shows the rotation and scale it arrived with.

To give a model your own materials, remap them by the names they have in the model, which `PrefabExport` shows under `m_Materials`. `EditImporter` writes the whole list, so keep the entries that `ImporterExport` already lists:

```json
{ "Targets": [ { "AssetPath": "Assets/Models/Hero.fbx", "Properties": { "m_ExternalObjects": [
  { "first": { "type": "UnityEngine:Material", "assembly": "UnityEngine.CoreModule", "name": "Wood" },
    "second": "Assets/Materials/Red.mat" } ] } } ] }
```

After a model was exported again, run `AuditMissingReference`: it reports a mesh, material or clip that prefabs and scenes used and that was renamed or removed. It does not report an override on an object that is gone from the model. A material that was renamed needs its entry in the list again.

## Exit codes

| Code | Meaning |
| --- | --- |
| 0 | every entry created, rebuilt or already existed |
| 1 | at least one entry failed, the others were created (with `-atomic` they are removed again) |
| 2 | the spec could not be read, or has an unknown key |

The wrapper can also return 4, unknown: it lost track of a run that could still write. See [AI-Guide.md](AI-Guide.md#reading-results).
