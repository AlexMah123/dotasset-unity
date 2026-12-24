using System;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DotAsset.Tests
{
    // A texture without Read/Write saved in an asset file, as a static TextMeshPro font holds its atlas. Unity refuses to
    // clone one, and the pixels in the file must survive the run.
    public sealed class UnreadableTextureTests : RunFixture
    {
        const string One = Folder + "/One.png";
        const string Two = Folder + "/Two.png";
        const string Holder = Folder + "/Holder.asset";

        // The file as Unity loads it, its texture not readable.
        static void Reload(string path)
        {
            foreach (Texture2D t in AssetDatabase.LoadAllAssetsAtPath(path).OfType<Texture2D>())
            {
                using (var so = new SerializedObject(t))
                {
                    so.FindProperty("m_IsReadable").boolValue = false;
                    so.ApplyModifiedPropertiesWithoutUndo();
                }
                EditorUtility.SetDirty(t);
            }
            AssetDatabase.SaveAssetIfDirty(AssetDatabase.LoadMainAssetAtPath(path));
            string file = Absolute(path);
            byte[] asset = File.ReadAllBytes(file), meta = File.ReadAllBytes(file + ".meta");
            AssetDatabase.DeleteAsset(path);
            File.WriteAllBytes(file, asset);
            File.WriteAllBytes(file + ".meta", meta);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        }

        static Texture2D Pixels(string name)
        {
            var texture = new Texture2D(16, 16, TextureFormat.RGBA32, false) { name = name };
            texture.SetPixels32(Enumerable.Range(0, 256).Select(i => new Color32((byte)i, 7, 9, 255)).ToArray());
            texture.Apply();
            return texture;
        }

        static void NewHolder()
        {
            WritePng(One);
            WritePng(Two);
            var holder = ScriptableObject.CreateInstance<RunTestHolder>();
            holder.any = AssetDatabase.LoadAssetAtPath<Texture2D>(One);
            AssetDatabase.CreateAsset(holder, Holder);
            AssetDatabase.AddObjectToAsset(Pixels("Atlas"), holder);
            AssetDatabase.SaveAssetIfDirty(holder);
            Reload(Holder);
            Assert.IsFalse(Atlas(Holder).isReadable);
            StringAssert.Contains("image data: 1024", Text(Holder));
        }

        static Texture2D Atlas(string path)
        {
            return AssetDatabase.LoadAllAssetsAtPath(path).OfType<Texture2D>().Single();
        }

        static string Lines(RunResult r)
        {
            return string.Join("\n", r.Lines.ToArray());
        }

        const string Args = "-from=" + One + " -to=" + Two + " -scandir=" + Folder;

        [Test]
        public void RemapReferenceWritesTheReferenceAndNothingElse()
        {
            NewHolder();
            string before = Text(Holder);
            Ok("RemapReference", Args);
            Assert.AreEqual(before, Text(Holder));
            Ok("RemapReference", Args + " -apply");
            Assert.AreEqual(before.Replace(AssetDatabase.AssetPathToGUID(One), AssetDatabase.AssetPathToGUID(Two)), Text(Holder));
            Assert.IsFalse(AssetDatabase.LoadAllAssetsAtPath(Holder).Any(o => EditorUtility.IsDirty(o)));
        }

        [Test]
        public void AFailedRemapReferenceLeavesNothingUnsaved()
        {
            NewHolder();
            string before = Text(Holder);
            RunResult r;
            using (new FileStream(Absolute(Holder), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                r = Run("RemapReference", Args + " -apply");
            }
            Assert.AreEqual(1, r.ExitCode, Lines(r));
            StringAssert.DoesNotContain("not readable", Lines(r));
            Object[] objects = AssetDatabase.LoadAllAssetsAtPath(Holder);
            Assert.IsFalse(objects.Any(o => EditorUtility.IsDirty(o)));
            foreach (Object o in objects)
            {
                EditorUtility.SetDirty(o);
            }
            AssetDatabase.SaveAssetIfDirty(objects[0]);
            Assert.AreEqual(before, Text(Holder));
        }

        [Test]
        public void EditAssetEditsTheTexture()
        {
            NewHolder();
            string before = Text(Holder);
            string spec = Spec("{'Targets': [{'AssetPath': '" + Holder + "', 'Sub': 'Atlas', 'Properties': {'m_TextureSettings.m_Aniso': 3}}]}");
            string json = EditorJsonUtility.ToJson(Atlas(Holder));
            Ok("EditAsset", spec);
            Assert.AreEqual(json, EditorJsonUtility.ToJson(Atlas(Holder)));
            Assert.IsFalse(EditorUtility.IsDirty(Atlas(Holder)));
            foreach (Object o in AssetDatabase.LoadAllAssetsAtPath(Holder))
            {
                EditorUtility.SetDirty(o);
            }
            AssetDatabase.SaveAssetIfDirty(AssetDatabase.LoadMainAssetAtPath(Holder));
            Assert.AreEqual(before, Text(Holder), "the save after a dry run");
            Ok("EditAsset", spec + " -apply");
            StringAssert.Contains("m_Aniso: 1", before);
            Assert.AreEqual(before.Replace("m_Aniso: 1", "m_Aniso: 3"), Text(Holder));
        }

        // The file's main object is the texture, which the run leaves alone.
        [Test]
        public void RemapReferenceSavesAMaterialInATexturesFile()
        {
            WritePng(One);
            WritePng(Two);
            AssetDatabase.CreateAsset(Pixels("Holder"), Holder);
            Shader shader = Shader.Find("Unlit/Texture") ?? Shader.Find("Sprites/Default");
            AssetDatabase.AddObjectToAsset(new Material(shader) { name = "Face", mainTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(One) }, Holder);
            AssetDatabase.SaveAssetIfDirty(AssetDatabase.LoadMainAssetAtPath(Holder));
            Reload(Holder);
            string before = Text(Holder);
            StringAssert.Contains(AssetDatabase.AssetPathToGUID(One), before);
            Ok("RemapReference", Args + " -apply");
            Assert.AreEqual(before.Replace(AssetDatabase.AssetPathToGUID(One), AssetDatabase.AssetPathToGUID(Two)), Text(Holder));
        }

        // What the texture kinds hold besides pixels, put back from a dropped edit.
        [TestCase("Cubemap")]
        [TestCase("Texture2DArray")]
        [TestCase("Texture3D")]
        public void EditAssetEditsAnotherKind(string kind)
        {
            string path = Folder + "/Kind.asset";
            Texture texture;
            if (kind == "Cubemap")
            {
                var cube = new Cubemap(4, TextureFormat.RGBA32, false);
                cube.SetPixel(CubemapFace.PositiveY, 1, 1, Color.red);
                cube.Apply();
                texture = cube;
            }
            else if (kind == "Texture2DArray")
            {
                var array = new Texture2DArray(4, 4, 2, TextureFormat.RGBA32, false);
                array.SetPixels32(Enumerable.Repeat(new Color32(1, 2, 3, 4), 16).ToArray(), 1);
                array.Apply();
                texture = array;
            }
            else
            {
                var volume = new Texture3D(4, 4, 2, TextureFormat.RGBA32, false);
                volume.SetPixels32(Enumerable.Repeat(new Color32(1, 2, 3, 4), 32).ToArray());
                volume.Apply();
                texture = volume;
            }
            AssetDatabase.CreateAsset(texture, path);
            using (var so = new SerializedObject(texture))
            {
                so.FindProperty("m_IsReadable").boolValue = false;
                so.ApplyModifiedPropertiesWithoutUndo();
            }
            EditorUtility.SetDirty(texture);
            AssetDatabase.SaveAssetIfDirty(texture);
            Reload2(path);
            string before = Text(path);
            texture = AssetDatabase.LoadAssetAtPath<Texture>(path);
            Assert.IsFalse(texture.isReadable);
            string spec = Spec("{'Targets': [{'AssetPath': '" + path + "', 'Properties': {'m_TextureSettings.m_FilterMode': 0}}]}");
            Ok("EditAsset", spec);
            Assert.IsFalse(EditorUtility.IsDirty(texture));
            EditorUtility.SetDirty(texture);
            AssetDatabase.SaveAssetIfDirty(texture);
            Assert.AreEqual(before, Text(path), "the save after a dry run");
            Ok("EditAsset", spec + " -apply");
            Assert.AreEqual(before.Replace("m_FilterMode: 1", "m_FilterMode: 0"), Text(path));
        }

        static void Reload2(string path)
        {
            string file = Absolute(path);
            byte[] asset = File.ReadAllBytes(file), meta = File.ReadAllBytes(file + ".meta");
            AssetDatabase.DeleteAsset(path);
            File.WriteAllBytes(file, asset);
            File.WriteAllBytes(file + ".meta", meta);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        }

        // The real thing: a static font of TextMeshPro, its atlas and material in the font's file.
        [Test]
        public void AStaticTextMeshProFontIsRemappedAndEdited()
        {
            Type type = Type.GetType("TMPro.TMP_FontAsset, Unity.TextMeshPro");
            const string arial = "C:/Windows/Fonts/arial.ttf";
            if (type == null || !File.Exists(arial))
            {
                Assert.Ignore("needs TextMeshPro and a font file");
            }
            string ttf = Folder + "/Letters.ttf";
            File.Copy(arial, Absolute(ttf));
            AssetDatabase.ImportAsset(ttf);
            WritePng(One);
            WritePng(Two);
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            // The project does not have TextMeshPro's own resources, which are the settings and the shader.
            FieldInfo settings = Type.GetType("TMPro.TMP_Settings, Unity.TextMeshPro").GetField("s_Instance", BindingFlags.Static | BindingFlags.NonPublic);
            object had = settings.GetValue(null);
            if (had as Object == null)
            {
                settings.SetValue(null, ScriptableObject.CreateInstance(settings.FieldType));
            }
            const string shader = "TextMeshPro/Mobile/Distance Field";
            if (Shader.Find(shader) == null)
            {
                File.WriteAllText(Absolute(Folder + "/Letters.shader"), "Shader \"" + shader + "\" { Properties { _MainTex (\"Atlas\", 2D) = \"white\" {} _FaceTex (\"Face\", 2D) = \"white\" {} } SubShader { Pass { } } }");
                AssetDatabase.ImportAsset(Folder + "/Letters.shader");
            }
            try
            {
                RemapAndEditFont(type, ttf);
            }
            finally
            {
                if (had as Object == null)
                {
                    Object.DestroyImmediate((Object)settings.GetValue(null));
                    settings.SetValue(null, had);
                }
            }
        }

        void RemapAndEditFont(Type type, string ttf)
        {
            var font = (ScriptableObject)type.GetMethod("CreateFontAsset", new[] { typeof(Font) }).Invoke(null, new object[] { AssetDatabase.LoadAssetAtPath<Font>(ttf) });
            Assert.IsNotNull(font, "TextMeshPro made no font asset");
            string path = Folder + "/Letters.asset";
            AssetDatabase.CreateAsset(font, path);
            var material = (Material)(type.GetField("material") != null ? type.GetField("material").GetValue(font) : type.GetProperty("material").GetValue(font, null));
            var atlas = ((Texture2D[])type.GetProperty("atlasTextures").GetValue(font, null))[0];
            atlas.name = "Letters Atlas";
            material.name = "Letters Material";
            AssetDatabase.AddObjectToAsset(material, font);
            AssetDatabase.AddObjectToAsset(atlas, font);
            MethodInfo add = type.GetMethods().First(m => m.Name == "TryAddCharacters" && m.GetParameters()[0].ParameterType == typeof(string) && m.GetParameters().Length == 2);
            add.Invoke(font, new object[] { "ABCabc", false });
            PropertyInfo mode = type.GetProperty("atlasPopulationMode");
            mode.SetValue(font, Enum.Parse(mode.PropertyType, "Static"), null);
            material.SetTexture("_FaceTex", AssetDatabase.LoadAssetAtPath<Texture2D>(One));
            foreach (Object o in new Object[] { font, material, atlas })
            {
                EditorUtility.SetDirty(o);
            }
            AssetDatabase.SaveAssetIfDirty(font);
            // As the Font Asset Creator and the font's Inspector do for a static one.
            Reload(path);
            string before = Text(path);
            Assert.IsFalse(Atlas(path).isReadable, "the atlas of a static font");
            StringAssert.Contains(AssetDatabase.AssetPathToGUID(One), before);
            // The font's own scripts change it when it loads, so its file is compared by the atlas and the reference.
            Ok("RemapReference", Args);
            Assert.AreEqual(before, Text(path));
            Ok("RemapReference", Args + " -apply");
            string after = Text(path);
            StringAssert.Contains(AssetDatabase.AssetPathToGUID(Two), after);
            StringAssert.DoesNotContain(AssetDatabase.AssetPathToGUID(One), after);
            Assert.AreEqual(Image(before), Image(after));
            string spec = Spec("{'Targets': [{'AssetPath': '" + path + "', 'Sub': 'Letters Atlas', 'Properties': {'m_TextureSettings.m_FilterMode': 0}}]}");
            Ok("EditAsset", spec);
            Assert.AreEqual(after, Text(path));
            Ok("EditAsset", spec + " -apply");
            Assert.AreEqual(Image(before), Image(Text(path)));
            Assert.AreEqual(FilterMode.Point, Atlas(path).filterMode);
        }

        static string Image(string text)
        {
            string data = System.Text.RegularExpressions.Regex.Match(text, "_typelessdata: ([0-9a-f]+)").Groups[1].Value;
            Assert.Greater(data.Trim('0').Length, 100, "the atlas has no pixels");
            return data;
        }
    }
}
