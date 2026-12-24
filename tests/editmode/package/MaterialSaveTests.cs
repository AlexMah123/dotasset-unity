using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // What URP Lit does with _BaseColor and _Color, and Standard with a render queue of its own.
    public sealed class CopyingShaderGUI : ShaderGUI
    {
        public override void ValidateMaterial(Material material)
        {
            material.SetFloat("_Copy", material.GetFloat("_Base"));
            material.renderQueue = -1;
        }
    }

    // A shader package whose own editor code fails.
    public sealed class FailingShaderGUI : ShaderGUI
    {
        public override void ValidateMaterial(Material material)
        {
            throw new System.InvalidOperationException("no such keyword");
        }
    }

    // F1: Unity validates a material at the first property read after an import or a save. EditMaterial read the one it
    // had just saved, what the validation changed was left unsaved, and --quit wrote it over a later outside change.
    public sealed class MaterialSaveTests : RunFixture
    {
        const string Mat = Folder + "/Copying.mat";
        const string Lit = "Universal Render Pipeline/Lit";

        static Material Loaded
        {
            get { return AssetDatabase.LoadAssetAtPath<Material>(Mat); }
        }

        static void Create(string editor = "CopyingShaderGUI", string property = "")
        {
            string shader = Folder + "/Copying.shader";
            File.WriteAllText(Absolute(shader), "Shader \"Hidden/DotAssetCopying\" { Properties { _Base (\"Base\", Float) = 1 _Copy (\"Copy\", Float) = 1 "
                + "_Other (\"Other\", Float) = 1 " + property + " _Tex (\"Tex\", 2D) = \"white\" {} } SubShader { Pass { } } CustomEditor \"DotAsset.Tests." + editor + "\" }");
            AssetDatabase.ImportAsset(shader);
            var mat = new Material(AssetDatabase.LoadAssetAtPath<Shader>(shader));
            AssetDatabase.CreateAsset(mat, Mat);
        }

        // Another program changes the file, and Unity imports it.
        static void Outside(string from, string to)
        {
            string text = Text(Mat);
            StringAssert.Contains(from, text);
            File.WriteAllText(Absolute(Mat), text.Replace(from, to));
            AssetDatabase.ImportAsset(Mat);
        }

        static string InFile(string property)
        {
            return Regex.Match(Text(Mat), "(?m)^ *(- )?" + property + ": (.*?)\r?$").Groups[2].Value;
        }

        static string Lines(RunResult r)
        {
            return string.Join("\n", r.Lines.ToArray());
        }

        static void Clean(string when)
        {
            Assert.IsFalse(EditorUtility.IsDirty(Loaded), when + " left " + Mat + " unsaved");
        }

        // The trial's steps: a dry run, the apply, the same dry run again. validated: something read the material before.
        [Test]
        public void TheFileHoldsWhatTheDryRunPlanned([Values("'Properties': {'_Other': 6}", "'Properties': {'_Base': 6}",
            "'Properties': {'_Other': 6}, 'RenderQueue': 2450")] string change, [Values(false, true)] bool outside, [Values(false, true)] bool validated)
        {
            Create();
            if (outside)
            {
                Outside("- _Base: 1", "- _Base: 5");
            }
            if (validated)
            {
                Loaded.GetFloat("_Base");
                EditorUtility.ClearDirty(Loaded);
            }
            string spec = Spec("{'Targets': [{'AssetPath': '" + Mat + "', " + change + "}]}");
            RunResult dry = Ok("EditMaterial", spec);
            Clean("the dry run");
            Ok("EditMaterial", spec + " -apply");
            Clean("the apply");
            string expected = change.Contains("_Base") ? "6" : outside ? "5" : "1";
            Assert.AreEqual(expected, InFile("_Copy"), "the value the validation sets is not in the file");
            foreach (JObject planned in dry.Plan.Where(p => p["Property"] != null))
            {
                string property = (string)planned["Property"];
                Assert.AreEqual((float)planned["After"], float.Parse(InFile(property == "RenderQueue" ? "m_CustomRenderQueue" : property)), property);
            }
            Assert.AreEqual(expected != "1" && !(outside && validated && expected == "5"), dry.Plan.Any(p => (string)p["Property"] == "_Copy"), Lines(dry));
            RunResult again = Ok("EditMaterial", spec);
            Assert.AreEqual(0, again.Plan.Count, Lines(again));
            Clean("the second dry run");
        }

        [TestCase("")]
        [TestCase(" -apply")]
        public void AValueTheValidationReplacesIsAWarning(string apply)
        {
            Create();
            RunResult r = Ok("EditMaterial", Spec("{'Targets': [{'AssetPath': '" + Mat + "', 'Properties': {'_Copy': 9, '_Other': 6}}]}") + apply);
            StringAssert.Contains(Mat + ": Unity replaced _Copy", Lines(r));
            Assert.AreEqual("1", InFile("_Copy"));
            Clean("the run");
        }

        // The values are still right, so somebody else's broken editor code must not block every edit.
        [TestCase("")]
        [TestCase(" -apply")]
        public void AValidationThatThrowsIsAWarning(string apply)
        {
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            Create("FailingShaderGUI");
            // Unity's own validation after the import. An error Unity logs during a target fails it, this one came before.
            Loaded.GetFloat("_Other");
            RunResult r = Ok("EditMaterial", Spec("{'Targets': [{'AssetPath': '" + Mat + "', 'Properties': {'_Other': 6}}]}") + apply);
            StringAssert.Contains("W " + Mat + ": the editor of shader Hidden/DotAssetCopying failed to validate the material", Lines(r));
            StringAssert.Contains("no such keyword", Lines(r));
            Assert.AreEqual(apply.Length > 0 ? "6" : "1", InFile("_Other"));
            Clean("the run");
        }

        [Test]
        public void CreateAssetSavesWhatTheValidationSets()
        {
            Create();
            const string made = Folder + "/Made.mat";
            RunResult r = Ok("CreateAsset", Spec("{'Assets': [{'Kind': 'Material', 'Path': '" + made
                + "', 'Shader': 'Hidden/DotAssetCopying', 'Properties': {'_Base': 6, '_Copy': 9}, 'RenderQueue': 2450}]}"));
            StringAssert.Contains(made + ": Unity replaced _Copy", Lines(r));
            StringAssert.Contains("- _Copy: 6", Text(made));
            StringAssert.Contains("m_CustomRenderQueue: 2450", Text(made));
            Assert.IsFalse(EditorUtility.IsDirty(AssetDatabase.LoadAssetAtPath<Material>(made)), "left unsaved");
        }

        // Every other run that saves a material.
        [TestCase("EditAsset", "")]
        [TestCase("EditAsset", " -apply")]
        [TestCase("RenameShaderProperty", "")]
        [TestCase("RenameShaderProperty", " -apply")]
        [TestCase("RemapReference", "")]
        [TestCase("RemapReference", " -apply")]
        [TestCase("ResaveAsset", "")]
        [TestCase("ResaveAsset", " -apply")]
        public void NoRunLeavesAMaterialUnsaved(string run, string apply)
        {
            Create();
            string a = MakeTexture("A"), b = MakeTexture("B");
            Loaded.SetTexture("_Tex", AssetDatabase.LoadAssetAtPath<Texture>(a));
            AssetDatabase.SaveAssetIfDirty(Loaded);
            Outside("- _Base: 1", "- _Base: 5");
            switch (run)
            {
                case "EditAsset":
                    Ok(run, Spec("{'Targets': [{'AssetPath': '" + Mat + "', 'Properties': {'m_DoubleSidedGI': true}}]}") + apply);
                    break;
                case "RenameShaderProperty":
                    Ok(run, "-from=_Other -to=_Renamed" + apply, Folder);
                    break;
                case "RemapReference":
                    Ok(run, Spec("{'Pairs': [{'From': '" + a + "', 'To': '" + b + "'}]}") + " -scandir=" + Folder + apply);
                    break;
                default:
                    Ok(run, apply.Trim(), Mat);
                    break;
            }
            Clean(run);
        }

        // The toggle is on and the shader does not declare its keyword, so the audit looks at the toggle's value.
        [Test]
        public void AnAuditLeavesNoMaterialUnsaved()
        {
            Create("CopyingShaderGUI", "[Toggle(_USE)] _Use (\"Use\", Float) = 1");
            Outside("- _Base: 1", "- _Base: 5");
            Clean("the import");
            Assert.IsTrue(HasIssue(Report("AuditMaterial", 3, "", Mat), "M5", Mat));
            Clean("the audit");
        }

        static string MakeTexture(string name)
        {
            string path = Folder + "/" + name + ".asset";
            AssetDatabase.CreateAsset(new Texture2D(2, 2), path);
            return path;
        }

        [Test]
        public void UrpLitKeepsItsTwoColoursTogether()
        {
            if (Shader.Find(Lit) == null)
            {
                Assert.Ignore("this project has no URP");
            }
            Ok("CreateAsset", Spec("{'Assets': [{'Kind': 'Material', 'Path': '" + Mat + "', 'Shader': '" + Lit + "'}]}"));
            Clean("CreateAsset");
            string spec = Spec("{'Targets': [{'AssetPath': '" + Mat + "', 'Properties': {'_BaseColor': [1, 0, 0, 1], '_Smoothness': 0.6}, 'RenderQueue': 2450}]}");
            RunResult dry = Ok("EditMaterial", spec);
            CollectionAssert.IsSupersetOf(dry.Plan.Select(p => (string)p["Property"]).ToArray(), new[] { "_BaseColor", "_Color", "_Smoothness", "RenderQueue" });
            Ok("EditMaterial", spec + " -apply");
            Clean("the apply");
            Assert.AreEqual("{r: 1, g: 0, b: 0, a: 1}", InFile("_Color"));
            Assert.AreEqual("2450", InFile("m_CustomRenderQueue"));
            Assert.AreEqual(0, Ok("EditMaterial", spec).Plan.Count);
            RunResult color = Ok("EditMaterial", Spec("{'Targets': [{'AssetPath': '" + Mat + "', 'Properties': {'_Color': [0, 1, 0, 1]}}]}"));
            StringAssert.Contains("Unity replaced _Color", Lines(color));
        }

        // A variant must not get overrides of its own from the validation.
        [Test]
        public void AVariantOnlyOverridesWhatWasSet()
        {
            if (Shader.Find(Lit) == null)
            {
                Assert.Ignore("this project has no URP");
            }
            const string variant = Folder + "/Variant.mat";
            Ok("CreateAsset", Spec("{'Assets': [{'Kind': 'Material', 'Path': '" + Mat + "', 'Shader': '" + Lit
                + "'}, {'Kind': 'Material', 'Path': '" + variant + "', 'Parent': '" + Mat + "'}]}"));
            Ok("EditMaterial", Spec("{'Targets': [{'AssetPath': '" + variant + "', 'Properties': {'_Smoothness': 0.6}}]}") + " -apply");
            MatchCollection saved = Regex.Matches(Text(variant), "(?m)^ *- (_\\w+):");
            CollectionAssert.AreEqual(new[] { "_Smoothness" }, saved.Cast<Match>().Select(m => m.Groups[1].Value).ToArray(), Text(variant));
        }
    }
}
