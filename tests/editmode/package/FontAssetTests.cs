using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
#if DOTASSET_REAL_TMP
using System;
using System.Collections.Generic;
using System.IO.Compression;
using System.Text;
using TMPro;
using Object = UnityEngine.Object;
#endif

namespace DotAsset.Tests
{
    // CreateAsset makes a TextMeshPro font asset from a font file. What a spec may say is checked in every project, with
    // or without TextMeshPro.
    public sealed class FontAssetSpecTests : RunFixture
    {
        [TestCase("'Font': 5", "Font")]
        [TestCase("'Path': '" + Folder + "/Title SDF.asset'", "Font")]
        [TestCase("'Font': 'Assets/Title.ttf', 'Characters': 12", "Characters")]
        [TestCase("'Font': 'Assets/Title.ttf', 'Characters': ''", "Characters")]
        [TestCase("'Font': 'Assets/Title.ttf', 'AtlasSize': 'big'", "AtlasSize")]
        [TestCase("'Font': 'Assets/Title.ttf', 'AtlasSize': 1000", "AtlasSize")]
        [TestCase("'Font': 'Assets/Title.ttf', 'Padding': true", "Padding")]
        [TestCase("'Font': 'Assets/Title.ttf', 'Padding': -1", "Padding")]
        [TestCase("'Font': 'Assets/Title.ttf', 'PointSize': 2.5", "PointSize")]
        [TestCase("'Font': 'Assets/Title.ttf', 'PointSize': -1", "PointSize")]
        [TestCase("'Font': 'Assets/Title.ttf', 'Fallbacks': 'Assets/Other SDF.asset'", "Fallbacks")]
        [TestCase("'Font': 'Assets/Title.ttf', 'Fallbacks': [3]", "Fallbacks")]
        public void AWrongValueIsRefusedByItsKey(string keys, string named)
        {
            RunResult r = Run("CreateAsset", Spec("{'Assets': [{'Kind': 'Folder', 'Path': '" + Folder + "/New'},"
                + "{'Kind': 'FontAsset', " + (keys.Contains("'Path'") ? "" : "'Path': '" + Folder + "/Title SDF.asset', ") + keys + "}]}"));
            string lines = string.Join("\n", r.Lines.ToArray());
            Assert.AreEqual(2, r.ExitCode, lines);
            StringAssert.Contains("Assets[1] " + named + ": ", lines);
            Assert.IsFalse(AssetDatabase.IsValidFolder(Folder + "/New"), "refused before anything is created");
        }

        [Test]
        public void WithoutTextMeshProOrItsAssetsTheReasonNamesWhatIsMissing()
        {
            if (Resources.Load("TMP Settings") != null)
            {
                Assert.Ignore("the project has TextMeshPro and its settings");
            }
            RunResult r = Run("CreateAsset", Spec("{'Assets': [{'Kind': 'FontAsset', 'Path': '" + Folder + "/Title SDF.asset', 'Font': 'Assets/Title.ttf'}]}"));
            string lines = string.Join("\n", r.Lines.ToArray());
            Assert.AreEqual(2, r.ExitCode, lines);
#if DOTASSET_REAL_TMP
            StringAssert.Contains("Import TMP Essential Resources", lines);
#elif UNITY_2023_2_OR_NEWER
            StringAssert.Contains("com.unity.ugui", lines);
#else
            StringAssert.Contains("com.unity.textmeshpro", lines);
#endif
        }
    }

#if DOTASSET_REAL_TMP
    // TextMeshPro's own assets, for a project that has the package without them.
    static class TmpEssentials
    {
        const string Root = "Assets/TextMesh Pro";

        // True when it imported them, then Remove takes them out again.
        public static bool Import()
        {
            if (Resources.Load("TMP Settings") != null)
            {
                return false;
            }
            Assert.IsFalse(AssetDatabase.IsValidFolder(Root), Root + " is there without TMP Settings");
            string package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(TMP_FontAsset).Assembly).resolvedPath;
            Unpack(Path.Combine(package, "Package Resources", "TMP Essential Resources.unitypackage"));
            AssetDatabase.Refresh();
            Assert.IsNotNull(Resources.Load("TMP Settings"), "TextMeshPro's assets were not imported");
            return true;
        }

