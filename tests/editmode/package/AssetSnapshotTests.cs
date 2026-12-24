using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.U2D;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.U2D;
using Object = UnityEngine.Object;

namespace DotAsset.Tests
{
    // A snapshot of any native asset an edit or migrate run can load: taking it and dropping it logs nothing, or the
    // target would fail, and every property is back. Controllers are in ControllerSnapshotTests.
    public sealed class AssetSnapshotTests : RunFixture
    {
        // Each writes one asset with content in it and returns its path.
        static readonly Dictionary<string, Func<string>> Makers = new Dictionary<string, Func<string>>
        {
            { "ShaderVariantCollectionEmpty", () => Create(new ShaderVariantCollection(), "Empty.shadervariants") },
            { "ShaderVariantCollection", () => NewVariants(NewShader("One")) },
            { "AnimatorOverrideController", NewOverride },
            { "AvatarMask", NewMask },
            { "PhysicsMaterial", NewPhysicsMaterial },
            { "PhysicsMaterial2D", () => Create(new PhysicsMaterial2D { friction = 0.7f, bounciness = 0.3f }, "Ice.physicsMaterial2D") },
            { "RenderTexture", () => Create(new RenderTexture(16, 8, 16), "Screen.renderTexture") },
            { "CustomRenderTexture", NewCustomRenderTexture },
            { "TerrainData", NewTerrain },
            { "TerrainLayer", () => Create(new TerrainLayer { diffuseTexture = Picture(), tileSize = new Vector2(3, 4) }, "Grass.terrainlayer") },
            { "LightingSettings", () => Create(new LightingSettings { lightmapResolution = 12 }, "Light.lighting") },
            { "Mesh", NewMesh },
            { "Material", () => Create(new Material(Shader.Find("Unlit/Texture")) { mainTexture = Picture() }, "Paper.mat") },
            { "AnimationClip", NewClip },
            { "SpriteAtlas", NewAtlas },
            { "Texture2D", NewTexture },
            { "Cubemap", NewCubemap },
            { "Flare", () => Create(new Flare(), "Sun.flare") },
            { "Font", NewFont },
            { "AudioMixer", NewMixer },
        };

        static IEnumerable<string> Types()
        {
            return Makers.Keys;
        }

        static string Create(Object asset, string file)
        {
            string path = Folder + "/" + file;
            AssetDatabase.CreateAsset(asset, path);
            return path;
        }

