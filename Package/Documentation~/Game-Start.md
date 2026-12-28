# Start a game: from nothing to a project an agent can work in

This page takes you from an empty folder to a Unity 6.7 project (URP) with DotAsset, text on screen, controls, a passing test and a Windows build. You never need a Unity window. It is written for an AI agent, or a developer at a command line, on Windows.

Do the steps in order. Each one shows the command, what it prints when it works, and what to do when it does not. The seconds are from one run on a six-core PC on 2026-12-23, with Unity CLI 1.4.0. All steps together took about five minutes of commands.

How to read the commands:

- They work the same in PowerShell and in Git Bash. Write `curl.exe`, not `curl`.
- From step 3 on, run everything from the project folder.
- `MyGame` is the example name. Put your own name in its place.
- Give the first command that starts Unity a time limit of 10 minutes. The others need two.
- Only one Unity can have the project open. This page says when to start one and when to close it.

## What the owner does once

An agent cannot do these, or must not do them alone. Ask the owner when a check in step 1 fails.

- Sign in to Unity Hub, so that the computer has a Unity licence.
- Install the Unity editor 6000.7.1f1. Windows may ask for permission.
- Accept the Unity Editor terms for that version.
- Install [Git](https://git-scm.com), [Python](https://www.python.org) 3.8 or newer, and the [Unity CLI](https://unity.com/blog/meet-the-unity-cli).

## 1. Check the computer (5 s)

```bash
git --version
python --version
unity --version
unity editors --installed
unity license status
unity terms status 6000.7.1f1
```

| Command | Works when it prints | If not |
| :-- | :-- | :-- |
| `git --version` | `git version ...` | The owner installs Git |
| `python --version` | `Python 3.8` or newer | It prints "Python was not found", prints nothing or hangs: that is a Microsoft Store shortcut, not Python. Use the full path of a real `python.exe` in place of `python` on this whole page. If there is none, the owner installs Python |
| `unity --version` | `1.4.0` or newer | Try `unity.exe` in `%LOCALAPPDATA%\Unity\bin`. If it is there, add that folder to PATH |
| `unity editors --installed` | a line with `6000.7.1f1` | The owner installs that editor |
| `unity license status` | a line such as `Unity Personal` | The owner signs in to Unity Hub |
| `unity terms status 6000.7.1f1` | `accepted` | The owner accepts the terms |

## 2. Create the project (70 s)

Run this in the folder that shall hold the project folder:

```bash
unity projects create MyGame --editor-version 6000.7.1f1 --template 3d --no-cloud --output-dir . --non-interactive --format json
```

It prints JSON with `"success": true` and `"template": "com.unity.template.urp-blank"`. Then go into the folder:

```bash
cd MyGame
```

- `--output-dir .` matters. Without it the project goes to the folder set in Unity Hub, and the command fails with `Cannot write to parent directory` if that folder is missing.
- `--no-cloud` matters. Without it a signed-in CLI links the project to a new Unity Cloud project.
- The CLI also adds `com.unity.pipeline`, which lets later steps talk to Unity, and Cinemachine.

## 3. Git and the project's rules (2 s)

Three files belong in the project folder: `.gitignore`, `CLAUDE.md` (the rules for agents that work on the game) and `.gitattributes`. If you have this page as a file, copy the first two from the folder `GameTemplate` next to it: `gitignore.txt` becomes `.gitignore`, `CLAUDE.md` keeps its name. Otherwise download the two:

```bash
curl.exe -fsSL -o .gitignore https://raw.githubusercontent.com/AlexMah123/dotasset-unity/v1.1.1/Package/Documentation~/GameTemplate/gitignore.txt
curl.exe -fsSL -o CLAUDE.md https://raw.githubusercontent.com/AlexMah123/dotasset-unity/v1.1.1/Package/Documentation~/GameTemplate/CLAUDE.md
```

They print nothing when they work. Check that both files exist.

Write the third, `.gitattributes`, yourself. It keeps Unity's files with the line endings it writes, and puts large files into Git LFS. Set it up before the first commit: GitHub refuses a file over 100 MB, and moving a file to LFS later rewrites the history.

```
* text=auto eol=lf
*.fbx filter=lfs diff=lfs merge=lfs -text
*.blend filter=lfs diff=lfs merge=lfs -text
*.png filter=lfs diff=lfs merge=lfs -text
*.jpg filter=lfs diff=lfs merge=lfs -text
*.psd filter=lfs diff=lfs merge=lfs -text
*.wav filter=lfs diff=lfs merge=lfs -text
*.mp3 filter=lfs diff=lfs merge=lfs -text
*.ogg filter=lfs diff=lfs merge=lfs -text
```

Then make the first commit:

```bash
git init -b main
git lfs install
git add -A
git commit -m "New Unity project"
```

- `git: 'lfs' is not a git command`: the owner installs [Git LFS](https://git-lfs.com).
- A run writes over a file that LFS locking made read-only, so lock a file before a run changes it.
- `Library` must not be in the commit. If it is, `.gitignore` was missing: run `git rm -r -q --cached Library` and commit again.
- `Please tell me who you are`: Git has no name and email yet. Ask the owner which to use.

## 4. Add the packages (1 s)

Open `Packages/manifest.json` as text and add these two lines at the top of `dependencies`, right after `"dependencies": {`:

```
"com.alexmah.dotasset": "https://github.com/AlexMah123/dotasset-unity.git?path=/Package#v1.1.1",
"com.unity.test-framework": "1.9.0",
```

`#v1.1.1` pins DotAsset to that release. `1.9.0` is the test framework that comes with Unity 6000.7.1f1. `com.unity.pipeline` must be in the list already. If it is not, add `"com.unity.pipeline": "1.2.0",` the same way.

## 5. Get the wrapper and the skill (1 s)

`dotasset.py` is the command you call. `SKILL.md` tells an agent how.

```bash
curl.exe -fsSL -o dotasset.py https://raw.githubusercontent.com/AlexMah123/dotasset-unity/v1.1.1/Package/Scripts~/dotasset.py
curl.exe -fsSL --create-dirs -o .claude/skills/dotasset/SKILL.md https://raw.githubusercontent.com/AlexMah123/dotasset-unity/v1.1.1/Package/Documentation~/SKILL.md
```

Both print nothing when they work. Read `.claude/skills/dotasset/SKILL.md` now: a session that is already running does not load a new skill by itself. Both files belong in Git.

## 6. First run (60 s)

`CLAUDE.md` tells every agent to add `--caller <your name>` to each `dotasset.py` call. Do that with every `dotasset.py` command on this page, which leaves it out to keep the lines short. The same caller then has to close what it started.

```bash
python dotasset.py --list
```

This starts Unity without a window, downloads the package and imports the project, about 45 seconds. It prints one line per run, for example `Edit	EditPrefab	...`, and ends with `CommandCatalogExport succeeded`. From now on use `--agent` for short output: `exit 0 ...` means it worked.

If it fails with a Git error, the package could not be downloaded: check the line from step 4 and the network.

Next, save the template's render settings once in the format of this Unity version:

```bash
python dotasset.py ResaveAsset Assets/Settings --args "-apply" --agent
```

It prints `exit 0 ResaveAsset succeeded`. Without this, Unity changes those files in memory each time it starts. DotAsset takes that for unsaved work, and then does not import the scripts you write later.

## 7. Check that assets are saved as text (1 s)

```bash
git grep -n m_SerializationMode -- ProjectSettings/EditorSettings.asset
```

It prints `m_SerializationMode: 2`. 2 is Force Text, which the template sets. For any other number, save this as `Specs/text.json`:

```json
{ "Targets": [ { "AssetPath": "ProjectSettings/EditorSettings.asset", "Properties": { "m_SerializationMode": 2 } } ] }
```

and run `python dotasset.py EditProjectSettings --args "-spec=Specs/text.json -apply" --agent`.

## 8. Make text work (15 s)

Text on screen uses TextMeshPro, which needs a font and settings in `Assets`. The template does not have them, and Unity would ask for them in a window. Import them like this:

```bash
python dotasset.py --serve
unity command script eval --code 'TMPro.TMP_PackageResourceImporter.ImportResources(true, false, false); return 1;'
python dotasset.py AssetExport "Assets/TextMesh Pro/Resources/TMP Settings.asset" --agent
python dotasset.py --quit
```

1. `--serve` starts a Unity without a window that stays up. It ends with `the host is ready`.
2. The second command prints `1`.
3. The third prints `exit 0 AssetExport succeeded`. If it says `no asset at`, wait five seconds and repeat it.
4. `--quit` ends with `the project is free`.

### Clean what the template brings (30 s, optional)

`AuditMissingReference` and `AuditMaterial` find things in the untouched template: 9 scripts that do not exist in `DefaultVolumeProfile.asset`, 8 references to nothing in `PC_Renderer.asset` and `TMP Settings.asset`, and leftover values in two TextMeshPro materials. They are Unity's, not yours. Clean them once, and a later finding is about your game.

Save this as `Specs/template.json`:

```json
{
  "Targets": [
    { "AssetPath": "Assets/Settings/PC_Renderer.asset",
      "Properties": {
        "probeVolumeResources.probeVolumeDebugShader": null,
        "probeVolumeResources.probeVolumeFragmentationDebugShader": null,
        "probeVolumeResources.probeVolumeOffsetDebugShader": null,
        "probeVolumeResources.probeVolumeSamplingDebugShader": null,
        "probeVolumeResources.probeSamplingDebugMesh": null,
        "probeVolumeResources.probeSamplingDebugTexture": null,
        "probeVolumeResources.probeVolumeBlendStatesCS": null
      } },
    { "AssetPath": "Assets/TextMesh Pro/Resources/TMP Settings.asset",
      "Properties": { "m_defaultSpriteAsset": null } }
  ]
}
```

And this as `Specs/template-materials.json`:

```json
{
  "Targets": [
    { "AssetPath": "Assets/TextMesh Pro/Resources/Fonts & Materials/LiberationSans SDF - Drop Shadow.mat",
      "RemoveStaleProperties": true },
    { "AssetPath": "Assets/TextMesh Pro/Resources/Fonts & Materials/LiberationSans SDF - Outline.mat",
      "RemoveStaleProperties": true }
  ]
}
```

```bash
python dotasset.py RemoveMissingScripts Assets/Settings/DefaultVolumeProfile.asset --args "-apply" --agent
python dotasset.py EditAsset --args "-spec=Specs/template.json -apply" --agent
python dotasset.py EditMaterial --args "-spec=Specs/template-materials.json -apply" --agent
python dotasset.py AuditMissingReference --agent
python dotasset.py AuditMaterial --agent
```

Every one prints `exit 0`. An audit that finds something prints `exit 3`.

## 9. Controls

`Assets/InputSystem_Actions.inputactions` is ready to use. Its map `Player` has Move, Look, Attack, Interact, Crouch, Jump, Previous, Next and Sprint, for keyboard and mouse, gamepad and more. In a script: `InputSystem.actions.FindAction("Player/Jump")`.

No DotAsset run edits this file. It is JSON, so edit it as text:

- Keep every `id` that is there. Other files find an action by it.
- A new action needs an entry in `actions` and one in `bindings`, each with a new GUID as `id`.

For example, a pause key. First in the `actions` list of the map `Player`:

```
{
    "name": "Pause",
    "type": "Button",
    "id": "3f6b0c1e-52a7-4d1c-9a55-0c7d1e2f8a41",
    "expectedControlType": "Button",
    "processors": "",
    "interactions": "",
    "initialStateCheck": false
},
```

First in the `bindings` list of the same map:

```
{
    "name": "",
    "id": "b7a4d9e2-1c3f-4e8a-8f60-5d2b7c9e1a34",
    "path": "<Keyboard>/escape",
    "interactions": "",
    "processors": "",
    "groups": "Keyboard&Mouse",
    "action": "Pause",
    "isComposite": false,
    "isPartOfComposite": false
},
```

The test in the next step checks it.

## 10. The daily loop (60 s)

This is how every later change goes: write code, compile, make or change the asset, test.

**a. Write the files.** `Assets/Scripts/Game.asmdef` puts the game's code into an assembly of its own, so that tests can use it:

```json
{
  "name": "Game",
  "references": ["Unity.InputSystem", "Unity.TextMeshPro"]
}
```

`Assets/Scripts/Health.cs`:

```csharp
using UnityEngine;

public class Health : MonoBehaviour
{
    [SerializeField] private int max = 10;

    public int Max => max;

    public int AfterDamage(int damage)
    {
        return Mathf.Max(0, max - damage);
    }
}
```

`Assets/Tests/EditMode/Game.EditModeTests.asmdef`:

```json
{
  "name": "Game.EditModeTests",
  "references": ["Game", "Unity.InputSystem", "UnityEngine.TestRunner", "UnityEditor.TestRunner"],
  "includePlatforms": ["Editor"],
  "overrideReferences": true,
  "precompiledReferences": ["nunit.framework.dll"],
  "autoReferenced": false,
  "defineConstraints": ["UNITY_INCLUDE_TESTS"]
}
```

`Assets/Tests/EditMode/FirstTests.cs`:

```csharp
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.InputSystem;

public class FirstTests
{
    [Test]
    public void CrateLosesHealth()
    {
        GameObject crate = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Crate.prefab");
        Health health = crate.GetComponent<Health>();
        Assert.AreEqual(25, health.Max);
        Assert.AreEqual(20, health.AfterDamage(5));
    }

    [TestCase("Player/Move")]
    [TestCase("Player/Pause")]
    public void ActionHasAKey(string name)
    {
        InputAction action = InputSystem.actions.FindAction(name);
        Assert.IsNotNull(action, name);
        Assert.Greater(action.bindings.Count, 0);
    }
}
```

Specs tell DotAsset what to do. `Specs/crate.json`:

```json
{
  "Assets": [
    { "Kind": "Prefab", "Path": "Assets/Prefabs/Crate.prefab", "Components": ["BoxCollider", "Rigidbody", "Health"] }
  ]
}
```

`Specs/crate-health.json`:

```json
{
  "Targets": [
    { "AssetPath": "Assets/Prefabs/Crate.prefab",
      "Ops": [ { "Op": "Set", "Path": "Crate", "Component": "Health", "Properties": { "max": 25 } } ] }
  ]
}
```

**b. Start Unity and compile.**

```bash
python dotasset.py --serve
unity recompile
```

`unity recompile` prints only the header line `severity code file line column message` and exits 0. Each compile error is one more line, with file and line number, and the exit code is 6.

**c. Create the prefab, change it, look at it.**

```bash
python dotasset.py CreateAsset --args "-spec=Specs/crate.json" --agent
python dotasset.py EditPrefab --args "-spec=Specs/crate-health.json" --agent
python dotasset.py EditPrefab --args "-spec=Specs/crate-health.json -apply" --agent
python dotasset.py PrefabExport Assets/Prefabs/Crate.prefab --agent
```

Every one prints `exit 0`. `CreateAsset` writes at once. The first `EditPrefab` is a dry run and prints `plan: Assets/Prefabs/Crate.prefab [Health on 'Crate'] max: 10 -> 25`. The second writes it. `PrefabExport` prints an `out:` line with a JSON file. Open it: under `Health` it says `"max": 25`.

**d. Take it back, then do it again.** `last` is the last run that wrote something, so use it only right after a write that printed `exit 0`:

```bash
python dotasset.py UndoRun --args "-run=last -apply" --agent
python dotasset.py EditPrefab --args "-spec=Specs/crate-health.json -apply" --agent
```

Without `-apply`, `UndoRun` only prints what it would put back.

**e. Test.**

```bash
unity command test run --mode EditMode
```

It lists three tests with `Passed` and exits 0. A failed test shows its message, and the exit code is 6.

**PlayMode tests.** A PlayMode test plays the game. It needs an assembly of its own, without `includePlatforms`. `Assets/Tests/PlayMode/Game.PlayModeTests.asmdef`:

```json
{
  "name": "Game.PlayModeTests",
  "references": ["Game", "Unity.InputSystem", "UnityEngine.TestRunner", "UnityEditor.TestRunner"],
  "overrideReferences": true,
  "precompiledReferences": ["nunit.framework.dll"],
  "autoReferenced": false,
  "defineConstraints": ["UNITY_INCLUDE_TESTS"]
}
```

A test can press keys for the player. Without a window the game never has the focus and drops the input, so the test changes two settings and puts them back. With only one of the two it fails. `Assets/Tests/PlayMode/PlayTests.cs`:

```csharp
using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;

public class PlayTests
{
    [UnityTest]
    public IEnumerator EscapeIsPause()
    {
        InputSettings settings = InputSystem.settings;
        InputSettings.BackgroundBehavior background = settings.backgroundBehavior;
        InputSettings.EditorInputBehaviorInPlayMode editor = settings.editorInputBehaviorInPlayMode;
        settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
        settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
        Keyboard keyboard = InputSystem.AddDevice<Keyboard>();
        try
        {
            InputAction pause = InputSystem.actions.FindAction("Player/Pause");
            pause.Enable();
            InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.Escape));
            yield return null;
            Assert.IsTrue(pause.IsPressed());
        }
        finally
        {
            InputSystem.RemoveDevice(keyboard);
            settings.backgroundBehavior = background;
            settings.editorInputBehaviorInPlayMode = editor;
        }
    }
}
```

The tests play no sound on your computer. One that measures it with `AudioListener.GetOutputData` needs `DOTASSET_SILENT=0` in the environment.

With Unity up, a PlayMode run has to be started and then asked for:

```bash
unity recompile
unity command test run --mode PlayMode --async-tests
unity command test status
```

The second command returns at once and prints a line starting with `operation:`. Without `--async-tests` it is refused. Repeat the third every few seconds: it prints `status: running`, then `status: completed` with the results. It exits 6 when a test failed. With Unity closed, `unity test --mode PlayMode` runs them in one command and exits 0, or 8 when one fails.

**f. Put a word on the screen.** `Specs/label.json`:

```json
{
  "Targets": [
    { "AssetPath": "Assets/Scenes/SampleScene.unity",
      "Ops": [
        { "Op": "AddGameObject", "Name": "Screen", "Components": ["Canvas", "UnityEngine.UI.CanvasScaler"] },
        { "Op": "Set", "Path": "Screen", "Component": "Canvas", "Properties": { "m_RenderMode": 0 } },
        { "Op": "AddGameObject", "Parent": "Screen", "Name": "Title", "Components": ["TMPro.TextMeshProUGUI"] },
        { "Op": "Set", "Path": "Screen/Title", "Component": "TextMeshProUGUI", "Properties": { "m_text": "Hello" } }
      ] }
  ]
}
```

```bash
python dotasset.py EditScene --args "-spec=Specs/label.json" --agent
python dotasset.py EditScene --args "-spec=Specs/label.json -apply" --agent
```

The dry run prints `plan: 4 changes in 1 target`, the second command `exit 0 EditScene succeeded`. Run the second one once only: after that the spec fails with `2 GameObjects are named 'Screen'`.

When Unity draws letters for the first time, it writes them into `Assets/TextMesh Pro/Resources/Fonts & Materials/LiberationSans SDF.asset`. That file then shows in `git status`, and while Unity is up a run can warn `files written to disk were not imported`: `--quit` before the next run that needs new files. Nothing in the change is yours. If the file still shows after `--quit`, run `git checkout -- "Assets/TextMesh Pro/Resources/Fonts & Materials/LiberationSans SDF.asset"`.

The label has TextMeshPro's default font. [Edit.md](Edit.md#hierarchy-ops) says how to set another.

**A bar or a panel** needs a sprite. Unity's own UI sprites are not files in `Assets`, name one like this in a `Set` op on an `Image`: `"m_Sprite": { "Asset": "Resources/unity_builtin_extra", "Sub": "UISprite", "Type": "Sprite" }`.

**Models from Blender** need two export settings, and an audit after each new export: [Import.md](Import.md#models-from-blender).

**g. Close Unity.** Building needs the project for itself:

```bash
python dotasset.py --quit
```

### Pictures of the game

An agent sees the game through pictures, and a PlayMode test can take them at any moment of the game. Run it with Unity closed: `unity test --mode PlayMode`. A `--serve` host started without `--graphics` has no graphics device, a picture taken there is plain grey.

- Give the camera a `RenderTexture`: `RenderPipeline.SubmitRenderRequest(camera, new RenderPipeline.StandardRequest { destination = view })`. Then make it `RenderTexture.active`, read it with `Texture2D.ReadPixels` and write `EncodeToPNG()` to a file under `Builds/`, which Git ignores.
- A canvas in the mode Screen Space - Overlay belongs to no camera. For the picture, set its `renderMode` to `ScreenSpaceCamera` and its `worldCamera` to the camera.
- Start the test with `Assume.That(SystemInfo.graphicsDeviceType, Is.Not.EqualTo(GraphicsDeviceType.Null))`. In a host without `--graphics` it then does not count as failed.

## 11. Build for Windows (80 s, later builds 20 s)

First add a small helper, so that you can see the game without a window to click. `Assets/Scripts/Screenshot.cs`:

```csharp
using System;
using System.Collections;
using UnityEngine;

// Game.exe -screenshot <file> saves what the game shows after 2 seconds and quits, without a sound.
public class Screenshot : MonoBehaviour
{
    [RuntimeInitializeOnLoadMethod]
    static void Begin()
    {
        if (Array.IndexOf(Environment.GetCommandLineArgs(), "-screenshot") >= 0)
        {
            AudioListener.volume = 0;
            DontDestroyOnLoad(new GameObject("Screenshot", typeof(Screenshot)));
        }
    }

    IEnumerator Start()
    {
        string[] args = Environment.GetCommandLineArgs();
        yield return new WaitForSecondsRealtime(2);
        ScreenCapture.CaptureScreenshot(args[Array.IndexOf(args, "-screenshot") + 1]);
        yield return new WaitForSecondsRealtime(1);
        Application.Quit();
    }
}
```

```bash
unity build --target StandaloneWindows64 --output Builds/Windows/Game.exe --no-tail --format json
```

It ends with `"success": true`, and `Builds/Windows/Game.exe` exists. If it fails, the JSON names a `logFile`: search it for `error`. The build contains the scenes in the build list, which the template fills with `Assets/Scenes/SampleScene.unity`.

Start the game once. It opens a small window for some seconds and closes by itself. Replace `<project folder>` with the full path of the project:

```bash
Builds/Windows/Game.exe -screen-fullscreen 0 -screen-width 640 -screen-height 360 -logFile Builds/player.log -screenshot "<project folder>/Builds/first.png"
```

PowerShell does not wait for it, so give it 15 seconds. Then open `Builds/first.png`: it shows sky, ground and the word `Hello`.

## 12. Commit

```bash
git add -A
git commit -m "Crate, label, controls, first test"
```

The first build also changes a few files under `Assets/Settings` and `ProjectSettings`. That is Unity's own bookkeeping, commit it.

The project is ready. Its `CLAUDE.md` holds the rules for the work that follows.

## Keep a list for DotAsset

When DotAsset cannot do something, or does it badly, write it into `DotAsset-findings.md` in the folder `Docs`, at once, while you still know the message. Three things per entry: what you tried, what happened, what you did instead. Start with the exact command and error.

It keeps the next agent from the same detour, and it is what a fix starts from. Report an entry as an [issue](https://github.com/AlexMah123/dotasset-unity/issues), without the names and files of your game. Do not change the package inside your project, stay on the pinned release until a new one is out.

## Several agents at once

Only one Unity can have a project folder open, so each agent gets a folder of its own: a Git worktree with its own copy of `Library`. Without the copy, the first start imports the whole project again. Close Unity first, then from the project folder:

```bash
python dotasset.py --quit
git worktree add ../MyGame-sea -b task/sea
cp -r Library ../MyGame-sea/Library
```

- Each agent works, starts `--serve` and tests in its own folder, with its own `--caller`.
- **One owner per prefab and per scene.** Git merges code well. Two versions of one prefab it can merge into a broken file. Whoever needs a change in somebody else's prefab asks its owner.
- Agree on the names first: classes, public methods and prefab paths that one agent's work needs from another's.
- Git ignores `Specs/`, so a new worktree has none. When a script writes a long spec, commit the script. It also builds the asset again, see [Change what a spec made](Import.md#change-what-a-spec-made).
- Merge one branch at a time. Then compile and test in the main folder.

## What needs an open Unity

| Command | Unity | The other way |
| :-- | :-- | :-- |
| `python dotasset.py <run>` | either | With no Unity open it starts one for each run, about 10 s |
| `unity recompile` | open | `python dotasset.py --list --agent` with Unity closed: scripts that do not compile make it exit 1 and print the errors |
| `unity command test run --mode EditMode` | open | `unity test --mode EditMode` with Unity closed, about 15 s. It exits 0 when all pass and 8 when one fails, and writes the details to `test-results.xml` |
| `unity command script eval` | open | none needed, start `--serve` |
| `unity build` | closed | none |

"Open" means `python dotasset.py --serve`, which shows no window. An editor window works too.

To read the failed tests from `test-results.xml`:

```bash
python -c "import xml.etree.ElementTree as E; [print(t.get('fullname'), t.findtext('failure/message')) for t in E.parse('test-results.xml').iter('test-case') if t.get('result') == 'Failed']"
```

## Upgrade DotAsset

1. Change the tag at the end of the `com.alexmah.dotasset` line in `Packages/manifest.json`.
2. Run `python dotasset.py --list`. A warning that `dotasset.py` is an old copy is expected.
3. Copy two files from `Library/PackageCache/com.alexmah.dotasset@.../`: `Scripts~/dotasset.py` to the project folder, and `Documentation~/SKILL.md` to `.claude/skills/dotasset/`.

## When something goes wrong

| You see | Do this |
| :-- | :-- |
| `Unity exited with ... before its task queue came up`, from `--serve` | Often the scripts do not compile. The lines below it show the errors |
| `is already open in a running Editor` | `python dotasset.py --quit`, then repeat the command |
| `No Pipeline instance found` | No Unity is open. `python dotasset.py --serve`, then repeat |
| `--quit` is refused, `was started by caller ...` | Somebody else started that Unity. If it was you, add the same `--caller` as for `--serve` |
| `files written to disk were not imported before this run` | Something holds unsaved work, and the warning names it. `--quit`, then `--serve`. If it names a file in `Assets/Settings`, do the second command of step 6 with Unity closed |
| `... is on disk but Unity has not imported it` | `unity recompile`, then repeat the run. Do the same before `unity command dotasset run`, which imports nothing first |
| `the scripts do not compile` | Fix the error it names, then `unity recompile` |
| A licence or sign-in error | Stop and ask the owner |

More: [AI-Guide.md](AI-Guide.md) is the full manual of DotAsset, [Edit.md](Edit.md) and [Import.md](Import.md) list every key of a spec. [Own-Runs.md](Own-Runs.md) says how to write a run of your own for a job none of them does.
