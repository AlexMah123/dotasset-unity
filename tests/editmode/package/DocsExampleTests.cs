using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // Agents copy the manual's examples. Every json spec of the pages runs as written but for the folder (and an .obj
    // for the .fbx), and every argument a run takes is named on its group's page.
    public sealed class DocsExampleTests : RunFixture
    {
        const string Root = "Assets/DotAssetDocsTest";
        const string Button = "UnityEngine.UI.Button, UnityEngine.UI";

        static readonly string[] SpecPages = { "Edit.md", "Import.md", "Migrate.md", "SKILL.md" };

        EditorBuildSettingsScene[] buildScenes;
        bool essentials;

        [SetUp]
        public void KeepBuildSettings()
        {
            buildScenes = EditorBuildSettings.scenes;
        }

        [TearDown]
        public void DeleteDocsAssets()
        {
            EditorBuildSettings.scenes = buildScenes;
            AssetDatabase.DeleteAsset(Root);
#if DOTASSET_REAL_TMP
            if (essentials)
            {
                TmpEssentials.Remove();
            }
#endif
            essentials = false;
        }

        [Test]
        public void EveryExampleSpecRuns()
        {
            // The examples use uGUI and URP, as the manual's reader does.
            if (Type.GetType(Button) == null || Shader.Find("Universal Render Pipeline/Lit") == null)
            {
                Assert.Ignore("needs com.unity.ugui and URP");
            }
            // A FontAsset example needs TextMeshPro, which 2022.3 has in a package of its own.
            bool fonts = false;
#if DOTASSET_REAL_TMP
            essentials = TmpEssentials.Import();
            fonts = true;
#endif
            var failures = new List<string>();
            int specs = 0;
            foreach (string page in SpecPages)
            {
                string[] lines = File.ReadAllLines(Page(page));
                for (int i = 0; i < lines.Length; i++)
                {
                    if (lines[i].Trim() != "```json")
                    {
                        continue;
                    }
                    int start = i;
                    var block = new List<string>();
                    for (i++; i < lines.Length && lines[i].Trim() != "```"; i++)
                    {
                        block.Add(lines[i]);
                    }
                    specs++;
                    if (block.Any(l => l.Contains("\"FontAsset\"")) && !fonts)
                    {
                        continue;
                    }
                    try
                    {
                        RunBlock(string.Join("\n", block.ToArray()));
                    }
                    catch (Exception e)
                    {
                        failures.Add(page + ":" + (start + 1) + " " + e.Message.Trim());
                    }
                    EditorBuildSettings.scenes = buildScenes;
                    AssetDatabase.DeleteAsset(Root);
                }
            }
            Assert.Greater(specs, 0, "no json blocks found");
            Assert.IsEmpty(failures, string.Join("\n\n", failures.ToArray()));
        }

        [Test]
        public void EveryArgumentIsOnItsGroupsPage()
        {
            var missing = new List<string>();
            foreach (DotAssetCommand cmd in CommandRegistry.All.Values
                .Where(c => c.GetType().Assembly == typeof(DotAssetCommand).Assembly).OrderBy(c => c.Name))
            {
                string page = cmd.Group + ".md";
                string text = File.ReadAllText(Page(page));
                foreach (string name in cmd.Arguments.Concat(CommandRegistry.CommonArguments(cmd.Group)).Distinct())
                {
                    if (!Regex.IsMatch(text, @"(?<![\w-])-" + Regex.Escape(name) + @"(?![\w-])"))
                    {
                        missing.Add(page + " does not name -" + name + " of " + cmd.Name);
                    }
                }
            }
            Assert.IsEmpty(missing, string.Join("\n", missing.ToArray()));
        }

        // The one place that knows where the pages are: in the package.
        static string Page(string name)
        {
            string package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(DotAssetCommand).Assembly).resolvedPath;
            return Path.Combine(package, "Documentation~", name);
        }

        void RunBlock(string block)
        {
            // The ArrayOps fragment is one key of an EditAsset target.
            if (block.TrimStart().StartsWith("\"ArrayOps\"", StringComparison.Ordinal))
            {
                block = "{\"Targets\": [{\"AssetPath\": \"Assets/Data/Patrol.asset\", " + block + "}]}";
            }
            block = block.Replace("Assets/", Root + "/").Replace("Hero.fbx", "Hero.obj");
            JObject spec;
            try
            {
                spec = JObject.Parse(block);
            }
            catch (JsonException e)
            {
                throw new AssertionException("not JSON: " + e.Message);
            }
            string run = RunOf(spec);
            Assert.IsNotNull(run, "no known run for this block, teach RunOf about it");

            // Fixtures for what the spec reads, not for what it creates.
            var created = new HashSet<string>(spec.SelectTokens("$.Assets[*].Path").Concat(spec.SelectTokens("$.Moves[*].To"))
                .Select(t => (string)t));
            Folders(Root);
            foreach (string path in spec.DescendantsAndSelf().OfType<JValue>().Where(v => v.Type == JTokenType.String)
                .Select(v => (string)v).Where(s => s.StartsWith(Root + "/", StringComparison.Ordinal) && !created.Contains(s)).Distinct())
            {
                Make(path.Substring(Root.Length + 1));
            }
            // A fixture left dirty reads as the user's unsaved change, which the runs refuse.
            foreach (string guid in AssetDatabase.FindAssets("", new[] { Root }))
            {
                AssetDatabase.SaveAssetIfDirty(new GUID(guid));
            }

            if (run == "EditProjectSettings")
            {
                // It plans until -apply, and the project gets its settings back.
                RunResult r = Ok(run, Spec(block) + " -apply");
                Ok("UndoRun", "-run=" + Path.GetFileName(Path.GetDirectoryName(r.Outputs.First(o => o.EndsWith("journal.json")))) + " -apply");
                return;
            }
            Ok(run, Spec(block));
        }

        // The run a spec is for, by its top key and what its targets are.
        static string RunOf(JObject spec)
        {
            if (spec["Moves"] != null)
            {
                return "MoveAsset";
            }
            if (spec["Pairs"] != null)
            {
                return "RemapReference";
            }
            if (spec["Assets"] != null)
            {
                return "CreateAsset";
            }
            if (spec["Targets"] == null)
            {
                return null;
            }
            var runs = new HashSet<string>();
            foreach (JToken target in spec["Targets"])
            {
                string path = (string)target["AssetPath"] ?? (string)target.SelectToken("AssetPaths[0]");
                if (path == null)
                {
                    return null;
                }
                if (path.StartsWith("ProjectSettings/", StringComparison.Ordinal))
                {
                    runs.Add("EditProjectSettings");
                    continue;
                }
                switch (Path.GetExtension(path))
                {
                    case ".prefab": runs.Add("EditPrefab"); break;
                    case ".unity": runs.Add("EditScene"); break;
                    case ".asset": runs.Add("EditAsset"); break;
                    case ".mat": runs.Add("EditMaterial"); break;
                    case ".controller": runs.Add("EditAnimatorController"); break;
                    case ".anim": runs.Add("EditAnimationClip"); break;
                    case ".png":
                    case ".obj":
                    case ".wav":
                    case "": runs.Add("EditImporter"); break;
                    default: return null;
                }
            }
            return runs.Count == 1 ? runs.First() : null;
        }

        // Makes one asset the examples name, by its path below the test folder.
        void Make(string name)
        {
            string path = Root + "/" + name;
            if (File.Exists(Absolute(path)))
            {
                return;
            }
            Folders(Path.GetDirectoryName(path).Replace('\\', '/'));
            switch (name)
            {
                case "UI":
                    Folders(path);
                    Make("UI/sword.png");
                    break;
                case "Art/Old":
                    Folders(path);
                    NewMaterial(path + "/Old.mat");
                    break;
                case "UI/sword.png":
                    Png(path);
                    var importer = (TextureImporter)AssetImporter.GetAtPath(path);
                    importer.textureType = TextureImporterType.Sprite;
                    importer.spriteImportMode = SpriteImportMode.Single;
                    importer.SaveAndReimport();
                    break;
                case "Art/Hero.png":
                case "Art/Rock_n.png":
                case "Textures/Rust.png":
                case "Textures/Rock.png":
                case "Textures/Rock_old.png":
                    Png(path);
                    break;
                case "Audio/Theme.wav":
                    AudioImportTests.WriteWav(path);
                    break;
                case "Models/Hero.obj":
                    File.WriteAllText(Absolute(path), "o Body\nv 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
                    AssetDatabase.ImportAsset(path);
                    break;
#if DOTASSET_REAL_TMP
                case "Fonts/Title.ttf":
                    Assert.IsTrue(AssetDatabase.CopyAsset(TmpEssentials.Font(), path));
                    break;
#endif
                case "A.mat":
                case "Materials/Rust.mat":
                case "Materials/Red.mat":
                    NewMaterial(path);
                    break;
                case "Anim/Fall.anim":
                case "Anim/Jog.anim":
                case "Anim/Sprint.anim":
                case "Anim/DoorClosed.anim":
                    AssetDatabase.CreateAsset(new AnimationClip(), path);
                    break;
                case "Anim/Wave.anim":
                    Wave(path);
                    break;
                case "Anim/Player.controller":
                    Ok("CreateAsset", Spec(@"{'Assets': [{'Kind': 'AnimatorController', 'Path': '" + path + @"', 'Ops': [
                        {'Op': 'AddParameter', 'Name': 'Speed', 'Type': 'Float'},
                        {'Op': 'AddStateMachine', 'Path': 'Locomotion'},
                        {'Op': 'AddState', 'Path': 'Locomotion/Run'}]}]}"));
                    break;
                case "Data/Items/Sword.asset":
                    Data<ItemDefinition>(path);
                    break;
                case "Data/Loot.asset":
                    Data<LootTable>(path);
                    break;
                case "Data/Patrol.asset":
                    var patrol = ScriptableObject.CreateInstance<Patrol>();
                    patrol.waypoints = new[] { Vector3.one };
                    patrol.loot = new[] { 1, 2, 3, 4 };
                    AssetDatabase.CreateAsset(patrol, path);
                    break;
                case "Data/Bundle.asset":
                    Data<Patrol>(path);
                    var config = ScriptableObject.CreateInstance<BundleConfig>();
                    config.name = "Config";
                    AssetDatabase.AddObjectToAsset(config, path);
                    AssetDatabase.SaveAssetIfDirty(AssetDatabase.LoadMainAssetAtPath(path));
                    break;
                case "Scenes/Menu.unity":
                case "Scenes/Test.unity":
                    Ok("CreateAsset", Spec(@"{'Assets': [{'Kind': 'Scene', 'Path': '" + path + @"'}]}"));
                    break;
                case "Prefabs/Crate.prefab":
                    Prefab(new GameObject("Crate"), path);
                    break;
                case "Prefabs/Gun.prefab":
                    var gun = new GameObject("Gun", typeof(Gun));
                    Prefab(gun, path);
                    break;
                case "Prefabs/Player.prefab":
                    Prefab(new GameObject("Player", typeof(PlayerController), typeof(LegacyInput)), path);
                    break;
                case "Prefabs/Menu.prefab":
                    var menu = new GameObject("Menu", typeof(RectTransform), typeof(MainMenu));
                    new GameObject("PlayButton", typeof(RectTransform), Type.GetType(Button)).transform.SetParent(menu.transform);
                    Prefab(menu, path);
                    break;
                default:
                    Assert.Fail("no fixture for " + name + ", teach Make about it");
                    break;
            }
        }

        static void Folders(string path)
        {
            if (AssetDatabase.IsValidFolder(path))
            {
                return;
            }
            string parent = Path.GetDirectoryName(path).Replace('\\', '/');
            Folders(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
        }

        static void Data<T>(string path) where T : ScriptableObject
        {
            AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<T>(), path);
        }

        static void NewMaterial(string path)
        {
            AssetDatabase.CreateAsset(new Material(Shader.Find("Universal Render Pipeline/Lit")), path);
        }

        static void Png(string path)
        {
            var texture = new Texture2D(64, 32);
            File.WriteAllBytes(DotAssetPaths.Absolute(path), texture.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(texture);
            AssetDatabase.ImportAsset(path);
        }

        static void Prefab(GameObject root, string path)
        {
            PrefabUtility.SaveAsPrefabAsset(root, path);
            UnityEngine.Object.DestroyImmediate(root);
        }

        // The curve SetKeys changes and the event RemoveEvent removes.
        static void Wave(string path)
        {
            var clip = new AnimationClip { frameRate = 30 };
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Body/Arm", typeof(Transform), "m_LocalPosition.x"),
                AnimationCurve.Linear(0, 0, 1, 2));
            AnimationUtility.SetAnimationEvents(clip, new[] { new AnimationEvent { time = 0.9f, functionName = "Footstep" } });
            AssetDatabase.CreateAsset(clip, path);
        }
    }
}
