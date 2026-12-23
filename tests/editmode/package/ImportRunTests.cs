using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DotAsset.Tests
{
    // CreateAsset, which RunFixture runs before every test: each kind of asset is read back, and a second run with
    // the same paths skips what exists.
    public sealed class ImportRunTests : RunFixture
    {
        [Test]
        public void CreateAssetMadeEveryKind()
        {
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<Material>(Red));
            var crate = AssetDatabase.LoadAssetAtPath<GameObject>(Crate);
            Assert.AreEqual(5, crate.GetComponent<Rigidbody>().mass);
            Assert.IsNotNull(crate.GetComponent<BoxCollider>());
            Assert.AreEqual(Red, MaterialOf(Crate));

            JObject heavy = Export("PrefabExport", Heavy);
            Assert.AreEqual(Crate, (string)heavy["VariantOf"]);
            Assert.AreEqual(50, AssetDatabase.LoadAssetAtPath<GameObject>(Heavy).GetComponent<Rigidbody>().mass);

            JToken machine = Export("AnimatorControllerExport", Door)["Layers"][0]["StateMachine"];
            Assert.AreEqual("Closed", (string)machine["DefaultState"]);
            Assert.AreEqual(new[] { "Closed", "Opened" }, machine["States"].Select(s => (string)s["Path"]).ToArray());

            JToken instance = Node(Export("SceneExport", Scene), "Crate")["PrefabInstance"];
            Assert.AreEqual(Crate, (string)instance["Source"]);
        }

        [Test]
        public void CreateAssetSkipsWhatExists()
        {
            string before = Text(Crate);
            Ok("CreateAsset", Spec(@"{'Assets': [
                {'Kind': 'Prefab', 'Path': '" + Crate + @"', 'Root': 'Crate', 'Components': ['SphereCollider']},
                {'Kind': 'Material', 'Path': '" + Folder + @"/Blue.mat', 'Properties': {}}]}"));
            Assert.AreEqual(before, Text(Crate), "the second CreateAsset rebuilt Crate");
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<Material>(Folder + "/Blue.mat"), "the new asset in the same spec was not made");
        }

        [Test]
        public void CreateAssetMakesAnimationClips()
        {
            string walk = Folder + "/Walk.anim";
            string old = Folder + "/Old.anim";
            Ok("CreateAsset", Spec(@"{'Assets': [
                {'Kind': 'AnimationClip', 'Path': '" + walk + @"', 'FrameRate': 24, 'Settings': {'LoopTime': true},
                 'Ops': [{'Op': 'SetCurve', 'Path': 'Body', 'Type': 'Transform', 'Property': 'm_LocalPosition.y',
                          'Keys': [{'Time': 0, 'Value': 0}, {'Time': 1, 'Value': 1}]},
                         {'Op': 'SetEvent', 'Time': 0.5, 'Function': 'Step'}]},
                {'Kind': 'AnimationClip', 'Path': '" + old + @"', 'Legacy': true}]}"));
            JToken clip = Export("AnimationClipExport", walk)["Clips"].Single();
            Assert.AreEqual(new object[] { "Walk", 24.0, true }, new object[] { (string)clip["Name"], (double)clip["FrameRate"], (bool)clip["Settings"]["LoopTime"] });
            Assert.AreEqual(new[] { 0.0, 1.0 }, clip["Curves"].Single()["Keys"].Select(k => (double)k["Value"]).ToArray());
            Assert.AreEqual("Step", (string)clip["Events"].Single()["Function"]);
            Assert.IsTrue((bool)Export("AnimationClipExport", old)["Clips"][0]["Legacy"]);
            // A mistyped property fails before the clip exists on disk, and a clip path ends in .anim.
            string bad = Folder + "/Bad.anim";
            RunResult r = Run("CreateAsset", Spec(@"{'Assets': [
                {'Kind': 'AnimationClip', 'Path': '" + bad + @"', 'Ops': [{'Op': 'SetCurve', 'Type': 'Transform', 'Property': 'm_LocalPositon.y', 'Keys': [{'Time': 0, 'Value': 1}]}]},
                {'Kind': 'AnimationClip', 'Path': '" + Folder + @"/Bad.clip'}]}"));
            Assert.AreEqual(1, r.ExitCode, string.Join("\n", r.Lines.ToArray()));
            Assert.AreEqual(2, r.FailedTargets.Count, string.Join("\n", r.Lines.ToArray()));
            Assert.IsFalse(System.IO.File.Exists(Absolute(bad)), "the failed clip was written");
        }

        static readonly object[] NativeTypeRows =
        {
            new object[] { "PhysicsMaterial", ".physicMaterial" },
            new object[] { "PhysicsMaterial2D", ".physicsMaterial2D" },
            new object[] { "RenderTexture", ".renderTexture" },
            new object[] { "CustomRenderTexture", ".asset" },
            new object[] { "TerrainLayer", ".terrainlayer" },
            new object[] { "AvatarMask", ".mask" },
            new object[] { "AnimatorOverrideController", ".overrideController" },
            new object[] { "LightingSettings", ".lighting" },
            new object[] { "ShaderVariantCollection", ".shadervariants" },
            new object[] { "Flare", ".flare" },
        };

        [TestCaseSource("NativeTypeRows")]
        public void EveryNativeTypeIsCreatedAndLoads(string type, string extension)
        {
            string path = Folder + "/Native" + extension;
            RunResult created = Ok("CreateAsset", Spec(@"{'Assets': [{'Kind': 'Native', 'Type': '" + type + @"', 'Path': '" + path + @"'}]}"));
            Object asset = AssetDatabase.LoadAssetAtPath<Object>(path);
            Assert.IsNotNull(asset, "nothing loads from " + path);
            // 2022.3 calls it PhysicMaterial. The test package has a Flare of its own, as a game may, Native means Unity's.
            Assert.AreEqual("UnityEngine." + type, asset.GetType().FullName.Replace("PhysicMaterial", "PhysicsMaterial"));
            Export("AssetExport", path);
            Ok("UndoRun", Undo(created));
            Assert.IsFalse(System.IO.File.Exists(Absolute(path)), "the undo left " + path);
        }

        [Test]
        public void ARenderTextureGetsItsSize()
        {
            string path = Folder + "/Minimap.renderTexture";
            Ok("CreateAsset", Spec(@"{'Assets': [{'Kind': 'Native', 'Type': 'RenderTexture', 'Path': '" + path + @"',
                'Properties': {'m_Width': 512, 'm_Height': 128}}]}"));
            var texture = AssetDatabase.LoadAssetAtPath<RenderTexture>(path);
            Assert.AreEqual(new[] { 512, 128 }, new[] { texture.width, texture.height });
        }

        [Test]
        public void BothPhysicsMaterialNamesWork()
        {
            string a = Folder + "/Old.physicMaterial";
            string b = Folder + "/New.physicMaterial";
            Ok("CreateAsset", Spec(@"{'Assets': [
                {'Kind': 'Native', 'Type': 'PhysicMaterial', 'Path': '" + a + @"', 'Properties': {'dynamicFriction': 0.25}},
                {'Kind': 'Native', 'Type': 'UnityEngine.PhysicsMaterial', 'Path': '" + b + @"', 'Properties': {'dynamicFriction': 0.25}}]}"));
            foreach (string path in new[] { a, b })
            {
                var so = new SerializedObject(AssetDatabase.LoadAssetAtPath<Object>(path));
                Assert.AreEqual(0.25f, (so.FindProperty("m_DynamicFriction") ?? so.FindProperty("dynamicFriction")).floatValue, path);
            }
        }

        [Test]
        public void AnOverrideControllerSwapsAClip()
        {
            string walk = Folder + "/Walk.anim";
            string idle = Folder + "/Idle.anim";
            string orc = Folder + "/OrcWalk.anim";
            string controller = Folder + "/Enemy.controller";
            string path = Folder + "/Orc.overrideController";
            Ok("CreateAsset", Spec(@"{'Assets': [
                {'Kind': 'AnimationClip', 'Path': '" + walk + @"'},
                {'Kind': 'AnimationClip', 'Path': '" + idle + @"'},
                {'Kind': 'AnimationClip', 'Path': '" + orc + @"'},
                {'Kind': 'AnimatorController', 'Path': '" + controller + @"', 'Ops': [
                    {'Op': 'AddState', 'Path': 'Walk', 'Motion': '" + walk + @"'},
                    {'Op': 'AddState', 'Path': 'Idle', 'Motion': '" + idle + @"'}]},
                {'Kind': 'Native', 'Type': 'AnimatorOverrideController', 'Path': '" + path + @"', 'Properties': {
                    'm_Clips': [{'m_OriginalClip': '" + walk + @"', 'm_OverrideClip': '" + orc + @"'}],
                    'm_Controller': '" + controller + @"'}}]}"));
            var over = AssetDatabase.LoadAssetAtPath<AnimatorOverrideController>(path);
            Assert.AreEqual(controller, AssetDatabase.GetAssetPath(over.runtimeAnimatorController));
            Assert.AreEqual(orc, AssetDatabase.GetAssetPath(over[AssetDatabase.LoadAssetAtPath<AnimationClip>(walk)]));
        }

        [Test]
        public void AnotherTypeIsRefused()
        {
            foreach (string[] row in new[]
            {
                new[] { "Mesh", "Native makes PhysicsMaterial, PhysicsMaterial2D" },
                new[] { "DotAsset.Tests.ItemDefinition", "use Kind ScriptableObject" },
                new[] { "Material", "use Kind Material" },
                new[] { "AnimationClip", "use Kind AnimationClip" },
                new[] { "NoSuchThing", "got NoSuchThing" },
            })
            {
                RunResult r = Run("CreateAsset", Spec(@"{'Assets': [
                    {'Kind': 'Folder', 'Path': '" + Folder + @"/Never'},
                    {'Kind': 'Native', 'Type': '" + row[0] + @"', 'Path': '" + Folder + @"/Bad.asset'}]}"));
                Assert.AreEqual(2, r.ExitCode, row[0] + "\n" + string.Join("\n", r.Lines.ToArray()));
                StringAssert.Contains(row[1], string.Join("\n", r.Lines.ToArray()), row[0]);
                Assert.IsFalse(AssetDatabase.IsValidFolder(Folder + "/Never"), row[0]);
            }
        }

        [Test]
        public void AWrongExtensionIsRefused()
        {
            string path = Folder + "/Ground.asset";
            RunResult r = Run("CreateAsset", Spec(@"{'Assets': [{'Kind': 'Native', 'Type': 'TerrainLayer', 'Path': '" + path + @"'}]}"));
            Assert.AreEqual(2, r.ExitCode, string.Join("\n", r.Lines.ToArray()));
            StringAssert.Contains(".terrainlayer", string.Join("\n", r.Lines.ToArray()));
            Assert.IsFalse(System.IO.File.Exists(Absolute(path)));
        }

        [Test]
        public void AFailedPropertyLeavesNoFile()
        {
            string path = Folder + "/Bad.physicMaterial";
            RunResult r = Run("CreateAsset", Spec(@"{'Assets': [{'Kind': 'Native', 'Type': 'PhysicsMaterial', 'Path': '" + path + @"',
                'Properties': {'m_DynamicFrictoin': 1}}]}"));
            Assert.AreEqual(1, r.ExitCode, string.Join("\n", r.Lines.ToArray()));
            StringAssert.Contains("m_DynamicFrictoin", string.Join("\n", r.Lines.ToArray()));
            Assert.IsFalse(System.IO.File.Exists(Absolute(path)), "the failed asset was written");
        }

        static string Undo(RunResult r)
        {
            string journal = r.Outputs.First(o => o.Replace('\\', '/').EndsWith("/journal.json"));
            return "-run=" + System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(journal)) + " -apply";
        }
    }
}