        static Texture2D Picture()
        {
            string path = Folder + "/Picture.png";
            WritePng(path);
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        static string NewShader(string name)
        {
            string path = Folder + "/" + name + ".shader";
            File.WriteAllText(Absolute(path), "Shader \"DotAssetRunTest/" + name + "\"\n{\n    SubShader\n    {\n        Pass\n        {\n            Color (1, 1, 1, 1)\n        }\n    }\n}\n");
            AssetDatabase.ImportAsset(path);
            return path;
        }

        static string NewVariants(string shader)
        {
            var variants = new ShaderVariantCollection();
            variants.Add(new ShaderVariantCollection.ShaderVariant
            {
                shader = AssetDatabase.LoadAssetAtPath<Shader>(shader),
                passType = PassType.Normal,
                keywords = new string[0]
            });
            Assert.AreEqual(1, variants.variantCount);
            return Create(variants, "Warm.shadervariants");
        }

        static string NewOverride()
        {
            string swing = Create(new AnimationClip(), "Swing.anim");
            string sway = Create(new AnimationClip(), "Sway.anim");
            AnimatorController controller = AnimatorController.CreateAnimatorControllerAtPath(Folder + "/Base.controller");
            controller.AddMotion(AssetDatabase.LoadAssetAtPath<AnimationClip>(swing));
            AssetDatabase.SaveAssetIfDirty(controller);
            var over = new AnimatorOverrideController(controller);
            over["Swing"] = AssetDatabase.LoadAssetAtPath<AnimationClip>(sway);
            return Create(over, "Other.overrideController");
        }

        static string NewMask()
        {
            var mask = new AvatarMask { transformCount = 2 };
            mask.SetTransformPath(1, "Body/Arm");
            mask.SetHumanoidBodyPartActive(AvatarMaskBodyPart.Head, false);
            return Create(mask, "Upper.mask");
        }

        // The type is PhysicMaterial in 2022.3 and PhysicsMaterial in Unity 6.
        static string NewPhysicsMaterial()
        {
            Type type = typeof(Collider).GetProperty("sharedMaterial").PropertyType;
            var material = (Object)Activator.CreateInstance(type);
            type.GetProperty("bounciness").SetValue(material, 0.4f);
            return Create(material, "Rubber.physicMaterial");
        }

        static string NewCustomRenderTexture()
        {
            var texture = new CustomRenderTexture(16, 16) { material = AssetDatabase.LoadAssetAtPath<Material>(Red) };
            texture.SetUpdateZones(new[] { new CustomRenderTextureUpdateZone { updateZoneSize = Vector3.one, passIndex = 0 } });
            return Create(texture, "Custom.asset");
        }

        static string NewTerrain()
        {
            string path = Create(new TerrainData { heightmapResolution = 33, alphamapResolution = 16 }, "Hills.asset");
            var terrain = AssetDatabase.LoadAssetAtPath<TerrainData>(path);
            string layer = Create(new TerrainLayer { diffuseTexture = Picture() }, "Soil.terrainlayer");
            terrain.terrainLayers = new[] { AssetDatabase.LoadAssetAtPath<TerrainLayer>(layer) };
            terrain.SetHeights(0, 0, new[,] { { 0.5f, 0.25f } });
            return path;
        }

        static string NewMesh()
        {
            var mesh = new Mesh { vertices = new[] { Vector3.zero, Vector3.up, Vector3.right }, triangles = new[] { 0, 1, 2 } };
            mesh.AddBlendShapeFrame("Smile", 100, new[] { Vector3.up, Vector3.up, Vector3.up }, null, null);
            return Create(mesh, "Tri.asset");
        }

        static string NewAtlas()
        {
            var atlas = new SpriteAtlas();
            atlas.Add(new Object[] { Picture() });
            return Create(atlas, "Icons.spriteatlas");
        }

        static string NewTexture()
        {
            var texture = new Texture2D(4, 4);
            texture.SetPixel(1, 1, Color.red);
            texture.Apply();
            return Create(texture, "Baked.asset");
        }

        static string NewCubemap()
        {
            var cube = new Cubemap(4, TextureFormat.RGBA32, false);
            cube.SetPixel(CubemapFace.PositiveY, 1, 1, Color.red);
            cube.Apply();
            return Create(cube, "Sky.asset");
        }

        static string NewFont()
        {
            return Create(new Font("Digits") { material = AssetDatabase.LoadAssetAtPath<Material>(Red), characterInfo = new[] { new CharacterInfo { index = 48, advance = 8 } } }, "Digits.fontsettings");
        }

        // Unity makes a mixer with internal calls only, so this one is written as text: a master group with its
        // attenuation effect and one snapshot.
        static string NewMixer()
        {
            string path = Folder + "/Sound.mixer";
            const string Group = "11111111111111111111111111111111", Volume = "22222222222222222222222222222222", Pitch = "33333333333333333333333333333333";
            const string Effect = "44444444444444444444444444444444", Mix = "55555555555555555555555555555555", Shot = "66666666666666666666666666666666";
            const string Common = "  m_ObjectHideFlags: 0\n  m_CorrespondingSourceObject: {fileID: 0}\n  m_PrefabInstance: {fileID: 0}\n  m_PrefabAsset: {fileID: 0}\n";
            File.WriteAllText(Absolute(path), "%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n"
                + "--- !u!241 &24100000\nAudioMixerController:\n" + Common + "  m_Name: Sound\n  m_OutputGroup: {fileID: 0}\n  m_MasterGroup: {fileID: 24300002}\n"
                + "  m_Snapshots:\n  - {fileID: 24500006}\n  m_StartSnapshot: {fileID: 24500006}\n  m_SuspendThreshold: -80\n  m_EnableSuspend: 1\n  m_UpdateMode: 0\n"
                + "  m_ExposedParameters: []\n  m_AudioMixerGroupViews:\n  - guids:\n    - " + Group + "\n    name: View\n  m_CurrentViewIndex: 0\n  m_TargetSnapshot: {fileID: 24500006}\n"
                + "--- !u!243 &24300002\nAudioMixerGroupController:\n" + Common + "  m_Name: Master\n  m_AudioMixer: {fileID: 24100000}\n  m_GroupID: " + Group + "\n  m_Children: []\n"
                + "  m_Volume: " + Volume + "\n  m_Pitch: " + Pitch + "\n  m_Send: 00000000000000000000000000000000\n  m_Effects:\n  - {fileID: 24400004}\n  m_UserColorIndex: 0\n  m_Mute: 0\n  m_Solo: 0\n  m_BypassEffects: 0\n"
                + "--- !u!244 &24400004\nAudioMixerEffectController:\n  m_ObjectHideFlags: 3\n" + Common.Substring(Common.IndexOf('\n') + 1) + "  m_Name: \n  m_EffectID: " + Effect + "\n  m_EffectName: Attenuation\n"
                + "  m_MixLevel: " + Mix + "\n  m_Parameters: []\n  m_SendTarget: {fileID: 0}\n  m_EnableWetMix: 0\n  m_Bypass: 0\n"
                + "--- !u!245 &24500006\nAudioMixerSnapshotController:\n" + Common + "  m_Name: Snapshot\n  m_AudioMixer: {fileID: 24100000}\n  m_SnapshotID: " + Shot + "\n"
                + "  m_FloatValues:\n    " + Volume + ": -3\n  m_TransitionOverrides: {}\n");
            AssetDatabase.ImportAsset(path);
            return path;
        }

        // The first number, or else the first list, after the five properties every object starts with.
        static void Change(Object o)
        {
            using (var so = new SerializedObject(o))
            {
                so.FindProperty("m_Name").stringValue = "Changed";
                SerializedProperty list = null;
                SerializedProperty p = so.FindProperty("m_Name");
                while (p.Next(false))
                {
                    if (p.propertyType == SerializedPropertyType.Float)
                    {
                        p.floatValue += 1;
                        list = null;
                        break;
                    }
                    if (list == null && p.isArray && p.propertyType == SerializedPropertyType.Generic && p.arraySize > 0)
                    {
                        list = p.Copy();
                    }
                }
                if (list != null)
                {
                    list.arraySize = 0;
                }
                so.ApplyModifiedPropertiesWithoutUndo();
            }
        }

        // Made, saved and loaded from the file again, the way a run meets it.
        static Object[] Load(string type, out string path)
        {
            path = Makers[type]();
            foreach (Object o in Objects(path))
            {
                AssetDatabase.SaveAssetIfDirty(o);
            }
            string file = Absolute(path);
            byte[] asset = File.ReadAllBytes(file), meta = File.ReadAllBytes(file + ".meta");
            AssetDatabase.DeleteAsset(path);
            File.WriteAllBytes(file, asset);
            File.WriteAllBytes(file + ".meta", meta);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            Object[] objects = Objects(path);
            Assert.IsNotEmpty(objects, path + " did not import");
            return objects;
        }

        static Object[] Objects(string path)
        {
            return AssetDatabase.LoadAllAssetsAtPath(path).Where(o => o != null).ToArray();
        }

        static readonly Regex BindingConstant = new Regex(@"""m_ClipBindingConstant"":\{""genericBindings"":\[.*?\],""pptrCurveMapping"":\[.*?\]\}");

        // Curves and binary data have no value a property dump shows, the JSON has them. A clip's binding constant is left
        // out: Unity works it out from the curves and empties it on any write to a property, however the clip is copied.
        static string[] State(Object[] objects)
        {
            return ControllerSnapshotTests.State(objects).Where(l => !l.Contains(" m_ClipBindingConstant."))
                .Concat(objects.Select(o => BindingConstant.Replace(EditorJsonUtility.ToJson(o), string.Empty))).ToArray();
        }

        [TestCaseSource("Types")]
        public void ADroppedSnapshotLogsNothingAndRestores(string type)
        {
            string path;
            Object[] objects = Load(type, out path);
            string[] before = State(objects);
            var logs = new List<string>();
            Application.LogCallback hear = (message, stack, kind) => logs.Add(kind + ": " + message);
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            Application.logMessageReceived += hear;
            try
            {
                List<AssetSnapshot> snapshots = objects.Select(o => new AssetSnapshot(o)).ToList();
                Application.logMessageReceived -= hear;
                foreach (Object o in objects)
                {
                    Change(o);
                    EditorUtility.SetDirty(o);
                }
                CollectionAssert.AreNotEqual(before, State(objects));
                Application.logMessageReceived += hear;
                foreach (AssetSnapshot s in snapshots)
                {
                    s.Dispose();
                }
            }
            finally
            {
                Application.logMessageReceived -= hear;
            }
            Assert.IsEmpty(logs, string.Join("\n", logs.ToArray()));
            CollectionAssert.AreEqual(before, State(objects));
        }

        // A dry run drops its snapshot too. The next save must write the file as it was.
        [TestCase("TerrainData", "TerrainData", "'m_Name': 'Other'")]
        [TestCase("AudioMixer", "Master", "'m_Mute': true")]
        public void ADryRunChangesNothingTheNextSaveWrites(string type, string sub, string properties)
        {
            string path;
            Object[] objects = Load(type, out path);
            string untouched = Saved(path, objects);
            string target = "'AssetPath': '" + path + "'" + (sub == type ? string.Empty : ", 'Sub': '" + sub + "'");
            Ok("EditAsset", Spec("{'Targets': [{" + target + ", 'Properties': {" + properties + "}}]}"));
            Assert.IsFalse(objects.Any(o => EditorUtility.IsDirty(o)));
            Assert.AreEqual(untouched, Saved(path, objects));
        }

        static string Saved(string path, Object[] objects)
        {
            foreach (Object o in objects)
            {
                EditorUtility.SetDirty(o);
            }
            AssetDatabase.SaveAssetIfDirty(AssetDatabase.LoadMainAssetAtPath(path));
            return Text(path);
        }

        [Test]
        public void RemapReferenceWritesAShaderVariantCollection()
        {
            string one = NewShader("One");
            string two = NewShader("Two");
            string path = NewVariants(one);
            AssetDatabase.SaveAssetIfDirty(AssetDatabase.LoadMainAssetAtPath(path));
            StringAssert.Contains(AssetDatabase.AssetPathToGUID(one), Text(path));
            Ok("RemapReference", "-from=" + one + " -to=" + two + " -scandir=" + path + " -apply");
            StringAssert.DoesNotContain(AssetDatabase.AssetPathToGUID(one), Text(path));
            StringAssert.Contains(AssetDatabase.AssetPathToGUID(two), Text(path));
        }
    }
}
