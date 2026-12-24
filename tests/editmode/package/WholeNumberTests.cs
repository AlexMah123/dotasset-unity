using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // A number past what its field holds was cut to its low 32 bits, 4294967296 to 0, and written as if it was asked for.
    public sealed class WholeNumberTests : RunFixture
    {
        static void Fails(RunResult r)
        {
            Assert.AreEqual(1, r.ExitCode, string.Join("\n", r.Lines.ToArray()));
        }

        [Test]
        public void ALayerIndexPastTheLastOneFails()
        {
            string prefab = Folder + "/Box.prefab";
            Ok("CreateAsset", Spec("{'Assets': [{'Kind': 'Prefab', 'Path': '" + prefab + "', 'Root': 'Box'}]}"));
            Fails(Run("EditPrefab", Spec("{'Targets': [{'AssetPath': '" + prefab + "', 'Ops': [{'Op': 'SetGameObject', 'Path': 'Box', 'Layer': 4294967301}]}]}")));
        }

        [Test]
        public void AControllerLayerPastTheLastOneFails()
        {
            string door = Folder + "/Door.controller";
            AssetDatabase.SaveAssetIfDirty(UnityEditor.Animations.AnimatorController.CreateAnimatorControllerAtPath(door));
            Ok("EditAnimatorController", Spec("{'Targets': [{'AssetPath': '" + door + "', 'Ops': [{'Op': 'AddState', 'Layer': 0, 'Path': 'Open'}]}]}"));
            Fails(Run("EditAnimatorController", Spec("{'Targets': [{'AssetPath': '" + door + "', 'Ops': [{'Op': 'AddState', 'Layer': 4294967296, 'Path': 'Open'}]}]}")));
        }

        [Test]
        public void AnIntegerOfAShaderPastItsRangeFails()
        {
            string shader = Folder + "/Count.shader", material = Folder + "/Count.mat";
            File.WriteAllText(Absolute(shader), "Shader \"Hidden/DotAssetCount\" { Properties { _Count (\"Count\", Integer) = 1 } SubShader { Pass { } } }");
            AssetDatabase.ImportAsset(shader);
            AssetDatabase.CreateAsset(new Material(AssetDatabase.LoadAssetAtPath<Shader>(shader)), material);
            Fails(Run("EditMaterial", Spec("{'Targets': [{'AssetPath': '" + material + "', 'Properties': {'_Count': 4294967296}}]}")));
        }
    }
}
