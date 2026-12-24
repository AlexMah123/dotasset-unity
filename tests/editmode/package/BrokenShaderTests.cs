using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // Unity logs a shader's error once. The material written at that moment failed, and every other one on the same
    // shader was reported as written.
    public sealed class BrokenShaderTests : RunFixture
    {
        const string Name = "Hidden/DotAssetBroken";
        const string First = Folder + "/First.mat";
        const string Second = Folder + "/Second.mat";
        const string Good = "float4 frag() : SV_Target { return _Color; }";
        const string Bad = "float4 frag() : SV_Target { return _Colr; }";

        static string Pass(string body, string pragma = "")
        {
            return "Pass { CGPROGRAM\n#pragma vertex vert\n#pragma fragment frag\n" + pragma + "\nfloat4 _Color;\n"
                + "float4 vert(float4 p : POSITION) : SV_POSITION { return p; }\n" + body + "\nENDCG }";
        }

        // Compiled once, as an editor that shows the material does, so that Unity has logged the error before the run.
        static void Write(string subShaders, string keyword = null, string name = Name, string file = "Broken")
        {
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            string path = Folder + "/" + file + ".shader";
            File.WriteAllText(Absolute(path), "Shader \"" + name + "\" { Properties { _Color (\"Color\", Color) = (1,1,1,1) } " + subShaders + " }");
            AssetDatabase.ImportAsset(path);
            var mat = new Material(AssetDatabase.LoadAssetAtPath<Shader>(path));
            if (keyword != null)
            {
                mat.EnableKeyword(keyword);
            }
            ShaderUtil.CompilePass(mat, 0, true);
            Object.DestroyImmediate(mat);
        }

        static string Lines(RunResult r)
        {
            return string.Join("\n", r.Lines.ToArray());
        }

        static void HasError(bool expected)
        {
            Assert.AreEqual(expected, ShaderUtil.ShaderHasError(Shader.Find(Name)), "the case is gone");
        }

        string Create(string more = "")
        {
            return Spec("{'Assets': [{'Kind': 'Material', 'Path': '" + First + "', 'Shader': '" + Name + "'" + more + "},"
                + "{'Kind': 'Material', 'Path': '" + Second + "', 'Shader': '" + Name + "'" + more + "}]}");
        }

        static void Fails(RunResult r)
        {
            Assert.AreEqual(1, r.ExitCode, Lines(r));
            CollectionAssert.AreEqual(new[] { First, Second }, r.FailedTargets, Lines(r));
            foreach (string path in r.FailedTargets)
            {
                StringAssert.Contains("failed for " + path + ". Reason: shader " + Name + " does not compile: ", Lines(r));
            }
        }

        [Test]
        public void EveryNewMaterialOnABrokenShaderFails()
        {
            Write("SubShader { " + Pass(Bad) + " }");
            HasError(true);
            Fails(Run("CreateAsset", Create()));
            Assert.IsFalse(File.Exists(Absolute(First)) || File.Exists(Absolute(Second)));
        }

        // Its own code generator finds the error, no pass is left to ask.
        [Test]
        public void ABrokenSurfaceShaderFails()
        {
            Write("SubShader { CGPROGRAM\n#pragma surface surf Lambert\nstruct Input { float4 color : COLOR; };\n"
                + "void surf(Input i, inout SurfaceOutput o) { o.Albedo = _Colr; }\nENDCG }");
            HasError(true);
            Fails(Run("CreateAsset", Create()));
        }

        [TestCase("")]
        [TestCase(" -apply")]
        public void EveryMaterialMovedToABrokenShaderFails(string apply)
        {
            Write("SubShader { " + Pass(Bad) + " }");
            AssetDatabase.CopyAsset(Red, First);
            AssetDatabase.CopyAsset(Red, Second);
            string before = Text(First);
            Fails(Run("EditMaterial", Spec("{'Targets': [{'AssetPath': '" + First + "', 'Shader': '" + Name + "'},"
                + "{'AssetPath': '" + Second + "', 'Shader': '" + Name + "'}]}") + apply));
            Assert.AreEqual(before, Text(First));
        }

        // The way out for a material that sits on one.
        [Test]
        public void AMaterialLeavesABrokenShader()
        {
            Write("SubShader { " + Pass(Good) + " }");
            Ok("CreateAsset", Create());
            Write("SubShader { " + Pass(Bad) + " }");
            HasError(true);
            Ok("EditMaterial", Spec("{'Targets': [{'AssetPath': '" + First + "', 'Shader': 'Unlit/Color'}]}") + " -apply");
        }

        [TestCase("SHADER_API_METAL")]
        [TestCase("SHADER_API_VULKAN")]
        public void AnErrorOnAnotherPlatformIsNone(string api)
        {
            Write("SubShader { " + Pass("#if defined(" + api + ")\n#error not here\n#endif\n" + Good) + " }");
            Ok("CreateAsset", Create());
        }

        [Test]
        public void AnErrorInTheFallbackIsNone()
        {
            Write("SubShader { " + Pass(Bad) + " }", null, "Hidden/DotAssetBrokenBase", "BrokenBase");
            Write("SubShader { " + Pass(Good) + " } Fallback \"Hidden/DotAssetBrokenBase\"");
            Ok("CreateAsset", Create());
        }

        // Unity then says that the shader has an error, also for the materials that show without one.
        [Test]
        public void AnErrorInAVariantCountsForItsMaterialsOnly()
        {
            Write("SubShader { " + Pass("#if defined(FOO)\n#error foo only\n#endif\n" + Good, "#pragma multi_compile _ FOO") + " }", "FOO");
            HasError(true);
            Ok("CreateAsset", Create());
            Fails(Run("EditMaterial", Spec("{'Targets': [{'AssetPath': '" + First + "', 'EnableKeywords': ['FOO']},"
                + "{'AssetPath': '" + Second + "', 'EnableKeywords': ['FOO']}]}")));
        }

        [Test]
        public void AnErrorInASubShaderThatIsNotUsedIsNone()
        {
            Write("SubShader { " + Pass(Good) + " } SubShader { " + Pass(Bad) + " }");
            Ok("CreateAsset", Create());
        }
    }
}