        // AssetDatabase.ImportPackage waits for the editor's next update, which a test does not give it. The file is a
        // zipped tar with <guid>/asset, <guid>/asset.meta and <guid>/pathname for each asset.
        static void Unpack(string package)
        {
            var files = new Dictionary<string, byte[]>();
            using (var plain = new MemoryStream())
            {
                using (var zip = new GZipStream(File.OpenRead(package), CompressionMode.Decompress))
                {
                    zip.CopyTo(plain);
                }
                byte[] tar = plain.ToArray();
                for (int at = 0; at + 512 <= tar.Length && tar[at] != 0;)
                {
                    string name = Encoding.ASCII.GetString(tar, at, 100).TrimEnd('\0');
                    int size = Convert.ToInt32(Encoding.ASCII.GetString(tar, at + 124, 12).Trim('\0', ' '), 8);
                    files[name.StartsWith("./") ? name.Substring(2) : name] = tar.Skip(at + 512).Take(size).ToArray();
                    at += 512 + (size + 511) / 512 * 512;
                }
            }
            foreach (string pathname in files.Keys.Where(k => k.EndsWith("/pathname")))
            {
                string guid = pathname.Substring(0, pathname.IndexOf('/'));
                string to = DotAssetPaths.Absolute(Encoding.UTF8.GetString(files[pathname]).Split('\n')[0].Trim());
                byte[] asset;
                if (files.TryGetValue(guid + "/asset", out asset))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(to));
                    File.WriteAllBytes(to, asset);
                }
                else
                {
                    Directory.CreateDirectory(to);
                }
                File.WriteAllBytes(to + ".meta", files[guid + "/asset.meta"]);
            }
        }

        public static void Remove()
        {
            AssetDatabase.DeleteAsset(Root);
        }

        // LiberationSans, which comes with them.
        public static string Font()
        {
            string font = AssetDatabase.FindAssets("LiberationSans t:Font").Select(AssetDatabase.GUIDToAssetPath).FirstOrDefault(p => p.EndsWith(".ttf"));
            if (font == null)
            {
                Assert.Ignore("the project has no LiberationSans.ttf");
            }
            return font;
        }
    }

    // The font is TextMeshPro's own LiberationSans.
    public sealed class FontAssetTests : RunFixture
    {
        const string Font = Folder + "/Title.ttf";
        const string Made = Folder + "/Fonts/Title SDF.asset";

        bool imported;

        [OneTimeSetUp]
        public void ImportEssentials()
        {
            imported = TmpEssentials.Import();
        }

        [OneTimeTearDown]
        public void RemoveEssentials()
        {
            if (imported)
            {
                TmpEssentials.Remove();
            }
        }

        [SetUp]
        public void CopyFont()
        {
            Assert.IsTrue(AssetDatabase.CopyAsset(TmpEssentials.Font(), Font));
        }

        string Entry(string keys = "", string font = Font)
        {
            return Spec("{'Assets': [{'Kind': 'FontAsset', 'Path': '" + Made + "', 'Font': '" + font + "'" + keys + "}]}");
        }

        // Objects of a font asset that are only in memory.
        static int InMemory()
        {
            return Resources.FindObjectsOfTypeAll<TMP_FontAsset>().Cast<Object>()
                .Concat(Resources.FindObjectsOfTypeAll<Texture2D>().Where(t => t.format == TextureFormat.Alpha8))
                .Concat(Resources.FindObjectsOfTypeAll<Material>().Where(m => m.shader != null && m.shader.name.StartsWith("TextMeshPro")))
                .Count(o => !EditorUtility.IsPersistent(o));
        }

        void Fails(string reason, string keys = "", string font = Font)
        {
            int before = InMemory();
            RunResult r = Run("CreateAsset", Entry(keys, font));
            string lines = string.Join("\n", r.Lines.ToArray());
            Assert.AreEqual(1, r.ExitCode, lines);
            StringAssert.Contains(reason, lines);
            Assert.IsFalse(File.Exists(Absolute(Made)), "a failed entry leaves a file");
            Assert.IsFalse(AssetDatabase.IsValidFolder(Folder + "/Fonts"), "a failed entry leaves its folder");
            Assert.AreEqual(before, InMemory(), "a failed entry leaves objects in memory");
        }

        // Laying out a new letter writes it into a dynamic font. No run did that, and there is nothing to save by hand.
        [TestCase(true)]
        [TestCase(false)]
        public void OnlyWhatATextWritesIntoADynamicFontIsNoUnsavedWork(bool dynamic)
        {
            TMP_FontAsset font = TMP_FontAsset.CreateFontAsset(AssetDatabase.LoadAssetAtPath<UnityEngine.Font>(Font));
            string path = Folder + "/Living SDF.asset";
            AssetDatabase.CreateAsset(font, path);
            AssetDatabase.AddObjectToAsset(font.atlasTexture, font);
            AssetDatabase.AddObjectToAsset(font.material, font);
            AssetDatabase.SaveAssetIfDirty(font);
            Assert.AreEqual(AtlasPopulationMode.Dynamic, font.atlasPopulationMode);
            CollectionAssert.DoesNotContain(HostRefresh.DirtyFiles(), path);
            var leftovers = new Leftovers();
            var go = new GameObject("Label");
            try
            {
                var text = go.AddComponent<TextMeshPro>();
                text.font = font;
                text.text = "Quay \u00e9\u00df";
                text.ForceMeshUpdate();
                Assert.IsTrue(font.HasCharacter('\u00df'), "it was written into the font");
                string reason;
                if (!dynamic)
                {
                    font.atlasPopulationMode = AtlasPopulationMode.Static;
                    StringAssert.Contains(path, leftovers.AfterRun(false, false));
                    Assert.AreNotEqual(HostRefresh.Held.Nothing, HostRefresh.Look(true, out reason));
                    return;
                }
                CollectionAssert.Contains(HostRefresh.DirtyFiles(), path);
                Assert.IsNull(leftovers.AfterRun(false, false));
                HostRefresh.Look(true, out reason);
                StringAssert.DoesNotContain(path, reason ?? string.Empty, "a host would import nothing new");
                HostRefresh.Look(false, out reason);
                StringAssert.Contains(path, reason, "in an open editor it may be somebody's work");
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        static TMP_FontAsset FromDisk()
        {
            AssetDatabase.ImportAsset(Made, ImportAssetOptions.ForceUpdate);
            var font = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(Made);
            Assert.IsNotNull(font);
            return font;
        }

        // The atlas bytes as the file has them.
        static byte[] AtlasBytes(TMP_FontAsset font)
        {
            Match m = Regex.Match(Text(Made), @"image data: (\d+)\s+_typelessdata: ([0-9a-f]+)");
            Assert.IsTrue(m.Success, "the file holds no atlas");
            string hex = m.Groups[2].Value;
            var bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            }
            Assert.AreEqual(font.atlasWidth * font.atlasHeight, bytes.Length);
            return bytes;
        }

        [Test]
        public void DefaultsMakeAStaticFontWithItsPixelsOnDisk()
        {
            int before = InMemory();
            RunResult r = Ok("CreateAsset", Entry());
            Assert.AreEqual(before, InMemory(), "tried sizes stay in memory");
            TMP_FontAsset font = FromDisk();
            Assert.AreEqual(AtlasPopulationMode.Static, font.atlasPopulationMode);
            Assert.AreEqual(UnityEngine.TextCore.LowLevel.GlyphRenderMode.SDFAA, font.atlasRenderMode);
            Assert.AreEqual(1024, font.atlasWidth);
            Assert.AreEqual(1024, font.atlasHeight);
            Assert.AreEqual(9, font.atlasPadding);
            Assert.AreEqual(1, font.atlasTextures.Length);
            Assert.Greater(font.faceInfo.pointSize, 40);
            foreach (char c in "Az09~ \u00C4\u00FF\u2013\u2019\u2026\u20AC")
            {
                Assert.IsTrue(font.HasCharacter(c), "no " + c);
            }
            Assert.IsNotEmpty(font.fontFeatureTable == null ? new object[0] : KerningPairs(font), "no kerning");

            Object[] all = AssetDatabase.LoadAllAssetsAtPath(Made);
            Assert.AreEqual(3, all.Length);
            Assert.AreEqual("Title SDF", font.name);
            Assert.AreEqual("Title SDF Atlas", font.atlasTexture.name);
            Assert.AreEqual("Title SDF Material", font.material.name);
            Assert.AreEqual(Made, AssetDatabase.GetAssetPath(font.atlasTexture));
            Assert.AreEqual(Made, AssetDatabase.GetAssetPath(font.material));
            Assert.AreEqual("TextMeshPro/Distance Field", font.material.shader.name);
            Assert.AreEqual(font.atlasTexture, font.material.GetTexture("_MainTex"));
            Assert.AreEqual(1024, font.material.GetFloat("_TextureWidth"));
            Assert.AreEqual(10, font.material.GetFloat("_GradientScale"));
            Assert.IsFalse(font.atlasTexture.isReadable, "a static atlas is not readable");
            Assert.AreEqual(1024, font.atlasTexture.width);

            string guid = AssetDatabase.AssetPathToGUID(Font);
            Assert.AreEqual(guid, font.creationSettings.sourceFontFileGUID);
            Assert.AreEqual(guid, new SerializedObject(font).FindProperty("m_SourceFontFileGUID").stringValue);
            Assert.IsNull(font.sourceFontFile, "a static font asset would take the font file into the build");

            byte[] atlas = AtlasBytes(font);
            foreach (char c in "AgQ\u20AC")
            {
                var rect = font.characterLookupTable[c].glyph.glyphRect;
                int most = 0;
                for (int y = rect.y; y < rect.y + rect.height; y++)
                {
                    for (int x = rect.x; x < rect.x + rect.width; x++)
                    {
                        most = Mathf.Max(most, atlas[y * 1024 + x]);
                    }
                }
                Assert.Greater(most, 128, "the atlas is empty where " + c + " is");
            }
            Assert.IsFalse(EditorUtility.IsDirty(font));
            Assert.IsFalse(r.Lines.Any(l => l.Contains("does not have")), "LiberationSans has every default character");
        }

        static object[] KerningPairs(TMP_FontAsset font)
        {
            SerializedProperty pairs = new SerializedObject(font).FindProperty("m_FontFeatureTable.m_GlyphPairAdjustmentRecords");
            return new object[pairs.arraySize];
        }

        [Test]
        public void ATextDrawsItsLettersWithIt()
        {
            Ok("CreateAsset", Entry(", 'Characters': 'Helo', 'AtlasSize': 256"));
            TMP_FontAsset font = FromDisk();
            var go = new GameObject("Label");
            try
            {
                var text = go.AddComponent<TextMeshPro>();
                text.font = font;
                text.text = "Hello";
                text.ForceMeshUpdate();
                Assert.AreEqual(5, text.textInfo.characterCount);
                foreach (TMP_CharacterInfo c in text.textInfo.characterInfo.Take(5))
                {
                    Assert.AreEqual(font, c.fontAsset);
                    Assert.IsTrue(c.isVisible);
                    Assert.Greater(c.topRight.x, c.bottomLeft.x);
                }
                Assert.AreEqual(font.material, text.fontSharedMaterial);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void TheSizeItFindsIsTheLargest()
        {
            Ok("CreateAsset", Entry(", 'Characters': 'ABCDEFGH', 'AtlasSize': 128, 'Padding': 4"));
            int size = Mathf.RoundToInt((float)FromDisk().faceInfo.pointSize);
            AssetDatabase.DeleteAsset(Folder + "/Fonts");
            Fails("do not fit", ", 'Characters': 'ABCDEFGH', 'AtlasSize': 128, 'Padding': 4, 'PointSize': " + (size + 1));
            Ok("CreateAsset", Entry(", 'Characters': 'ABCDEFGH', 'AtlasSize': 128, 'Padding': 4, 'PointSize': " + size));
            Assert.AreEqual(size, Mathf.RoundToInt((float)FromDisk().faceInfo.pointSize));
        }

        [Test]
        public void APointSizeThatIsTooLargeFails()
        {
            Fails("PointSize 300: ", ", 'PointSize': 300");
        }

        [Test]
        public void CharactersThatFitAtNoSizeFail()
        {
            Fails("at any size", ", 'AtlasSize': 32");
        }

        [Test]
        public void MissingCharactersAreNamedInOneWarning()
        {
            // A Chinese letter, an emoji outside the first plane, and a wide space that is not worth a word.
            RunResult r = Ok("CreateAsset", Entry(", 'AtlasSize': 256, 'Characters': 'AB\u4E2D\uD83D\uDE00\u3000'"));
            string warning = r.Lines.Single(l => l.Contains("does not have"));
            StringAssert.Contains("U+4E2D", warning);
            StringAssert.Contains("U+1F600", warning);
            StringAssert.DoesNotContain("U+3000", warning);
            Assert.IsTrue(FromDisk().HasCharacter('B'));
        }

        // LiberationSans has nothing outside the first plane, Windows has a font that does.
        [Test]
        public void AnEmojiTheFontHasIsPutIn()
        {
            string symbols = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "seguisym.ttf");
            if (!File.Exists(symbols))
            {
                Assert.Ignore("no " + symbols);
            }
            string copy = Folder + "/Symbols.ttf";
            File.Copy(symbols, Absolute(copy));
            AssetDatabase.ImportAsset(copy);
            RunResult r = Ok("CreateAsset", Entry(", 'AtlasSize': 256, 'Characters': 'A\uD83D\uDE00'", copy));
            Assert.IsFalse(r.Lines.Any(l => l.Contains("does not have")));
            CollectionAssert.AreEquivalent(new uint[] { 'A', 0x1F600 }, FromDisk().characterTable.Select(c => c.unicode));
        }

        [Test]
        public void AFontWithNoneOfTheCharactersFails()
        {
            Fails("has none of the characters", ", 'Characters': '\u4E2D'");
        }

        [Test]
        public void APathThatIsNoFontFails([Values(Folder + "/Gone.ttf", Red)] string font)
        {
            Fails("no font at " + font, "", font);
        }

        [Test]
        public void AFontWithoutItsDataFails()
        {
            var importer = (TrueTypeFontImporter)AssetImporter.GetAtPath(Font);
            importer.includeFontData = false;
            importer.SaveAndReimport();
            Fails("Include Font Data");
        }

        [Test]
        public void FallbacksAreSetAndAnUnknownOneFails()
        {
            Fails("no TextMeshPro font asset at " + Red, ", 'Fallbacks': ['" + Red + "']");
            string other = Folder + "/Other SDF.asset";
            Ok("CreateAsset", Spec("{'Assets': [{'Kind': 'FontAsset', 'Path': '" + other + "', 'Font': '" + Font + "', 'Characters': 'xyz', 'AtlasSize': 128},"
                + "{'Kind': 'FontAsset', 'Path': '" + Made + "', 'Font': '" + Font + "', 'Characters': 'abc', 'AtlasSize': 128, 'Fallbacks': ['" + other + "']}]}"));
            Assert.AreEqual(other, AssetDatabase.GetAssetPath(FromDisk().fallbackFontAssetTable.Single()));
        }

        [Test]
        public void AnExistingOneIsSkippedAndUndoRunRemovesIt()
        {
            RunResult made = Ok("CreateAsset", Entry(", 'Characters': 'abc', 'AtlasSize': 128"));
            byte[] before = File.ReadAllBytes(Absolute(Made));
            RunResult again = Ok("CreateAsset", Entry(", 'Characters': 'xyz', 'AtlasSize': 128"));
            Assert.IsTrue(again.Lines.Any(l => l.Contains("already exists, skipped")));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(Absolute(Made)));
            string journal = made.Outputs.First(o => o.EndsWith("journal.json"));
            Ok("UndoRun", "-run=" + Path.GetFileName(Path.GetDirectoryName(journal)) + " -apply");
            Assert.IsFalse(File.Exists(Absolute(Made)));
        }
    }
#endif
}
