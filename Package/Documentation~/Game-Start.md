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

Two files belong in the project folder: `.gitignore` and `CLAUDE.md`, the rules for agents that work on the game. If you have this page as a file, copy them from the folder `GameTemplate` next to it: `gitignore.txt` becomes `.gitignore`, `CLAUDE.md` keeps its name. Otherwise download them:

```bash
curl.exe -fsSL -o .gitignore https://raw.githubusercontent.com/AlexMah123/dotasset-unity/v0.14.0/Package/Documentation~/GameTemplate/gitignore.txt
curl.exe -fsSL -o CLAUDE.md https://raw.githubusercontent.com/AlexMah123/dotasset-unity/v0.14.0/Package/Documentation~/GameTemplate/CLAUDE.md
```

They print nothing when they work. Check that both files exist, then:

```bash
git init -b main
git add -A
git commit -m "New Unity project"
```

- Many lines `LF will be replaced by CRLF` are harmless.
- `Library` must not be in the commit. If it is, `.gitignore` was missing: run `git rm -r -q --cached Library` and commit again.
- `Please tell me who you are`: Git has no name and email yet. Ask the owner which to use.

## 4. Add the packages (1 s)

Open `Packages/manifest.json` as text and add these two lines at the top of `dependencies`, right after `"dependencies": {`:

```
"com.alexmah.dotasset": "https://github.com/AlexMah123/dotasset-unity.git?path=/Package#v0.14.0",
"com.unity.test-framework": "1.9.0",
```

`#v0.14.0` pins DotAsset to that release. `1.9.0` is the test framework that comes with Unity 6000.7.1f1. `com.unity.pipeline` must be in the list already. If it is not, add `"com.unity.pipeline": "1.2.0",` the same way.

## 5. Get the wrapper and the skill (1 s)

`dotasset.py` is the command you call. `SKILL.md` tells an agent how.

```bash
curl.exe -fsSL -o dotasset.py https://raw.githubusercontent.com/AlexMah123/dotasset-unity/v0.14.0/Package/Scripts~/dotasset.py
curl.exe -fsSL --create-dirs -o .claude/skills/dotasset/SKILL.md https://raw.githubusercontent.com/AlexMah123/dotasset-unity/v0.14.0/Package/Documentation~/SKILL.md
```

Both print nothing when they work. Read `.claude/skills/dotasset/SKILL.md` now: a session that is already running does not load a new skill by itself. Both files belong in Git.

## 6. First run (60 s)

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
3. The third prints `exit 0 AssetExport succeeded`. If it says `no asset at`, wait five seconds and repeat it. A warning about `LiberationSans.ttf` is expected here.
4. `--quit` ends with `the project is free`. Do not skip it: it clears that warning.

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

After Unity has drawn text, runs warn again that `LiberationSans.ttf has unsaved changes`. Nothing is lost, but new files are not imported before a run while it lasts. To clear it, `--quit` and `--serve` again.

**g. Close Unity.** Building needs the project for itself:

```bash
python dotasset.py --quit
```

## 11. Build for Windows (80 s, later builds 20 s)

First add a small helper, so that you can see the game without a window to click. `Assets/Scripts/Screenshot.cs`:

```csharp
using System;
using System.Collections;
using UnityEngine;

// Game.exe -screenshot <file> saves what the game shows after 2 seconds and quits.
public class Screenshot : MonoBehaviour
{
    [RuntimeInitializeOnLoadMethod]
    static void Begin()
    {
        if (Array.IndexOf(Environment.GetCommandLineArgs(), "-screenshot") >= 0)
        {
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

## What needs an open Unity

| Command | Unity | The other way |
| :-- | :-- | :-- |
| `python dotasset.py <run>` | either | With no Unity open it starts one for each run, about 10 s |
| `unity recompile` | open | `python dotasset.py --list --agent` with Unity closed: scripts that do not compile make it exit 1 and print the errors |
| `unity command test run --mode EditMode` | open | `unity test --mode EditMode` with Unity closed, about 15 s. It exits 0 when all pass and 8 when one fails, and writes the details to `test-results.xml` |
| `unity command script eval` | open | none needed, start `--serve` |
| `unity build` | closed | none |

"Open" means `python dotasset.py --serve`, which shows no window. An editor window works too.

## Upgrade DotAsset

1. Change the tag at the end of the `com.alexmah.dotasset` line in `Packages/manifest.json`.
2. Run `python dotasset.py --list`. A warning that `dotasset.py` is an old copy is expected.
3. Copy two files from `Library/PackageCache/com.alexmah.dotasset@.../`: `Scripts~/dotasset.py` to the project folder, and `Documentation~/SKILL.md` to `.claude/skills/dotasset/`.

## When something goes wrong

| You see | Do this |
| :-- | :-- |
| `is already open in a running Editor` | `python dotasset.py --quit`, then repeat the command |
| `No Pipeline instance found` | No Unity is open. `python dotasset.py --serve`, then repeat |
| `--quit` is refused, `was started by caller ...` | Somebody else started that Unity. If it was you, add the same `--caller` as for `--serve` |
| `files written to disk were not imported before this run` | `--quit`, then `--serve`. If it names a file in `Assets/Settings`, do the second command of step 6 with Unity closed |
| `type '...' not found, ... is on disk but Unity has not imported it` | The same as the line above, then repeat the run |
| `the scripts do not compile` | Fix the error it names, then `unity recompile` |
| A licence or sign-in error | Stop and ask the owner |

More: [AI-Guide.md](AI-Guide.md) is the full manual of DotAsset, [Edit.md](Edit.md) and [Import.md](Import.md) list every key of a spec. [Own-Runs.md](Own-Runs.md) says how to write a run of your own for a job none of them does.
