using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // A name in a list of EditMaterial that nothing knows must not pass for a change that was made.
    public sealed class MaterialNameTests : RunFixture
    {
        const string Base = Folder + "/Base.mat";
        const string Child = Folder + "/Child.mat";

        // A variant with its own _Tint and _Gone. _Gone was a property of the shader when it was set.
        static void NewVariant()
        {
            Write("_Tint (\"Tint\", Color) = (1, 1, 1, 1) _Gone (\"Gone\", Float) = 1");
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(Folder + "/Named.shader");
            AssetDatabase.CreateAsset(new Material(shader), Base);
            var parent = AssetDatabase.LoadAssetAtPath<Material>(Base);
            var child = new Material(parent) { parent = parent };
            child.SetColor("_Tint", Color.red);
            child.SetFloat("_Gone", 5);
            AssetDatabase.CreateAsset(child, Child);
            Write("_Tint (\"Tint\", Color) = (1, 1, 1, 1) _TintB (\"Tint B\", Color) = (1, 1, 1, 1)");
            StringAssert.Contains("_Gone: 5", Text(Child));
        }

        static void Write(string properties)
        {
            string path = Folder + "/Named.shader";
            File.WriteAllText(Absolute(path), "Shader \"Hidden/DotAssetNamed\" { Properties { " + properties + " } SubShader { Pass { HLSLPROGRAM\n"
                + "#pragma vertex vert\n#pragma fragment frag\n#pragma shader_feature_local _DOTS_ON\n#pragma multi_compile _ DOTASSET_WIDE\n"
                + "float4 vert(float4 p : POSITION) : SV_POSITION { return p; }\nfloat4 frag() : SV_Target { return 1; }\nENDHLSL } } }");
            AssetDatabase.ImportAsset(path);
        }

        string Target(string rest)
        {
            return Spec("{'Targets': [{'AssetPath': '" + Child + "', " + rest + "}]}");
        }

        static string Lines(RunResult r)
        {
            return string.Join("\n", r.Lines.ToArray());
        }

        [Test]
        public void AMisspelledRevertFails([Values("", " -apply")] string apply)
        {
            NewVariant();
            string before = Text(Child);
            RunResult r = Run("EditMaterial", Target("'RevertProperties': ['_Tint', '_Tnt']") + apply);
            Assert.AreEqual(1, r.ExitCode, Lines(r));
            StringAssert.Contains("has no property '_Tnt'", Lines(r));
            StringAssert.Contains("_TintB", Lines(r));
            StringAssert.Contains("_Gone", Lines(r));
            Assert.AreEqual(before, Text(Child));
            Assert.AreEqual(Color.red, AssetDatabase.LoadAssetAtPath<Material>(Child).GetColor("_Tint"));
        }

        // _TintB is the shader's but no override, _Gone an override the shader no longer has.
        [Test]
        public void ANameTheShaderOrTheMaterialKnowsIsReverted()
        {
            NewVariant();
            Ok("EditMaterial", Target("'RevertProperties': ['_TintB']") + " -apply");
            Ok("EditMaterial", Target("'RevertProperties': ['_Gone', '_Tint']") + " -apply");
            StringAssert.DoesNotContain("_Gone", Text(Child));
            StringAssert.DoesNotContain("_Tint", Text(Child));
        }

        [TestCase("EnableKeywords", "_DOTS_ON", false)]
        [TestCase("EnableKeywords", "DOTASSET_WIDE", false)]
        [TestCase("EnableKeywords", "_DOT_ON", true)]
        [TestCase("DisableKeywords", "_DOTS_ON", false)]
        [TestCase("DisableKeywords", "_DOT_ON", true)]
        public void AKeywordNothingKnowsIsNamed(string list, string keyword, bool warns)
        {
            NewVariant();
            RunResult r = Ok("EditMaterial", Target("'" + list + "': ['" + keyword + "']"));
            Assert.AreEqual(warns, r.Lines.Any(l => l.StartsWith("W ") && l.Contains("'" + keyword + "'")), Lines(r));
        }

        // One the material still holds from another shader is dropped, which is what the list is for.
        [Test]
        public void AKeywordOnlyTheMaterialHoldsIsDisabled()
        {
            NewVariant();
            Ok("EditMaterial", Target("'EnableKeywords': ['_OLD']") + " -apply");
            StringAssert.Contains("_OLD", Text(Child));
            RunResult r = Ok("EditMaterial", Target("'DisableKeywords': ['_OLD']") + " -apply");
            Assert.IsFalse(r.Lines.Any(l => l.StartsWith("W ")), Lines(r));
            StringAssert.DoesNotContain("_OLD", Text(Child));
        }

        // The other lists that take names out. A name that is not there may be a second run of the spec, so it is no error.
        [Test]
        public void ATagThatIsNotThereIsNamed()
        {
            RunResult r = Ok("EditProjectSettings", Spec("{'Targets': [{'AssetPath': 'ProjectSettings/TagManager.asset', 'RemoveTags': ['DotAssetNoSuchTag']}]}"));
            Assert.IsTrue(r.Lines.Any(l => l.StartsWith("W ") && l.Contains("'DotAssetNoSuchTag'")), Lines(r));
        }
    }
}
