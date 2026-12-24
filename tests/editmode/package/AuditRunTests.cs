using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace DotAsset.Tests
{
    // Every Audit run on a seeded issue: exit 3 with the issue, the fix spec its fix run takes, exit 0 after.
    // R2 and R5 of AuditMissingReference are in MigrateRunTests, next to the runs that fix them.
    public sealed class AuditRunTests : RunFixture
    {
        // A mesh renamed in the model: the file is still there, the part a prefab and a scene use is not.
        [Test]
        public void AuditMissingReferenceFindsARenamedPartOfAModelWithoutDeep()
        {
            // A model in text with one mesh, the smallest there is.
            const string collada = @"<?xml version=""1.0"" encoding=""utf-8""?>
<COLLADA xmlns=""http://www.collada.org/2005/11/COLLADASchema"" version=""1.4.1"">
<asset><unit name=""meter"" meter=""1""/><up_axis>Y_UP</up_axis></asset>
<library_geometries><geometry id=""g"" name=""Old""><mesh>
<source id=""p""><float_array id=""pa"" count=""9"">0 0 0 1 0 0 0 1 0</float_array><technique_common><accessor source=""#pa"" count=""3"" stride=""3""><param name=""X"" type=""float""/><param name=""Y"" type=""float""/><param name=""Z"" type=""float""/></accessor></technique_common></source>
<vertices id=""v""><input semantic=""POSITION"" source=""#p""/></vertices>
<triangles count=""1""><input semantic=""VERTEX"" source=""#v"" offset=""0""/><p>0 1 2</p></triangles></mesh></geometry></library_geometries>
<library_visual_scenes><visual_scene id=""S"" name=""S""><node id=""Root"" name=""Root""><node id=""Old"" name=""Old""><instance_geometry url=""#g""/></node></node></visual_scene></library_visual_scenes>
<scene><instance_visual_scene url=""#S""/></scene>
</COLLADA>
";
            string model = Folder + "/Part.dae";
            File.WriteAllText(DotAssetPaths.Absolute(model), collada);
            AssetDatabase.ImportAsset(model);
            string prefab = Folder + "/Part.prefab";
            string scene = Folder + "/Part.unity";
            Ok("CreateAsset", Spec(@"{'Assets': [{'Kind': 'Prefab', 'Path': '" + prefab + @"', 'Components': ['MeshFilter'],
                'Ops': [{'Op': 'Set', 'Path': 'Part', 'Component': 'MeshFilter', 'Properties': {'m_Mesh': {'Asset': '" + model + @"', 'Type': 'Mesh'}}}]},
                {'Kind': 'Scene', 'Path': '" + scene + @"', 'Ops': [{'Op': 'AddGameObject', 'Name': 'Part', 'Components': ['MeshFilter']},
                {'Op': 'Set', 'Path': 'Part', 'Component': 'MeshFilter', 'Properties': {'m_Mesh': {'Asset': '" + model + @"', 'Type': 'Mesh'}}}]}]}"));
            // The model as an instance, which names parts of the file too.
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(model));
            PrefabUtility.SaveAsPrefabAsset(instance, Folder + "/Instance.prefab");
            Object.DestroyImmediate(instance);
            Report("AuditMissingReference", 0, "", Folder);

            File.WriteAllText(DotAssetPaths.Absolute(model), collada.Replace("Old", "New"));
            AssetDatabase.ImportAsset(model, ImportAssetOptions.ForceUpdate);
            JObject report = Report("AuditMissingReference", 3, "", Folder);
            Assert.IsTrue(HasIssue(report, "R3", prefab), report.ToString());
            Assert.IsTrue(HasIssue(report, "R3", scene), report.ToString());
            // -deep does not open scenes, the check of parts still covers them and reports each hit once.
            report = Report("AuditMissingReference", 3, "-deep", Folder);
            Assert.AreEqual(1, report["Issues"].Count(i => (string)i["Rule"] == "R3" && (string)i["Asset"] == prefab), report.ToString());
            Assert.IsTrue(HasIssue(report, "R3", scene), report.ToString());
        }

        [Test]
        public void AuditMaterialWithDropKeywordsFindsAStrayKeywordAndItsFixRemovesIt()
        {
            const string keyword = "_DOTASSET_STRAY";
            Ok("EditMaterial", Spec(@"{'Targets': [{'AssetPath': '" + Red + @"', 'EnableKeywords': ['" + keyword + @"']}]}") + " -apply");
            JObject report = Report("AuditMaterial", 3, "-dropkeywords", Folder);
            Assert.IsTrue(HasIssue(report, "M5", Red), report.ToString());
            Assert.AreEqual("EditMaterial", (string)report["FixRun"]);
            Ok("EditMaterial", FixSpec(report) + " -apply");
            CollectionAssert.DoesNotContain(Export("MaterialExport", Red)["Keywords"].Select(k => (string)k).ToArray(), keyword);
            Assert.IsFalse(HasIssue(Report("AuditMaterial", AnyIssues, "", Folder), "M5", Red));
        }

        [Test]
        public void AuditMaterialFindsAStrayKeywordAndNamesCandidates()
        {
            // The toggle's keyword sorts after the other one, so only the toggle puts it first.
            string shader = Folder + "/Toggle.shader";
            File.WriteAllText(DotAssetPaths.Absolute(shader), @"Shader ""Hidden/DotAssetTest/Toggle""
{
    Properties { [Toggle(_RAW_NEW)] _Raw(""Raw"", Float) = 0 }
    SubShader
    {
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma shader_feature_local _ _AAA_OTHER
            #pragma shader_feature_local _ _RAW_NEW
            #include ""UnityCG.cginc""
            float4 vert(float4 v : POSITION) : SV_POSITION { return UnityObjectToClipPos(v); }
            fixed4 frag() : SV_Target { return 1; }
            ENDCG
        }
    }
}
");
            AssetDatabase.ImportAsset(shader);
            string raw = Folder + "/Raw.mat";
            Ok("CreateAsset", Spec(@"{'Assets': [{'Kind': 'Material', 'Path': '" + raw + @"', 'Shader': 'Hidden/DotAssetTest/Toggle', 'Properties': {}}]}"));
            // The state a renamed keyword leaves: the toggle is on, the keyword saved under the old name. Only in
            // memory: a save lets Unity apply the toggle under URP, which switches the new keyword on.
            var mat = AssetDatabase.LoadAssetAtPath<Material>(raw);
            mat.SetFloat("_Raw", 1f);
            mat.shaderKeywords = new[] { "_RAW_OLD" };

            JObject report = Report("AuditMaterial", 3, "", Folder);
            JObject issue = report["Issues"].Cast<JObject>().Single(i => (string)i["Rule"] == "M5" && (string)i["Asset"] == raw);
            CollectionAssert.AreEqual(new[] { "_RAW_OLD" }, issue["Keywords"].Select(k => (string)k).ToArray());
            Assert.IsNull(report["FixSpec"], "M5 alone writes no fix spec\n" + report);
            CollectionAssert.AreEqual(new[] { "_RAW_NEW", "_AAA_OTHER" }, issue["Candidates"].Select(k => (string)k).ToArray(), issue.ToString());
        }

        [Test]
        public void AuditMaterialFlagsABuiltInShaderUnderURP()
        {
            if (GraphicsSettings.currentRenderPipeline == null)
            {
                Assert.Ignore("the project has no render pipeline asset, a Built-in shader is right here");
            }
            string old = Folder + "/Old.mat";
            Ok("CreateAsset", Spec(@"{'Assets': [{'Kind': 'Material', 'Path': '" + old + @"', 'Shader': 'Standard', 'Properties': {}}]}"));
            JObject report = Report("AuditMaterial", 3, "", Folder);
            Assert.IsTrue(HasIssue(report, "M3", old), report.ToString());
            Assert.IsFalse(HasIssue(report, "M3", Red), "Red.mat has the pipeline's own shader\n" + report);
            Assert.AreEqual(GraphicsSettings.currentRenderPipeline.GetType().Name, (string)report["RenderPipeline"]);
        }

        [Test]
        public void CreateAssetUsesThePipelinesShader()
        {
            if (GraphicsSettings.currentRenderPipeline == null || GraphicsSettings.currentRenderPipeline.GetType().Name != "UniversalRenderPipelineAsset")
            {
                Assert.Ignore("the project does not run URP");
            }
            Assert.AreEqual("Universal Render Pipeline/Lit", AssetDatabase.LoadAssetAtPath<Material>(Red).shader.name);
        }

        [Test]
        public void AuditMissingReferenceFindsADeletedMaterial()
        {
            Report("AuditMissingReference", 0, "", Folder);
            string green = Folder + "/Green.mat";
            string broken = Folder + "/Broken.prefab";
            Ok("CreateAsset", Spec(@"{'Assets': [{'Kind': 'Material', 'Path': '" + green + @"', 'Properties': {}},
                {'Kind': 'Prefab', 'Path': '" + broken + @"', 'Root': 'Broken',
                 'Components': ['MeshFilter', {'Type': 'MeshRenderer', 'Properties': {'m_Materials': ['" + green + @"']}}]}]}"));
            AssetDatabase.DeleteAsset(green);
            JObject report = Report("AuditMissingReference", 3, "", Folder);
            Assert.IsTrue(HasIssue(report, "R1", broken), report.ToString());
        }

        // A clip that moves the given paths, and a controller that plays it.
        static AnimationClip Clip(string name, params string[] paths)
        {
            var clip = new AnimationClip { name = name };
            foreach (string path in paths)
            {
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(path, typeof(Transform), "m_LocalPosition.x"), AnimationCurve.Linear(0, 0, 1, 2));
            }
            AssetDatabase.CreateAsset(clip, Folder + "/" + name + ".anim");
            return clip;
        }

        static UnityEditor.Animations.AnimatorController Controller(string name, AnimationClip clip)
        {
            var controller = UnityEditor.Animations.AnimatorController.CreateAnimatorControllerAtPathWithClip(Folder + "/" + name + ".controller", clip);
            AssetDatabase.SaveAssetIfDirty(controller);
            return controller;
        }

        // A prefab with an Animator on its root and one child per name.
        static string Animated(string name, RuntimeAnimatorController controller, params string[] children)
        {
            string path = Folder + "/" + name + ".prefab";
            var root = new GameObject(name);
            root.AddComponent<Animator>().runtimeAnimatorController = controller;
            foreach (string child in children)
            {
                new GameObject(child).transform.SetParent(root.transform);
            }
            PrefabUtility.SaveAsPrefabAsset(root, path);
            Object.DestroyImmediate(root);
            return path;
        }

        static JToken[] Issues(JObject report, string rule)
        {
            return report["Issues"].Where(i => (string)i["Rule"] == rule).ToArray();
        }

        [Test]
        public void AuditMissingReferenceFindsAClipThatLostItsObject()
        {
            AnimationClip swing = Clip("Swing", "Arm", "Leg");
            Animated("Player", Controller("Player", swing), "Arm", "Leg");
            Report("AuditMissingReference", 0, "-deep", Folder);
            Ok("EditPrefab", Spec(@"{'Targets': [{'AssetPath': '" + Folder + @"/Player.prefab', 'Ops': [{'Op': 'Rename', 'Path': 'Player/Arm', 'NewName': 'ArmLeft'}]}]}") + " -apply");
            JObject report = Report("AuditMissingReference", 3, "-deep", Folder);
            JToken issue = Issues(report, "R6").Single();
            Assert.AreEqual(Folder + "/Swing.anim", (string)issue["Asset"]);
            Assert.AreEqual("Arm", (string)issue["Path"]);
            StringAssert.Contains("Player in " + Folder + "/Player.prefab", (string)issue["Message"]);
            Ok("RebindAnimation", "-from=Arm -to=ArmLeft -scandir=" + Folder + " -apply");
            Report("AuditMissingReference", 0, "-deep", Folder);
        }

        [Test]
        public void AuditMissingReferenceFindsAClipOfAnOverrideControllerThatLostItsObject()
        {
            var over = new AnimatorOverrideController(Controller("Base", Clip("Walk", "Gone")));
            over["Walk"] = Clip("Run", "Lost");
            AssetDatabase.CreateAsset(over, Folder + "/Over.overrideController");
            Animated("Runner", over, "Leg");
            // Walk is replaced, so nobody plays it.
            JToken issue = Issues(Report("AuditMissingReference", 3, "-deep", Folder), "R6").Single();
            Assert.AreEqual("Run", (string)issue["Clip"]);
        }

        // Cases R6 must leave alone, each with a path that is not there.
        [Test]
        public void AuditMissingReferenceLeavesClipsAloneItCannotJudge()
        {
            // Nobody plays it, directly or through a controller.
            Clip("Loose", "Arm");
            Controller("Unused", Clip("Idle", "Arm"));
            // One of two players has it.
            var shared = Controller("Shared", Clip("Both", "Arm", "Tail"));
            Animated("WithTail", shared, "Arm", "Tail");
            Animated("WithoutTail", shared, "Arm");
            // The scene's instance adds the object the prefab lacks.
            string knight = Animated("Knight", Controller("Knight", Clip("Slash", "Sword")), "Body");
            Ok("CreateAsset", Spec(@"{'Assets': [{'Kind': 'Scene', 'Path': '" + Folder + @"/Armed.unity', 'Ops': [
                {'Op': 'AddPrefabInstance', 'Prefab': '" + knight + @"', 'Name': 'Knight'},
                {'Op': 'AddGameObject', 'Parent': 'Knight', 'Name': 'Sword'}]}]}"));
            // The model comes at runtime.
            Animated("Shell", Controller("Shell", Clip("Wave", "Hand")));
            // A humanoid clip: muscles, and a prop only some rigs carry.
            AnimationClip human = Clip("Human", "Prop");
            AnimationUtility.SetEditorCurve(human, EditorCurveBinding.FloatCurve("", typeof(Animator), "Spine Front-Back"), AnimationCurve.Linear(0, 0, 1, 1));
            Assert.IsTrue(human.isHumanMotion, "not a humanoid clip");
            Animated("Human", Controller("Human", human), "Body");
            // A field somewhere else holds the controller too.
            var spawned = Controller("Spawned", Clip("Jump", "Wing"));
            Animated("Bird", spawned, "Body");
            var holder = ScriptableObject.CreateInstance<RunTestHolder>();
            holder.any = spawned;
            AssetDatabase.CreateAsset(holder, Folder + "/Birds.asset");
            JObject report = Report("AuditMissingReference", AnyIssues, "-deep", Folder);
            Assert.IsEmpty(Issues(report, "R6"), report.ToString());
        }

        static string Events(string name, System.Action<RunTestEvents> wire)
        {
            string path = Folder + "/" + name + ".prefab";
            var go = new GameObject(name);
            wire(go.AddComponent<RunTestEvents>());
            PrefabUtility.SaveAsPrefabAsset(go, path);
            Object.DestroyImmediate(go);
            return path;
        }

        [Test]
        public void AuditMissingReferenceFindsACallToAMethodThatIsGone()
        {
            string menu = Events("Menu", e =>
            {
                UnityEditor.Events.UnityEventTools.AddVoidPersistentListener(e.plain, e.Fire);
                UnityEditor.Events.UnityEventTools.AddPersistentListener(e.moved, e.Take);
                e.entries.Add(new RunTestEventEntry());
                UnityEditor.Events.UnityEventTools.AddPersistentListener(e.entries[0].callback, e.Take);
            });
            string scene = Folder + "/MenuScene.unity";
            Ok("CreateAsset", Spec(@"{'Assets': [{'Kind': 'Scene', 'Path': '" + scene + @"', 'Ops': [
                {'Op': 'AddPrefabInstance', 'Prefab': '" + menu + @"', 'Name': 'Menu'}]}]}"));
            Report("AuditMissingReference", 0, "", Folder);
            Rewrite(menu, "m_MethodName: Fire", "m_MethodName: Play");
            JObject report = Report("AuditMissingReference", 3, "", Folder);
            // The scene's instance only repeats it.
            JToken issue = Issues(report, "R7").Single();
            Assert.AreEqual(menu, (string)issue["Asset"]);
            Assert.AreEqual("Play", (string)issue["Method"]);
            Assert.AreEqual("plain.m_PersistentCalls.m_Calls.Array.data[0]", (string)issue["Property"]);
            Rewrite(menu, "m_MethodName: Play", "m_MethodName: Fire");
            // There, but with other parameters: both dynamic calls pass a float.
            Rewrite(menu, "m_MethodName: Take", "m_MethodName: Name");
            report = Report("AuditMissingReference", 3, "", Folder);
            Assert.AreEqual(2, Issues(report, "R7").Length, report.ToString());
            StringAssert.Contains("only with other parameters", (string)Issues(report, "R7")[0]["Message"]);
        }

        [Test]
        public void AuditMissingReferenceFindsACallAnInstanceInASceneBreaks()
        {
            string menu = Events("Menu", e => UnityEditor.Events.UnityEventTools.AddVoidPersistentListener(e.plain, e.Fire));
            string scene = Folder + "/MenuScene.unity";
            const string call = "'plain.m_PersistentCalls.m_Calls.Array.data[0].m_MethodName'";
            Ok("CreateAsset", Spec(@"{'Assets': [{'Kind': 'Scene', 'Path': '" + scene + @"', 'Ops': [
                {'Op': 'AddPrefabInstance', 'Prefab': '" + menu + @"', 'Name': 'Menu'},
                {'Op': 'Set', 'Path': 'Menu', 'Component': 'RunTestEvents', 'Properties': {" + call + @": 'Gone'}}]}]}"));
            JToken issue = Issues(Report("AuditMissingReference", 3, "", Folder), "R7").Single();
            Assert.AreEqual(scene, (string)issue["Asset"]);
            Assert.AreEqual("Menu", (string)issue["Object"]);
        }

        // Calls R7 must leave alone.
        [Test]
        public void AuditMissingReferenceLeavesCallsAloneThatWork()
        {
            string good = Events("Good", e =>
            {
                UnityEditor.Events.UnityEventTools.AddVoidPersistentListener(e.plain, e.Fire);
                UnityEditor.Events.UnityEventTools.AddStringPersistentListener(e.plain, e.Name, "x");
                UnityEditor.Events.UnityEventTools.AddBoolPersistentListener(e.plain, e.gameObject.SetActive, true);
                var volume = (UnityEngine.Events.UnityAction<float>)System.Delegate.CreateDelegate(typeof(UnityEngine.Events.UnityAction<float>), e, "set_Volume");
                UnityEditor.Events.UnityEventTools.AddFloatPersistentListener(e.plain, volume, 0.5f);
                UnityEditor.Events.UnityEventTools.AddPersistentListener(e.moved, volume);
                // No function picked, and no target.
                UnityEditor.Events.UnityEventTools.AddPersistentListener(e.plain);
            });
            Report("AuditMissingReference", 0, "", good);
            // The class was renamed: the saved name is the old one, the target is right.
            Rewrite(good, "m_TargetAssemblyTypeName: DotAsset.Tests.RunTestEvents,", "m_TargetAssemblyTypeName: DotAsset.Tests.OldName,");
            Report("AuditMissingReference", 0, "", good);
            // Switched off.
            string off = Events("Off", e =>
            {
                UnityEditor.Events.UnityEventTools.AddVoidPersistentListener(e.plain, e.Fire);
                e.plain.SetPersistentListenerState(0, UnityEngine.Events.UnityEventCallState.Off);
            });
            Rewrite(off, "m_MethodName: Fire", "m_MethodName: Gone");
            Report("AuditMissingReference", 0, "", off);
        }

        [Test]
        public void AuditTextureFindsANormalMapImportedAsDefaultAndItsFixImportsIt()
        {
            string rock = Folder + "/Rock_n.png";
            WritePng(rock);
            JObject report = Report("AuditTexture", 3, "", Folder);
            Assert.IsTrue(HasIssue(report, "T1", rock), report.ToString());
            Assert.AreEqual("EditImporter", (string)report["FixRun"]);
            Ok("EditImporter", FixSpec(report) + " -apply");
            Assert.AreEqual("NormalMap", (string)Export("ImporterExport", rock)["Summary"]["TextureType"]);
            Assert.IsFalse(HasIssue(Report("AuditTexture", AnyIssues, "", Folder), "T1", rock));
        }

        [Test]
        public void AuditMeshFindsEmptySlotsEmptyLodsLargeMeshesAndNonConvexMeshColliders()
        {
            // PhysX may log the unsupported collider on the scene object, before any run sets this.
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            string rig = Folder + "/Rig.prefab";
            string placed = Folder + "/Placed.unity";
            var quad = new Mesh { name = "Quad", vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, new Vector3(1, 1, 0) }, subMeshCount = 2 };
            quad.SetTriangles(new[] { 0, 2, 1 }, 0);
            quad.SetTriangles(new[] { 1, 2, 3 }, 1);
            AssetDatabase.CreateAsset(quad, Folder + "/Quad.asset");
            var red = AssetDatabase.LoadAssetAtPath<Material>(Red);
            var root = new GameObject("Rig");
            try
            {
                root.AddComponent<Rigidbody>();
                MeshRenderer body = Child(root, "Body", quad, red, null);
                Child(root, "Big", quad, red, red);
                var hull = new GameObject("Hull");
                hull.transform.SetParent(root.transform);
                hull.AddComponent<MeshCollider>().sharedMesh = quad;
                root.AddComponent<LODGroup>().SetLODs(new[] { new LOD(0.5f, new Renderer[] { body }), new LOD(0.1f, new Renderer[0]) });
                PrefabUtility.SaveAsPrefabAsset(root, rig);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
            Ok("CreateAsset", Spec(@"{'Assets': [{'Kind': 'Scene', 'Path': '" + placed + @"',
                'Ops': [{'Op': 'AddPrefabInstance', 'Prefab': '" + rig + @"', 'Name': 'Rig'}]}]}"));

            JObject report = Report("AuditMesh", 3, "-triangles=1", Folder);
            Assert.AreEqual(new[] { "Rig/Body" }, Objects(report, "G1", rig), report.ToString());
            Assert.AreEqual(new[] { "Rig" }, Objects(report, "G2", rig), report.ToString());
            Assert.AreEqual(new[] { "Rig/Big" }, Objects(report, "G3", rig), "Body is in the LODGroup\n" + report);
            Assert.AreEqual(new[] { "Rig/Hull" }, Objects(report, "G4", rig), report.ToString());
            Assert.IsFalse(report["Issues"].Any(i => (string)i["Asset"] != rig), "the scene's instance repeats the prefab's issues, or the fixture has one\n" + report);
            JToken large = report["Issues"].First(i => (string)i["Rule"] == "G3");
            Assert.AreEqual("Quad", (string)large["Mesh"], report.ToString());
            Assert.AreEqual(2, (int?)large["Triangles"], report.ToString());
            Assert.AreEqual("Rig", (string)report["Issues"].First(i => (string)i["Rule"] == "G4")["Rigidbody"], report.ToString());

            Ok("EditPrefab", Spec(@"{'Targets': [{'AssetPath': '" + rig + @"', 'Ops': [{'Op': 'Set', 'Path': 'Rig', 'Component': 'Rigidbody', 'Properties': {'m_IsKinematic': true}}]}]}") + " -apply");
            Assert.IsEmpty(Objects(Report("AuditMesh", 3, "-triangles=1", Folder), "G4", rig), "a kinematic Rigidbody may carry a non-convex MeshCollider");
            Assert.IsEmpty(Objects(Report("AuditMesh", 3, "", Folder), "G3", rig), "two triangles are under the default -triangles");
        }

        [Test]
        public void AuditAudioFindsAnAudioSourceWithNoMixerGroupWhileTheProjectHasAMixer()
        {
            string mixer = Folder + "/Main.mixer";
            string speaker = Folder + "/Speaker.prefab";
            string hall = Folder + "/Hall.unity";
            // Unity has no public API that creates a mixer, the editor's own menu item calls this.
            typeof(EditorWindow).Assembly.GetType("UnityEditor.Audio.AudioMixerController")
                .GetMethod("CreateMixerControllerAtPath", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
                .Invoke(null, new object[] { mixer });
            UnityEngine.Audio.AudioMixerGroup master = AssetDatabase.LoadAssetAtPath<UnityEngine.Audio.AudioMixer>(mixer).FindMatchingGroups("Master")[0];
            var root = new GameObject("Speaker");
            try
            {
                root.AddComponent<AudioSource>();
                var routed = new GameObject("Routed");
                routed.transform.SetParent(root.transform);
                routed.AddComponent<AudioSource>().outputAudioMixerGroup = master;
                PrefabUtility.SaveAsPrefabAsset(root, speaker);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
            Ok("CreateAsset", Spec(@"{'Assets': [{'Kind': 'Scene', 'Path': '" + hall + @"',
                'Ops': [{'Op': 'AddPrefabInstance', 'Prefab': '" + speaker + @"', 'Name': 'Speaker'}]}]}"));

            JObject report = Report("AuditAudio", 3, "", Folder);
            Assert.AreEqual(new[] { "Speaker" }, Objects(report, "A1", speaker), report.ToString());
            Assert.IsFalse(report["Issues"].Any(i => (string)i["Asset"] != speaker), "the scene's instance repeats the prefab's issue\n" + report);

            AssetDatabase.DeleteAsset(mixer);
            Report("AuditAudio", 0, "", Folder);
        }

        static MeshRenderer Child(GameObject parent, string name, Mesh mesh, params Material[] materials)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent.transform);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = materials;
            return renderer;
        }

        static string[] Objects(JObject report, string rule, string asset)
        {
            return (report["Issues"] ?? new JArray()).Where(i => (string)i["Rule"] == rule && (string)i["Asset"] == asset).Select(i => (string)i["Object"]).ToArray();
        }

        [Test]
        public void AuditUnusedAssetListsWhatNothingUses()
        {
            string unused = Folder + "/Unused.mat";
            Ok("CreateAsset", Spec(@"{'Assets': [{'Kind': 'Material', 'Path': '" + unused + @"', 'Properties': {}}]}"));
            JObject report = Report("AuditUnusedAsset", 3, "-scandir=" + Folder);
            Assert.IsTrue(HasIssue(report, "U1", unused), report.ToString());
            Assert.IsFalse(HasIssue(report, "U1", Red), "Crate uses Red.mat");
            Assert.AreEqual("DeleteAsset", (string)report["FixRun"]);
        }

        // Loading every picture of a 2D game to see that its one sprite is there would take long.
        [Test]
        public void AuditMissingReferenceLoadsNoPictureForItsOneSprite()
        {
            string png = Folder + "/Coin.png";
            WritePng(png);
            var importer = (TextureImporter)AssetImporter.GetAtPath(png);
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.SaveAndReimport();
            var holder = new GameObject("Coin");
            holder.AddComponent<SpriteRenderer>().sprite = AssetDatabase.LoadAssetAtPath<Sprite>(png);
            PrefabUtility.SaveAsPrefabAsset(holder, Folder + "/Coin.prefab");
            Object.DestroyImmediate(holder);
            StringAssert.Contains("fileID: 21300000, guid: " + AssetDatabase.AssetPathToGUID(png), Text(Folder + "/Coin.prefab"));
            EditorUtility.UnloadUnusedAssetsImmediate();
            Assert.IsFalse(AssetDatabase.IsMainAssetAtPathLoaded(png), "loaded before the audit");
            Report("AuditMissingReference", 0, "-scandir=" + Folder);
            Assert.IsFalse(AssetDatabase.IsMainAssetAtPathLoaded(png), "the audit loaded the picture");
        }
    }
}
