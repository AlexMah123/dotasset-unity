using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace DotAsset.Tests
{
    // The JSON a caller reads: the keys of every export, report, fix spec, plan entry, run result and journal with their
    // types, against tests/frozen/formats.json. Each test makes assets that bring out all keys of its run.
    // tests/test_surface.py checks that no key the source writes is missing there.
    public sealed class FrozenFormatTests : RunFixture
    {
        const string GhostGuid = "0123456789abcdef0123456789abcdef";

        EditorBuildSettingsScene[] buildScenes;

        [SetUp]
        public void KeepBuildSettings()
        {
            buildScenes = EditorBuildSettings.scenes;
        }

        [TearDown]
        public void RestoreBuildSettings()
        {
            EditorBuildSettings.scenes = buildScenes;
        }

        static Shape ExportShape(params string[] values)
        {
            return new Shape(new[] { "Options", "Platforms", "PropertyInfo" }, new[] { "Properties", "Inherited", "Default" }.Concat(values).ToArray());
        }

        // Export for a prefab whose own loading logs an error, which the run counts.
        static JObject ExportBroken(string run, string asset, string args = "")
        {
            RunResult r = Run(run, args, asset);
            Assert.IsNotEmpty(r.Outputs, string.Join("\n", r.Lines.ToArray()));
            return JObject.Parse(File.ReadAllText(Absolute(r.Outputs.Last())));
        }

        static void Check(string group, Shape shape)
        {
            Check(new Dictionary<string, Shape> { { group, shape } });
        }

        static void Check(Dictionary<string, Shape> groups)
        {
            Frozen.Check("formats", groups.ToDictionary(g => g.Key, g => g.Value.Read()));
        }

        static T Load<T>(string path) where T : Object
        {
            return AssetDatabase.LoadAssetAtPath<T>(path);
        }

        static string SavePrefab(GameObject root)
        {
            string path = Folder + "/" + root.name + ".prefab";
            PrefabUtility.SaveAsPrefabAsset(root, path);
            Object.DestroyImmediate(root);
            return path;
        }

        static GameObject Child(GameObject parent, string name, params Type[] components)
        {
            var child = new GameObject(name, components);
            child.transform.SetParent(parent.transform, false);
            return child;
        }

        static GameObject Instance(string prefab, GameObject parent)
        {
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(Load<GameObject>(prefab));
            instance.transform.SetParent(parent.transform, false);
            return instance;
        }

        // A prefab with an instance of another that has every kind of override, an instance of a deleted prefab, a missing
        // script and the GameObject fields that are left out at their default.
        static string HostPrefab()
        {
            // Unity logs about the deleted prefab. Set here, the setting made in SetUp does not reach the test body.
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            var twin = new GameObject("Twin", typeof(BoxCollider), typeof(BoxCollider), typeof(BoxCollider), typeof(AudioSource), typeof(RunTestOld));
            Child(twin, "Gone");
            Child(twin, "Gone");
            Child(twin, "Mesh", typeof(MeshFilter), typeof(MeshRenderer)).GetComponent<MeshRenderer>().sharedMaterials = new[] { null, Load<Material>(Red), null };
            string gonePath = Folder + "/Gone.mat";
            AssetDatabase.CreateAsset(new Material(Load<Material>(Red)), gonePath);
            string twinPath = SavePrefab(twin);
            string lostPath = SavePrefab(new GameObject("Lost"));

            var host = new GameObject("Host", typeof(BoxCollider), typeof(BoxCollider), typeof(RunTestNew));
            host.tag = "Player";
            host.layer = 4;
            GameObjectUtility.SetStaticEditorFlags(host, StaticEditorFlags.BatchingStatic);
            host.SetActive(false);
            GameObject instance = Instance(twinPath, host);
            instance.GetComponents<BoxCollider>()[1].isTrigger = true;
            instance.transform.Find("Mesh").GetComponent<MeshRenderer>().sharedMaterials = new[] { Load<Material>(Red), null, Load<Material>(gonePath) };
            instance.GetComponent<AudioSource>().volume = 0.5f;
            PrefabUtility.RecordPrefabInstancePropertyModifications(instance.GetComponent<AudioSource>());
            instance.AddComponent<Rigidbody>();
            Object.DestroyImmediate(instance.GetComponent<AudioSource>());
            Object.DestroyImmediate(instance.GetComponents<BoxCollider>()[2]);
            Object.DestroyImmediate(instance.transform.GetChild(1).gameObject);
            Object.DestroyImmediate(instance.transform.GetChild(0).gameObject);
            Child(instance, "Added");
            Instance(lostPath, host);
            string path = SavePrefab(host);
            AssetDatabase.DeleteAsset(lostPath);
            AssetDatabase.DeleteAsset(gonePath);
            return path;
        }

        // Rewrite for a script reference. Imported as a new asset: Unity 2022.3 crashes when it reloads a component that
        // loses its script.
        static void Replace(string asset, string from, string to)
        {
            string text = Text(asset);
            StringAssert.Contains(from, text);
            AssetDatabase.DeleteAsset(asset);
            File.WriteAllText(Absolute(asset), text.Replace(from, to));
            AssetDatabase.ImportAsset(asset);
        }

        // The missing script of Ghost.prefab.
        static string GhostPrefab()
        {
            string ghost = SavePrefab(new GameObject("Ghost", typeof(BoxCollider), typeof(RunTestOld)));
            Replace(ghost, AssetDatabase.AssetPathToGUID(ScriptPath<RunTestOld>()), GhostGuid);
            return ghost;
        }

        // A script whose file is there without a class Unity knows.
        static string LeftOutPrefab()
        {
            string left = SavePrefab(new GameObject("LeftOut", typeof(RunTestOld)));
            Replace(left, AssetDatabase.AssetPathToGUID(ScriptPath<RunTestOld>()), AssetDatabase.AssetPathToGUID("Packages/com.alexmah.dotasset.tests/Runtime/RunTestLeftOut.cs"));
            return left;
        }

        [Test]
        public void PrefabExport()
        {
            string host = HostPrefab();
            var outer = new GameObject("Outer");
            Instance(host, outer);
            Child(outer, "Unnamed").layer = 20;
            string outerPath = SavePrefab(outer);
            // A drawn shape and a solid one, for the keys of Bounds.
            string block = SavePrefab(GameObject.CreatePrimitive(PrimitiveType.Cube));
            Shape shape = ExportShape()
                .Add(Export("PrefabExport", block))
                .Add(Export("PrefabExport", Crate))
                .Add(Export("PrefabExport", Heavy))
                .Add(ExportBroken("PrefabExport", host))
                .Add(ExportBroken("PrefabExport", host, "-full -expand"))
                .Add(Export("PrefabExport", GhostPrefab()))
                .Add(Export("PrefabExport", LeftOutPrefab()))
                .Add(ExportBroken("PrefabExport", outerPath, "-subtree=Outer/Host/Twin"))
                .Add(ExportBroken("PrefabExport", outerPath));
            Check("PrefabExport", shape);
        }

        [Test]
        public void SceneExport()
        {
            string host = HostPrefab();
            string path = Folder + "/Hosts.unity";
            Ok("CreateAsset", Spec("{'Assets': [{'Kind': 'Scene', 'Path': '" + path + "', 'Ops': [{'Op': 'AddPrefabInstance', 'Prefab': '" + host + "', 'Name': 'Host'}]}]}"));
            Shape shape = ExportShape().Add(Export("SceneExport", Scene)).Add(ExportBroken("SceneExport", path, "-full -expand"));
            Scene open = EditorSceneManager.OpenScene(Scene, OpenSceneMode.Additive);
            try
            {
                EditorSceneManager.MarkSceneDirty(open);
                shape.Add(Export("SceneExport", Scene));
            }
            finally
            {
                EditorSceneManager.CloseScene(open, true);
            }
            Check("SceneExport", shape);
        }

        [Test]
        public void AssetExport()
        {
            string path = Folder + "/Holder.asset";
            var holder = ScriptableObject.CreateInstance<RunTestHolder>();
            AssetDatabase.CreateAsset(holder, path);
            AssetDatabase.AddObjectToAsset(new Material(Load<Material>(Red)) { name = "Sub" }, path);
            AssetDatabase.SaveAssetIfDirty(holder);
            Check("AssetExport", ExportShape().Add(Export("AssetExport", path, "-full")).Add(Export("AssetExport", Red)));
        }

        // Every kind of shader property and a keyword behind a toggle. broken goes outside the program: the import of
        // Unity 6.7 reports no error in there, that of the older versions does.
        static string RimShader(string name, string broken = "")
        {
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            string path = Folder + "/" + name + ".shader";
            File.WriteAllText(Absolute(path), @"Shader ""DotAsset Test/" + name + @"""
{
    Properties
    {
        _Color (""Tint"", Color) = (1, 0.5, 0, 1)
        _Gloss (""Gloss"", Range(0, 1)) = 0.5
        _MainTex (""Main"", 2D) = ""white"" {}
        [Normal] _BumpMap (""Normal"", 2D) = ""bump"" {}
        [Toggle(_RIM)] _UseRim (""Rim"", Float) = 0
        [HideInInspector] _SrcBlend (""Src"", Float) = 1
    }
    SubShader
    {" + broken + @"
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma shader_feature_local _RIM
            float4 vert(float4 v : POSITION) : SV_POSITION { return UnityObjectToClipPos(v); }
            fixed4 frag() : SV_Target { return 1; }
            ENDCG
        }
    }
}
");
            AssetDatabase.ImportAsset(path);
            return path;
        }

        static string RimMaterial(string shader, string name)
        {
            string path = Folder + "/" + name + ".mat";
            AssetDatabase.CreateAsset(new Material(Load<Shader>(shader)), path);
            return path;
        }

        [Test]
        public void MaterialExport()
        {
            string rim = RimMaterial(RimShader("Rim"), "Rim");
            var material = Load<Material>(rim);
            material.SetFloat("_Gloss", 0.25f);
            material.renderQueue = 2460;
            material.EnableKeyword("_STRAY");
            EditorUtility.SetDirty(material);
            AssetDatabase.SaveAssetIfDirty(material);
            Rewrite(rim, "    - _Gloss: 0.25", "    - _Gloss: 0.25\n    - _Old: 1");
            string child = Folder + "/Child.mat";
            Ok("CreateAsset", Spec("{'Assets': [{'Kind': 'Material', 'Path': '" + child + "', 'Parent': '" + rim + "', 'Properties': {'_Color': [0, 1, 0, 1]}}]}"));
            string broken = RimMaterial(RimShader("Broken", "syntax error"), "Broken");
            Shape shape = ExportShape()
                .Add(Export("MaterialExport", rim))
                .Add(Export("MaterialExport", rim, "-full"))
                .Add(Export("MaterialExport", child))
                .Add(Export("MaterialExport", broken))
                .Add(Export("MaterialExport", Red));
            Check("MaterialExport", shape);
        }

        // Draws, so its keys are only read with run_editmode.py --graphics.
        [Test]
        public void PictureExport()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
            {
                Assert.Ignore("no graphics device, run_editmode.py --graphics gives one");
            }
            Check("PictureExport", ExportShape().Add(Export("PictureExport", Red)).Add(Export("PictureExport", Red, "-view=front,top -size=64")));
        }

        [Test]
        public void ShaderExport()
        {
            var shape = new Shape(new[] { "Options", "Properties" }, new[] { "Default" })
                .Add(Export("ShaderExport", RimShader("Rim")))
                .Add(Export("ShaderExport", RimShader("Broken", "syntax error")))
                .Add(Export("ShaderExport", null, "-shader=Standard"));
            Check("ShaderExport", shape);
        }

        [Test]
        public void AnimatorControllerExport()
        {
            string wave = NewClip();
            string path = Folder + "/Hero.controller";
            string mask = Folder + "/Upper.mask";
            AssetDatabase.CreateAsset(new AvatarMask(), mask);
            AnimatorController hero = AnimatorController.CreateAnimatorControllerAtPath(path);
            foreach (AnimatorControllerParameterType type in Enum.GetValues(typeof(AnimatorControllerParameterType)))
            {
                hero.AddParameter(type.ToString(), type);
            }
            AnimatorStateMachine root = hero.layers[0].stateMachine;
            AnimatorState idle = root.AddState("Idle");
            AnimatorState run = root.AddState("Run");
            idle.motion = Load<AnimationClip>(wave);
            idle.tag = "Calm";
            idle.speedParameterActive = idle.timeParameterActive = idle.mirrorParameterActive = idle.cycleOffsetParameterActive = true;
            idle.speedParameter = idle.timeParameter = idle.cycleOffsetParameter = "Float";
            idle.mirrorParameter = "Bool";
            idle.iKOnFeet = true;
            idle.AddStateMachineBehaviour<RunTestBehaviour>();
            idle.AddStateMachineBehaviour<RunTestGoneBehaviour>();
            AnimatorStateTransition full = idle.AddTransition(run);
            full.name = "Go";
            full.solo = full.mute = full.hasExitTime = full.canTransitionToSelf = true;
            full.offset = 0.1f;
            full.interruptionSource = TransitionInterruptionSource.Source;
            full.AddCondition(AnimatorConditionMode.Greater, 0.5f, "Float");
            run.AddExitTransition();
            root.AddAnyStateTransition(run);
            root.AddEntryTransition(run);
            AnimatorStateMachine sub = root.AddStateMachine("Sub");
            sub.AddState("Inner");
            sub.AddStateMachine("Deeper").AddState("Innermost");
            idle.AddTransition(sub);
            root.AddStateMachineTransition(sub, run);
            foreach (BlendTreeType type in new[] { BlendTreeType.Simple1D, BlendTreeType.FreeformCartesian2D, BlendTreeType.Direct })
            {
                BlendTree tree;
                hero.CreateBlendTreeInController(type.ToString(), out tree);
                tree.blendType = type;
                tree.blendParameter = tree.blendParameterY = "Float";
                tree.AddChild(Load<AnimationClip>(wave));
                ChildMotion[] children = tree.children;
                children[0].mirror = true;
                children[0].directBlendParameter = "Float";
                tree.children = children;
            }
            hero.AddLayer("Synced");
            AnimatorControllerLayer[] layers = hero.layers;
            layers[1].syncedLayerIndex = 0;
            layers[1].avatarMask = Load<AvatarMask>(mask);
            hero.layers = layers;
            AssetDatabase.SaveAssetIfDirty(hero);
            Replace(path, AssetDatabase.AssetPathToGUID(ScriptPath<RunTestGoneBehaviour>()), GhostGuid);
            Check("AnimatorControllerExport", ExportShape().Add(Export("AnimatorControllerExport", path)).Add(Export("AnimatorControllerExport", Door)));
        }

        // A model with one animated node, the smallest there is in text.
        const string Model = @"<?xml version=""1.0"" encoding=""utf-8""?>
<COLLADA xmlns=""http://www.collada.org/2005/11/COLLADASchema"" version=""1.4.1"">
<asset><unit name=""meter"" meter=""1""/><up_axis>Y_UP</up_axis></asset>
<library_animations><animation id=""move"">
<source id=""i""><float_array id=""ia"" count=""2"">0 1</float_array><technique_common><accessor source=""#ia"" count=""2"" stride=""1""><param name=""TIME"" type=""float""/></accessor></technique_common></source>
<source id=""o""><float_array id=""oa"" count=""2"">0 2</float_array><technique_common><accessor source=""#oa"" count=""2"" stride=""1""><param name=""X"" type=""float""/></accessor></technique_common></source>
<source id=""n""><Name_array id=""na"" count=""2"">LINEAR LINEAR</Name_array><technique_common><accessor source=""#na"" count=""2"" stride=""1""><param name=""INTERPOLATION"" type=""name""/></accessor></technique_common></source>
<sampler id=""s""><input semantic=""INPUT"" source=""#i""/><input semantic=""OUTPUT"" source=""#o""/><input semantic=""INTERPOLATION"" source=""#n""/></sampler>
<channel source=""#s"" target=""Arm/translate.X""/></animation></library_animations>
<library_geometries><geometry id=""g"" name=""Tri""><mesh>
<source id=""p""><float_array id=""pa"" count=""9"">0 0 0 1 0 0 0 1 0</float_array><technique_common><accessor source=""#pa"" count=""3"" stride=""3""><param name=""X"" type=""float""/><param name=""Y"" type=""float""/><param name=""Z"" type=""float""/></accessor></technique_common></source>
<vertices id=""v""><input semantic=""POSITION"" source=""#p""/></vertices>
<triangles count=""1""><input semantic=""VERTEX"" source=""#v"" offset=""0""/><p>0 1 2</p></triangles></mesh></geometry></library_geometries>
<library_visual_scenes><visual_scene id=""S"" name=""S""><node id=""Root"" name=""Root""><node id=""Arm"" name=""Arm""><translate sid=""translate"">0 0 0</translate><instance_geometry url=""#g""/></node></node></visual_scene></library_visual_scenes>
<scene><instance_visual_scene url=""#S""/></scene>
</COLLADA>
";

        // With clips set by hand, or on Unity's own.
        internal static string NewModel(bool defaults = false)
        {
            string path = Folder + "/Arm.dae";
            File.WriteAllText(Absolute(path), Model);
            AssetDatabase.ImportAsset(path);
            var importer = (ModelImporter)AssetImporter.GetAtPath(path);
            importer.clipAnimations = defaults ? new ModelImporterClipAnimation[0] : importer.defaultClipAnimations;
            importer.SaveAndReimport();
            return path;
        }

        // Every kind of key, event argument and curve.
        static string FullClip()
        {
            string path = NewClip();
            var clip = Load<AnimationClip>(path);
            var curve = new AnimationCurve(new Keyframe(0, 0), new Keyframe(1, 1), new Keyframe(2, 0) { weightedMode = WeightedMode.Both });
            AnimationUtility.SetKeyBroken(curve, 1, true);
            AnimationUtility.SetKeyLeftTangentMode(curve, 1, AnimationUtility.TangentMode.Linear);
            AnimationUtility.SetKeyRightTangentMode(curve, 0, AnimationUtility.TangentMode.Constant);
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("", typeof(Transform), "m_LocalPosition.y"), curve);
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("", typeof(Animator), "Spine Front-Back"), AnimationCurve.Linear(0, 0, 1, 1));
            AnimationUtility.SetAnimationEvents(clip, new[]
            {
                new AnimationEvent { time = 0.5f, functionName = "Plain" },
                new AnimationEvent
                {
                    time = 0.75f, functionName = "Full", floatParameter = 1, intParameter = 2, stringParameter = "x",
                    objectReferenceParameter = Load<Material>(Red),
                },
            });
            AnimationClipSettings settings = AnimationUtility.GetAnimationClipSettings(clip);
            settings.hasAdditiveReferencePose = true;
            settings.additiveReferencePoseClip = clip;
            AnimationUtility.SetAnimationClipSettings(clip, settings);
            AssetDatabase.SaveAssetIfDirty(clip);
            return path;
        }

        [Test]
        public void AnimationClipExport()
        {
            string full = FullClip();
            string old = Folder + "/Old.anim";
            AssetDatabase.CreateAsset(new AnimationClip { legacy = true }, old);
            Shape shape = ExportShape("Value")
                .Add(Export("AnimationClipExport", full))
                .Add(Export("AnimationClipExport", full, "-nokeys"))
                .Add(Export("AnimationClipExport", old))
                .Add(Export("AnimationClipExport", NewModel()));
            Check("AnimationClipExport", shape);
        }

        static Type TimelineType(string name)
        {
            return Type.GetType("UnityEngine.Timeline." + name + ", Unity.Timeline");
        }

        static void Set(object target, string property, object value)
        {
            for (Type t = target.GetType(); t != null; t = t.BaseType)
            {
                PropertyInfo p = t.GetProperty(property, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (p != null && p.CanWrite)
                {
                    p.SetValue(target, p.PropertyType.IsEnum ? Enum.ToObject(p.PropertyType, value) : value, null);
                    return;
                }
            }
            Assert.Fail(target.GetType().Name + " has no " + property + " to set");
        }

        [Test]
        public void TimelineExport()
        {
            Type timelineType = TimelineType("TimelineAsset");
            if (timelineType == null)
            {
                Assert.Ignore("the project has no com.unity.timeline, TimelineExport is checked where it is installed");
            }
            Type trackType = TimelineType("TrackAsset");
            Type animationTrack = TimelineType("AnimationTrack");
            Type emitter = TimelineType("SignalEmitter");
            string path = Folder + "/Intro.playable";
            string hit = Folder + "/Hit.signal";
            AssetDatabase.CreateAsset(ScriptableObject.CreateInstance(TimelineType("SignalAsset")), hit);
            AssetDatabase.CreateAsset(ScriptableObject.CreateInstance(timelineType), path);
            Object timeline = AssetDatabase.LoadMainAssetAtPath(path);
            var wave = Load<AnimationClip>(NewClip());
            MethodInfo createTrack = timelineType.GetMethod("CreateTrack", new[] { typeof(Type), trackType, typeof(string) });
            MethodInfo createClip = animationTrack.GetMethod("CreateClip", new[] { typeof(AnimationClip) });
            MethodInfo createMarker = trackType.GetMethod("CreateMarker", new[] { typeof(Type), typeof(double) });

            object body = createTrack.Invoke(timeline, new object[] { animationTrack, null, "Body" });
            // Two clips that overlap blend. Alone, a clip eases and holds before and after.
            object first = createClip.Invoke(body, new object[] { wave });
            object second = createClip.Invoke(body, new object[] { wave });
            Set(second, "start", 0.5);
            Set(first, "easeInDuration", 0.1);
            Set(second, "easeOutDuration", 0.1);
            Set(first, "preExtrapolationMode", 1);
            Set(second, "postExtrapolationMode", 1);
            object plain = createMarker.Invoke(body, new object[] { emitter, 0.5 });
            object flagged = createMarker.Invoke(body, new object[] { emitter, 1.0 });
            foreach (object marker in new[] { plain, flagged })
            {
                Set(marker, "asset", AssetDatabase.LoadMainAssetAtPath(hit));
            }
            Set(plain, "retroactive", false);
            Set(plain, "emitOnce", false);
            Set(flagged, "retroactive", true);
            Set(flagged, "emitOnce", true);
            object recorded = createTrack.Invoke(timeline, new object[] { animationTrack, null, "Recorded" });
            animationTrack.GetMethod("CreateInfiniteClip").Invoke(recorded, new object[] { "Recorded" });
            AnimationUtility.SetEditorCurve((AnimationClip)animationTrack.GetProperty("infiniteClip").GetValue(recorded, null),
                EditorCurveBinding.FloatCurve("", typeof(Transform), "m_LocalPosition.x"), AnimationCurve.Linear(0, 0, 1, 2));
            Set(recorded, "muted", true);
            Set(recorded, "locked", true);
            createTrack.Invoke(timeline, new object[] { TimelineType("GroupTrack"), null, "Group" });
            // A clip asset from outside the Timeline package lists its fields.
            object playable = createTrack.Invoke(timeline, new object[] { TimelineType("PlayableTrack"), null, "Own" });
            trackType.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .First(m => m.Name == "CreateClip" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0)
                .MakeGenericMethod(typeof(RunTestPlayable)).Invoke(playable, null);
            timelineType.GetMethod("CreateMarkerTrack", Type.EmptyTypes).Invoke(timeline, null);
            object markers = timelineType.GetProperty("markerTrack").GetValue(timeline, null);
            Set(createMarker.Invoke(markers, new object[] { emitter, 2.0 }), "asset", AssetDatabase.LoadMainAssetAtPath(hit));
            EditorUtility.SetDirty(timeline);
            AssetDatabase.SaveAssetIfDirty(timeline);
            Shape shape = ExportShape().Add(Export("TimelineExport", path));

            Set(timeline, "durationMode", 1);
            Set(timeline, "fixedDuration", 4.0);
            shape.Add(Export("TimelineExport", path));
            Check("TimelineExport", shape);
        }

        [Test]
        public void ImporterExport()
        {
            string rock = Folder + "/Rock.png";
            string sheet = Folder + "/Sheet.png";
            WritePng(rock);
            WritePng(sheet);
            Ok("EditImporter", Spec(@"{'Targets': [{'AssetPath': '" + rock + @"', 'Texture': {'Platforms': {'Android': {'MaxSize': 1024}}}},
                {'AssetPath': '" + sheet + @"', 'Texture': {'TextureType': 'Sprite', 'SpriteMode': 'Multiple',
                  'Sprites': [{'Name': 'a', 'Rect': [0, 0, 2, 2]}]}}]}") + " -apply");
            string fence = Folder + "/Fence.png";
            WritePng(fence);
            Ok("EditImporter", Spec("{'Targets': [{'AssetPath': '" + fence + "', 'Texture': {'WrapMode': 'Repeat', 'WrapModeV': 'Clamp', 'WrapModeW': 'Mirror', 'Platforms': {'Android': {'MaxSize': 1024}}}}]}") + " -apply");
            string beep = Folder + "/Beep.wav";
            string song = Folder + "/Song.wav";
            AudioImportTests.WriteWav(beep);
            AudioImportTests.WriteWav(song);
            Ok("EditImporter", Spec("{'Targets': [{'AssetPath': '" + song + @"', 'Audio': {'SampleRateSetting': 'OverrideSampleRate', 'SampleRate': 22050,
                'Platforms': {'Android': {'Quality': 0.5}, 'Standalone': {'SampleRateSetting': 'PreserveSampleRate'}}}}]}") + " -apply");
            string model = NewModel();
            Check(new Dictionary<string, Shape>
            {
                { "ImporterExport audio", ExportShape().Add(Export("ImporterExport", beep)).Add(Export("ImporterExport", song)) },
                { "ImporterExport texture", ExportShape().Add(Export("ImporterExport", rock)).Add(Export("ImporterExport", fence)) },
                { "ImporterExport sprites", ExportShape().Add(Export("ImporterExport", sheet)) },
                { "ImporterExport model", ExportShape().Add(Export("ImporterExport", model)).Add(Export("ImporterExport", NewModel(true))) },
            });
        }

        [Test]
        public void AssetReferenceExport()
        {
            Shape shape = ExportShape()
                .Add(Export("AssetReferenceExport", Crate, "-scandir=" + Folder))
                .Add(Export("AssetReferenceExport", Crate, "-recursive -scandir=" + Folder));
            Check("AssetReferenceExport", shape);
        }

        [Test]
        public void TypeCatalogExport()
        {
            // A tooltip, an enum, a list, a struct, and a type Unity cannot make.
            Shape shape = ExportShape()
                .Add(Export("TypeCatalogExport", null, "-filter=RunTestCatalog"))
                .Add(Export("TypeCatalogExport", null, "-filter=Collider2D -kind=component"));
            Check("TypeCatalogExport", shape);
        }

        [Test]
        public void CommandCatalogExport()
        {
            var rejected = (IDictionary<string, string>)CommandRegistry.Rejected;
            rejected["MoveFrozenProbe"] = "only for this test";
            try
            {
                Check("CommandCatalogExport", ExportShape().Add(Export("CommandCatalogExport", null)));
            }
            finally
            {
                rejected.Remove("MoveFrozenProbe");
            }
        }

        // The report of an audit and the fix spec it names.
        static void Audit(string run, string args)
        {
            AuditReport(run, Report(run, 3, args, Folder));
        }

        static void AuditReport(string run, JObject report)
        {
            var groups = new Dictionary<string, Shape> { { run, new Shape(new[] { "Rules", "Counts" }).Add(report) } };
            string fix = (string)report["FixSpec"];
            if (fix != null)
            {
                groups[run + " fix"] = new Shape().Add(JObject.Parse(File.ReadAllText(Absolute(fix))));
            }
            Check(groups);
        }

        [Test]
        public void AuditMaterial()
        {
            string rim = RimMaterial(RimShader("Rim"), "Rim");
            var material = Load<Material>(rim);
            material.EnableKeyword("_STRAY");
            EditorUtility.SetDirty(material);
            AssetDatabase.SaveAssetIfDirty(material);
            Rewrite(rim, "    - _Gloss: 0.5", "    - _Gloss: 0.5\n    - _Old: 1");
            RimMaterial(RimShader("Broken", "syntax error"), "Broken");
            Audit("AuditMaterial", "-dropkeywords");
        }

        [Test]
        public void AuditTexture()
        {
            // T1 to T5 and T8 with their fixes. T6 turns mipmaps on, which T5 turns off, on the same key.
            string icon = Folder + "/Icon_n.png";
            var texture = new Texture2D(512, 512);
            File.WriteAllBytes(Absolute(icon), texture.EncodeToPNG());
            File.WriteAllBytes(Absolute(Folder + "/Icon_mask.png"), texture.EncodeToPNG());
            Object.DestroyImmediate(texture);
            AssetDatabase.ImportAsset(icon);
            AssetDatabase.ImportAsset(Folder + "/Icon_mask.png");
            Ok("EditImporter", Spec(@"{'Targets': [{'AssetPaths': ['" + icon + "', '" + Folder + @"/Icon_mask.png'],
                'Texture': {'Compression': 'Uncompressed', 'ReadWrite': true, 'Mipmaps': false}}]}") + " -apply");
            Audit("AuditTexture", "-maxsize=256");
        }

        [Test]
        public void AuditMesh()
        {
            // PhysX logs about the collider.
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            var quad = new Mesh { name = "Quad", vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, triangles = new[] { 0, 2, 1 } };
            AssetDatabase.CreateAsset(quad, Folder + "/Quad.asset");
            var rig = new GameObject("Rig", typeof(Rigidbody), typeof(LODGroup));
            GameObject body = Child(rig, "Body", typeof(MeshFilter), typeof(MeshRenderer));
            body.GetComponent<MeshFilter>().sharedMesh = quad;
            body.GetComponent<MeshRenderer>().sharedMaterials = new Material[1];
            Child(rig, "Hull", typeof(MeshCollider)).GetComponent<MeshCollider>().sharedMesh = quad;
            rig.GetComponent<LODGroup>().SetLODs(new[] { new LOD(0.5f, new Renderer[0]) });
            SavePrefab(rig);
            Audit("AuditMesh", "-triangles=0");
        }

        [Test]
        public void AuditAudio()
        {
            typeof(EditorWindow).Assembly.GetType("UnityEditor.Audio.AudioMixerController")
                .GetMethod("CreateMixerControllerAtPath", BindingFlags.Public | BindingFlags.Static)
                .Invoke(null, new object[] { Folder + "/Main.mixer" });
            SavePrefab(new GameObject("Speaker", typeof(AudioSource)));
            Audit("AuditAudio", "");
        }

        [Test]
        public void AuditAll()
        {
            // One audit with counts and a fix spec, one refused for its error.
            string rim = RimMaterial(RimShader("Rim"), "Rim");
            var material = Load<Material>(rim);
            material.EnableKeyword("_STRAY");
            EditorUtility.SetDirty(material);
            AssetDatabase.SaveAssetIfDirty(material);
            RunResult r = Run("AuditAll", "-dropkeywords -maxsize=100", Folder);
            Assert.AreEqual(1, r.ExitCode, string.Join("\n", r.Lines.ToArray()));
            var report = JObject.Parse(File.ReadAllText(Absolute(r.Outputs[0])));
            Check(new Dictionary<string, Shape> { { "AuditAll", new Shape(new[] { "Counts" }).Add(report) } });
        }

        [Test]
        public void AuditUnusedAsset()
        {
            RimMaterial(RimShader("Rim"), "Rim");
            AuditReport("AuditUnusedAsset", Report("AuditUnusedAsset", 3, "-buildonly -scandir=" + Folder));
        }

        [Test]
        public void AuditMissingReference()
        {
            // R2, a script that is gone, one whose file is there, and an empty script reference, whose class the file names.
            GhostPrefab();
            LeftOutPrefab();
            string empty = SavePrefab(new GameObject("Empty", typeof(RunTestOld)));
            Replace(empty, "m_Script: {fileID: 11500000, guid: " + AssetDatabase.AssetPathToGUID(ScriptPath<RunTestOld>()) + ", type: 3}", "m_Script: {fileID: 0}");
            // R1 and R3, a deleted material, and R4, a deleted prefab.
            string green = Folder + "/Green.mat";
            AssetDatabase.CreateAsset(new Material(Load<Material>(Red)), green);
            var wall = new GameObject("Wall", typeof(MeshRenderer));
            wall.GetComponent<MeshRenderer>().sharedMaterials = new[] { Load<Material>(green) };
            SavePrefab(wall);
            AssetDatabase.DeleteAsset(green);
            HostPrefab();
            // R5, data of a class that is gone.
            string data = Folder + "/Ref.asset";
            var holder = ScriptableObject.CreateInstance<RunTestRefHolder>();
            holder.item = new RunTestRefItem { x = 7 };
            AssetDatabase.CreateAsset(holder, data);
            Replace(data, "class: RunTestRefItem", "class: RunTestRefGone");
            string moved = Folder + "/Moved.asset";
            var other = ScriptableObject.CreateInstance<RunTestRefHolder>();
            other.item = new RunTestRefItem { x = 8 };
            AssetDatabase.CreateAsset(other, moved);
            Replace(moved, "ns: DotAsset.Tests,", "ns: DotAsset.Gone,");
            // R6, a clip whose object is gone.
            var player = new GameObject("Player", typeof(Animator));
            Child(player, "Leg");
            var swing = Load<AnimationClip>(NewClip());
            AnimationUtility.SetEditorCurve(swing, EditorCurveBinding.FloatCurve("Leg", typeof(Transform), "m_LocalPosition.x"), AnimationCurve.Linear(0, 0, 1, 2));
            AnimatorController controller = AnimatorController.CreateAnimatorControllerAtPathWithClip(Folder + "/Player.controller", swing);
            AssetDatabase.SaveAssetIfDirty(controller);
            player.GetComponent<Animator>().runtimeAnimatorController = controller;
            SavePrefab(player);
            // R7, a call to a method that is gone.
            var menu = new GameObject("Menu", typeof(RunTestEvents));
            var events = menu.GetComponent<RunTestEvents>();
            UnityEditor.Events.UnityEventTools.AddVoidPersistentListener(events.plain, events.Fire);
            Rewrite(SavePrefab(menu), "m_MethodName: Fire", "m_MethodName: Play");

            Audit("AuditMissingReference", "-deep");
        }

        // The keys of a dry run's plan entries, each kind for itself: an Action, or a change of a value.
        static void Plan(Dictionary<string, Shape> kinds, RunResult r)
        {
            Assert.AreEqual(0, r.ExitCode, string.Join("\n", r.Lines.ToArray()));
            Assert.IsNotEmpty(r.Plan, r.RunName + " planned nothing");
            foreach (JObject entry in r.Plan)
            {
                string kind = (string)entry["Action"] ?? "change " + r.RunName;
                if (!kinds.ContainsKey(kind))
                {
                    kinds[kind] = new Shape(null, new[] { "Before", "After" });
                }
                kinds[kind].Add(entry);
            }
        }

        [Test]
        public void Plans()
        {
            var kinds = new Dictionary<string, Shape>();
            string rock = Folder + "/Rock.png";
            string sheet = Folder + "/Sheet.png";
            WritePng(rock);
            WritePng(sheet);
            string wave = NewClip();
            string green = Folder + "/Green.mat";
            AssetDatabase.CreateAsset(new Material(Load<Material>(Red)), green);
            string rim = RimMaterial(RimShader("Rim"), "Rim");
            Rewrite(rim, "    - _Gloss: 0.5", "    - _Gloss: 0.5\n    - _Old: 1");
            AssetDatabase.AddObjectToAsset(new AnimationClip { name = "Inner" }, Door);
            var inner = AssetDatabase.LoadAllAssetsAtPath(Door).OfType<AnimationClip>().Single();
            AnimationUtility.SetEditorCurve(inner, EditorCurveBinding.FloatCurve("Body", typeof(Transform), "m_LocalPosition.x"), AnimationCurve.Linear(0, 0, 1, 2));
            AssetDatabase.SaveAssetIfDirty(Load<AnimatorController>(Door));

            Plan(kinds, Run("EditPrefab", Spec("{'Targets': [{'AssetPath': '" + Crate + @"', 'Ops': [
                {'Op': 'AddGameObject', 'Parent': 'Crate', 'Name': 'New'},
                {'Op': 'Set', 'Path': 'Crate', 'Component': 'Rigidbody', 'Properties': {'m_Mass': 6}}]}]}")));
            Plan(kinds, Run("EditScene", Spec("{'Targets': [{'AssetPath': '" + Scene + @"', 'Ops': [
                {'Op': 'Set', 'Path': 'Crate', 'Component': 'Rigidbody', 'Properties': {'m_Mass': 6}}]}]}")));
            Plan(kinds, Run("EditAsset", Spec("{'Targets': [{'AssetPath': '" + rim + "', 'Properties': {'m_CustomRenderQueue': 2450}}]}")));
            Plan(kinds, Run("EditMaterial", Spec("{'Targets': [{'AssetPath': '" + rim + "', 'Properties': {'_Gloss': 0.1}}]}")));
            Plan(kinds, Run("EditImporter", Spec("{'Targets': [{'AssetPath': '" + rock + @"', 'Texture': {'sRGB': false}, 'Properties': {'m_UserData': 'x'}},
                {'AssetPath': '" + sheet + @"', 'Texture': {'TextureType': 'Sprite', 'SpriteMode': 'Multiple', 'Sprites': [{'Name': 'a', 'Rect': [0, 0, 2, 2]}]}}]}")));
            Plan(kinds, Run("EditAnimatorController", Spec("{'Targets': [{'AssetPath': '" + Door + @"', 'Ops': [
                {'Op': 'AddState', 'Path': 'Third'}, {'Op': 'SetState', 'State': 'Opened', 'Speed': 2}]}]}")));
            Plan(kinds, Run("EditAnimationClip", Spec("{'Targets': [{'AssetPath': '" + wave + @"', 'FrameRate': 60, 'Settings': {'LoopTime': false}, 'Ops': [
                {'Op': 'SetCurve', 'Path': 'Body', 'Type': 'Transform', 'Property': 'm_LocalPosition.x', 'Keys': [{'Time': 0, 'Value': 1}]},
                {'Op': 'SetEvent', 'Time': 0.5, 'Function': 'Step'}]}]}")));
            Plan(kinds, Run("EditProjectSettings", Spec(@"{'Targets': [
                {'AssetPath': 'ProjectSettings/TagManager.asset', 'AddTags': ['DotAssetFrozen']},
                {'AssetPath': 'ProjectSettings/EditorBuildSettings.asset', 'Scenes': ['" + Scene + "']}]}")));
            Plan(kinds, Run("RebindAnimation", "-from=Body -to=Torso -scandir=" + Folder));
            Plan(kinds, Run("RebindAnimation", "-type=Transform -property=m_LocalPosition.x -toproperty=m_LocalPosition.y -scandir=" + Folder));
            Plan(kinds, Run("RenameShaderProperty", "-from=_Old -to=_Gloss -overwrite -scandir=" + Folder));
            Plan(kinds, Run("MoveAsset", "-from=" + Red + " -to=" + Folder + "/Moved.mat"));
            Plan(kinds, Run("DuplicateAsset", "-from=" + Red + " -to=" + Folder + "/Copy.mat"));
            // A render pipeline adds its own values to a new material.
            AssetDatabase.SaveAssetIfDirty(Load<Material>(green));
            Plan(kinds, Run("DeleteAsset", "-scandir=" + Folder, green, Door));
            Plan(kinds, Run("RemapReference", "-from=" + Red + " -to=" + green + " -scandir=" + Folder));
            Plan(kinds, Run("ResaveAsset", "", Red));

            Ok("DeleteAsset", "-apply -scandir=" + Folder, green);
            Plan(kinds, Run("UndoRun", "-run=last"));
            Ok("EditPrefab", Spec("{'Targets': [{'AssetPath': '" + Crate + "', 'Ops': [{'Op': 'Rename', 'Path': 'Crate/Mesh', 'NewName': 'Model'}]}]}") + " -apply");
            Plan(kinds, Run("UndoRun", "-run=last"));
            // The run that lists a scene, then its undo: undoing the one takes it off the list, undoing the other adds it.
            Ok("CreateAsset", Spec("{'Assets': [{'Kind': 'Scene', 'Path': '" + Folder + "/Listed.unity', 'AddToBuild': true}]}"));
            string id = Path.GetFileName(RunJournal.Find("last"));
            Plan(kinds, Run("UndoRun", "-run=" + id));
            Ok("UndoRun", "-run=" + id + " -apply");
            Plan(kinds, Run("UndoRun", "-run=" + Path.GetFileName(RunJournal.Find("last"))));

            // One group in the file, the kind leads each key.
            var all = new Dictionary<string, string>();
            foreach (var kind in kinds)
            {
                foreach (var key in kind.Value.Read())
                {
                    all[kind.Key + ": " + key.Key] = key.Value;
                }
            }
            Frozen.Check("formats", new Dictionary<string, Dictionary<string, string>> { { "Plan", all } });
        }

        // What a reader gets: a string that is not there is written as null.
        static JObject Written(JObject result)
        {
            return JObject.Parse(result.ToString());
        }

        [Test]
        public void RunResults()
        {
            // An empty list shows no item type, so the plan has an entry and the failed run a target.
            JObject dry = Ok("DeleteAsset", "-scandir=" + Folder, Door).ToJson();
            // One whose plan shows a value cut.
            string item = Folder + "/Sword.asset";
            AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<ItemDefinition>(), item);
            JObject cut = Ok("EditAsset", Spec("{'Targets': [{'AssetPath': '" + item + "', 'Properties': {'displayName': 'Sword'}}]}") + " -maxstring=2").ToJson();
            foreach (JObject entry in dry["Plan"].Concat(cut["Plan"]))
            {
                entry.RemoveAll();
            }
            JObject written = Ok("MaterialExport", "", Red).ToJson();
            JObject failed = Run("DeleteAsset", "-apply -scandir=" + Folder, Red).ToJson();
            Check(new Dictionary<string, Shape>
            {
                { "Run result", new Shape().Add(Written(written)) },
                { "Run result dry", new Shape().Add(Written(dry)).Add(Written(cut)) },
                { "Run result failed", new Shape().Add(Written(failed)) },
                { "Run result unknown", new Shape().Add(Written(new RunResult { RunName = "EditMaterial", Outcome = "unknown" }.ToJson())) },
            });
        }

        [Test]
        public void Journals()
        {
            RunJournal.Caller = "frozen";
            try
            {
                Ok("CreateAsset", Spec("{'Assets': [{'Kind': 'Scene', 'Path': '" + Folder + "/Listed.unity', 'AddToBuild': true}, {'Kind': 'Folder', 'Path': '" + Folder + "/New'}]}"));
            }
            finally
            {
                RunJournal.Caller = null;
            }
            string dir = RunJournal.Find("last");
            Ok("UndoRun", "-run=" + Path.GetFileName(dir) + " -apply");
            // A run that died leaves a log, which the next one finishes.
            RunJournal.TaskId = "frozen";
            try
            {
                var died = new RunJournal("EditMaterial");
                RunJournal.Current = died;
                RunJournal.Keep(Red);
                string left = DotAssetPaths.Combine(RunJournal.Root, died.Id);
                var lines = new Shape();
                foreach (string line in File.ReadAllLines(DotAssetPaths.Combine(left, "journal.log")))
                {
                    lines.Add(JObject.Parse(line));
                }
                RunJournal.Current = null;
                RunJournal.RecoverInterrupted();
                Check(new Dictionary<string, Shape>
                {
                    { "Journal", new Shape().Add(RunJournal.Load(DotAssetPaths.Combine(dir, RunJournal.FileName))) },
                    { "Journal log", lines },
                    { "Journal interrupted", new Shape().Add(RunJournal.Load(DotAssetPaths.Combine(left, RunJournal.FileName))) },
                });
            }
            finally
            {
                RunJournal.Current = null;
                RunJournal.TaskId = null;
            }
        }
    }
}
