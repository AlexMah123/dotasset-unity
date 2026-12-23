using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // Arguments no other test passes: the output differs with and without each.
    public sealed class ArgumentTests : RunFixture
    {
        static string[] Paths(JObject export)
        {
            return export["Hierarchy"].Select(n => (string)n["Path"]).ToArray();
        }

        [Test]
        public void NormalSuffixAndDataSuffixReplaceTheNameLists()
        {
            string bump = Folder + "/Rock_bump.png";
            string normal = Folder + "/Rock_n.png";
            string data = Folder + "/Rock_data.png";
            string mask = Folder + "/Rock_mask.png";
            WritePng(bump);
            WritePng(normal);
            WritePng(data);
            WritePng(mask);

            JObject plain = Report("AuditTexture", AnyIssues, "", Folder);
            Assert.IsFalse(HasIssue(plain, "T1", bump));
            Assert.IsTrue(HasIssue(plain, "T1", normal));
            Assert.IsFalse(HasIssue(plain, "T2", data));
            Assert.IsTrue(HasIssue(plain, "T2", mask));

            JObject renamed = Report("AuditTexture", 3, "-normalsuffix=_bump -datasuffix=_data", Folder);
            Assert.IsTrue(HasIssue(renamed, "T1", bump));
            Assert.IsFalse(HasIssue(renamed, "T1", normal), "the default list still applies");
            Assert.IsTrue(HasIssue(renamed, "T2", data));
            Assert.IsFalse(HasIssue(renamed, "T2", mask), "the default list still applies");
        }

        [Test]
        public void NoSubExportsTheMainObjectOnly()
        {
            AssetDatabase.AddObjectToAsset(new Mesh { name = "Extra" }, Red);
            AssetDatabase.SaveAssetIfDirty(AssetDatabase.LoadAssetAtPath<Material>(Red));
            CollectionAssert.Contains(Export("AssetExport", Red)["Objects"].Select(o => (string)o["Name"]).ToArray(), "Extra");
            JToken only = Export("AssetExport", Red, "-nosub")["Objects"].Single();
            Assert.IsTrue((bool)only["Main"]);
        }

        [Test]
        public void ExpandWalksIntoPrefabInstances()
        {
            JObject scene = Export("SceneExport", Scene);
            Assert.IsNotNull(Node(scene, "Crate")["PrefabInstance"]);
            Assert.IsNull(Node(scene, "Crate/Mesh"));
            JObject expanded = Export("SceneExport", Scene, "-expand");
            Assert.IsNull(Node(expanded, "Crate")["PrefabInstance"]);
            Assert.IsNotNull(Component(expanded, "Crate/Mesh", "MeshRenderer"));

            // A variant's root is an instance of its base.
            Assert.IsNotNull(Node(Export("PrefabExport", Heavy), "HeavyCrate")["PrefabInstance"]);
            Assert.IsNotNull(Component(Export("PrefabExport", Heavy, "-expand"), "HeavyCrate/Mesh", "MeshRenderer"));
        }

        [Test]
        public void SubtreeExportsOneObjectAndItsChildren()
        {
            CollectionAssert.AreEqual(new[] { "Crate", "Crate/Mesh" }, Paths(Export("PrefabExport", Crate)));
            CollectionAssert.AreEqual(new[] { "Crate/Mesh" }, Paths(Export("PrefabExport", Crate, "-subtree=Crate/Mesh")));

            Ok("EditScene", Spec(@"{'Targets': [{'AssetPath': '" + Scene + @"', 'Ops': [{'Op': 'AddGameObject', 'Name': 'Other'}]}]}") + " -apply");
            CollectionAssert.AreEquivalent(new[] { "Crate", "Other" }, Paths(Export("SceneExport", Scene)));
            CollectionAssert.AreEqual(new[] { "Other" }, Paths(Export("SceneExport", Scene, "-subtree=Other")));
        }

        [Test]
        public void KindPicksComponentsOrScriptableObjects()
        {
            System.Func<string, string[]> kinds = args => Export("TypeCatalogExport", null, "-filter=RunTest" + args)["Types"]
                .Select(t => (string)t["Kind"]).Distinct().OrderBy(k => k).ToArray();
            CollectionAssert.AreEqual(new[] { "Component", "ScriptableObject" }, kinds(""));
            CollectionAssert.AreEqual(new[] { "Component" }, kinds(" -kind=component"));
            CollectionAssert.AreEqual(new[] { "ScriptableObject" }, kinds(" -kind=scriptableobject"));
        }

        [Test]
        public void KeepInstancesLeavesInstancesOfTheOldPrefab()
        {
            string other = Folder + "/Other.prefab";
            var go = new GameObject("Other");
            PrefabUtility.SaveAsPrefabAsset(go, other);
            Object.DestroyImmediate(go);
            string args = "-from=" + Crate + " -to=" + other + " -scandir=" + Folder + " -apply";

            Ok("RemapReference", args + " -keepinstances");
            Assert.AreEqual(Crate, (string)Node(Export("SceneExport", Scene), "Crate")["PrefabInstance"]["Source"]);

            Ok("RemapReference", args);
            JObject scene = Export("SceneExport", Scene);
            Assert.AreEqual(other, (string)scene["Hierarchy"][0]["PrefabInstance"]["Source"]);
        }

        [Test]
        public void FromFileIdPicksAReferenceWithAnotherFileId()
        {
            string path = Folder + "/Unit.prefab";
            var go = new GameObject("Unit");
            go.AddComponent<RunTestOld>().hp = 7;
            PrefabUtility.SaveAsPrefabAsset(go, path);
            Object.DestroyImmediate(go);
            // As a script inside a DLL is referenced, by a fileID of its own.
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            Rewrite(path, "m_Script: {fileID: 11500000,", "m_Script: {fileID: 12345,");
            string args = "-from=" + ScriptPath<RunTestOld>() + " -to=" + ScriptPath<RunTestNew>() + " -scandir=" + Folder;

            Assert.IsFalse(Planned(Ok("RemapScript", args), "Path", path), "the default fileID matched");
            Assert.IsTrue(Planned(Ok("RemapScript", args + " -fromfileid=12345"), "Path", path));
            Ok("RemapScript", args + " -fromfileid=12345 -apply");
            Assert.AreEqual(7, AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponent<RunTestNew>().hp);
        }

        static string Painted(string name, string shader)
        {
            string path = Folder + "/" + name + ".mat";
            var material = new Material(Shader.Find(shader));
            material.SetColor("_Color", Color.red);
            AssetDatabase.CreateAsset(material, path);
            return path;
        }

        [Test]
        public void ShaderLimitsTheRenameToItsMaterials()
        {
            string unlit = Painted("Unlit", "Unlit/Color");
            string ui = Painted("Ui", "UI/Default");
            string args = "-from=_Color -to=_DotAssetTint";

            RunResult all = Ok("RenameShaderProperty", args, unlit, ui);
            Assert.IsTrue(Planned(all, "Target", unlit) && Planned(all, "Target", ui));
            RunResult one = Ok("RenameShaderProperty", args + " -shader=Unlit/Color", unlit, ui);
            Assert.IsTrue(Planned(one, "Target", unlit));
            Assert.IsFalse(Planned(one, "Target", ui), "a material of another shader");
        }

        [Test]
        public void OverwriteReplacesAValueSavedUnderTheNewName()
        {
            // Standard saves both colors.
            string path = Painted("Both", "Standard");
            string args = "-from=_Color -to=_EmissionColor -apply";
            string before = Text(path);

            Assert.AreEqual(1, Run("RenameShaderProperty", args, path).ExitCode);
            Assert.AreEqual(before, Text(path), "the refused run wrote the material");
            Ok("RenameShaderProperty", args + " -overwrite", path);
            Assert.AreEqual(Color.red, AssetDatabase.LoadAssetAtPath<Material>(path).GetColor("_EmissionColor"));
        }

        [Test]
        public void DependsOnPicksTheUsersOfAnAsset()
        {
            RunResult all = Ok("ResaveAsset", "-scandir=" + Folder);
            Assert.IsTrue(Planned(all, "Path", Crate) && Planned(all, "Path", Door));
            RunResult users = Ok("ResaveAsset", "-dependson=" + Red + " -scandir=" + Folder);
            Assert.IsTrue(Planned(users, "Path", Crate), "Crate uses Red");
            Assert.IsFalse(Planned(users, "Path", Door), "Door does not use Red");
        }
    }
}
