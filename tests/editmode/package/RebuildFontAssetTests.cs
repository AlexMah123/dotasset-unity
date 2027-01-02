#if DOTASSET_REAL_TMP
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using TMPro;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DotAsset.Tests
{
    // CreateAsset -rebuild: a font asset made again from its changed spec keeps its GUID and the local IDs of the font
    // asset, its atlas and its material, so texts, presets and fallback lists that point to them still hold.
    public sealed class RebuildFontAssetTests : RunFixture
    {
        const string Font = Folder + "/Title.ttf";
        const string Made = Folder + "/Fonts/Title SDF.asset";
        const string Preset = Folder + "/Fonts/Title Outline.mat";
        const string Label = Folder + "/Label.prefab";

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
        public void BuildFont()
        {
            Assert.IsTrue(AssetDatabase.CopyAsset(TmpEssentials.Font(), Font));
            Ok("CreateAsset", Entry("abc"));
        }

        [TearDown]
        public void Leave()
        {
            DotAssetPaths.Tries = 40;
            Assert.IsEmpty(Directory.GetDirectories(Application.dataPath, "DotAssetRebuild*"), "the folder the font asset was built in is left");
        }

        string Entry(string characters, string keys = "", string path = Made)
        {
            return Spec("{'Assets': [{'Kind': 'FontAsset', 'Path': '" + path + "', 'Font': '" + Font + "', 'AtlasSize': 256, 'Characters': '" + characters + "'" + keys + "}]}");
        }

        RunResult Rebuild(string characters, string keys = "")
        {
            return Ok("CreateAsset", Entry(characters, keys) + " -rebuild");
        }

        static string Lines(RunResult r)
        {
            return string.Join("\n", r.Lines.ToArray());
        }

        static TMP_FontAsset Loaded(string path = Made)
        {
            var font = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(path);
            Assert.IsNotNull(font, "no font asset at " + path);
            return font;
        }

        static string Id(Object o)
        {
            string guid;
            long id;
            Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(o, out guid, out id));
            return guid + " " + id;
        }

        // The font asset, its atlas and its material.
        static string[] Ids()
        {
            TMP_FontAsset font = Loaded();
            return new[] { Id(font), Id(font.atlasTexture), Id(font.material) };
        }

        static char[] Characters()
        {
            return Loaded().characterTable.Select(c => (char)c.unicode).ToArray();
        }

        static Material MakePreset()
        {
            var preset = new Material(Loaded().material) { name = "Title Outline" };
            preset.SetFloat("_OutlineWidth", 0.2f);
            AssetDatabase.CreateAsset(preset, Preset);
            AssetDatabase.SaveAssetIfDirty(preset);
            return preset;
        }

        static void Save(Object o)
        {
            EditorUtility.SetDirty(o);
            AssetDatabase.SaveAssetIfDirty(o);
        }

        // A prefab with two texts of the font, one with its own material and one with the preset.
        static void MakeLabel(Material preset)
        {
            var go = new GameObject("Label");
            var other = new GameObject("Outlined");
            other.transform.SetParent(go.transform);
            try
            {
                var plain = go.AddComponent<TextMeshPro>();
                plain.font = Loaded();
                plain.text = "abc";
                var outlined = other.AddComponent<TextMeshPro>();
                outlined.font = Loaded();
                outlined.fontSharedMaterial = preset;
                outlined.text = "cab";
                PrefabUtility.SaveAsPrefabAsset(go, Label);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void TheIdsStayAndTheLinksToItHold()
        {
            Material preset = MakePreset();
            MakeLabel(preset);
            string fallingBack = Folder + "/Fonts/Digits SDF.asset";
            Ok("CreateAsset", Entry("123", ", 'Fallbacks': ['" + Made + "']", fallingBack));
            string[] before = Ids();
            byte[] meta = File.ReadAllBytes(Absolute(Made) + ".meta");
            byte[][] users = new[] { Label, Preset, fallingBack }.Select(p => File.ReadAllBytes(Absolute(p))).ToArray();

            RunResult r = Rebuild("abcdef");
            StringAssert.Contains("rebuilt FontAsset " + Made, Lines(r));
            StringAssert.Contains("created 0, rebuilt 1, unchanged 0, already existed 0, failed 0", Lines(r));
            StringAssert.Contains(" 3 added, 0 gone", Lines(r));
            Assert.AreEqual(0, r.Warnings, Lines(r));
            CollectionAssert.AreEqual(before, Ids());
            CollectionAssert.AreEqual(meta, File.ReadAllBytes(Absolute(Made) + ".meta"));
            CollectionAssert.AreEqual("abcdef", Characters());
            Assert.IsTrue(Loaded().HasCharacter('f'), "the font in memory still has its old tables");
            Assert.AreEqual(3, AssetDatabase.LoadAllAssetsAtPath(Made).Length);
            Assert.AreEqual("Title SDF", Loaded().name);
            Assert.IsFalse(Loaded().atlasTexture.isReadable);

            foreach (string path in new[] { Label, Preset, fallingBack })
            {
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            }
            var root = AssetDatabase.LoadAssetAtPath<GameObject>(Label);
            foreach (TextMeshPro text in root.GetComponentsInChildren<TextMeshPro>(true))
            {
                Assert.AreEqual(Loaded(), text.font, text.name);
                Assert.AreEqual(text.name == "Outlined" ? preset : Loaded().material, text.fontSharedMaterial, text.name);
            }
            Assert.AreEqual(Loaded().atlasTexture, preset.GetTexture("_MainTex"));
            Assert.AreEqual(Loaded().atlasTexture, Loaded().material.GetTexture("_MainTex"));
            Assert.AreEqual(Loaded(), Loaded(fallingBack).fallbackFontAssetTable.Single());
            byte[][] after = new[] { Label, Preset, fallingBack }.Select(p => File.ReadAllBytes(Absolute(p))).ToArray();
            for (int i = 0; i < users.Length; i++)
            {
                CollectionAssert.AreEqual(users[i], after[i]);
            }
        }

        [Test]
        public void FewerCharactersAreOutAndCounted()
        {
            RunResult r = Rebuild("bxy");
            StringAssert.Contains(Made + ": 3 characters at point size", Lines(r));
            StringAssert.Contains(" 2 added, 2 gone", Lines(r));
            CollectionAssert.AreEquivalent("bxy", Characters());
            Assert.IsFalse(Loaded().HasCharacter('a'));
        }

        // A text in the scene draws again when the font changes, and TextMeshPro writes into the material as it does.
        [Test]
        public void ATextThatDrewWithItIsNoUnsavedWork()
        {
            var go = new GameObject("Label");
            try
            {
                var text = go.AddComponent<TextMeshPro>();
                text.font = Loaded();
                text.text = "abc";
                text.ForceMeshUpdate();
                Assert.IsTrue(EditorUtility.IsDirty(Loaded().material), "TextMeshPro no longer marks the material");
                RunResult r = Rebuild("abcd");
                Assert.AreEqual(0, r.Warnings, Lines(r));
                StringAssert.Contains(" 1 added, 0 gone", Lines(r));
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void AnUnchangedSpecLeavesTheFileAlone()
        {
            // Texts have drawn with it and the project was saved, which puts TextMeshPro's ratios into the file.
            MakeLabel(MakePreset());
            AssetDatabase.SaveAssetIfDirty(Loaded());
            StringAssert.Contains("_ScaleRatioA: 0.", Text(Made));
            byte[] before = File.ReadAllBytes(Absolute(Made));
            DateTime written = File.GetLastWriteTimeUtc(Absolute(Made));
            for (int i = 0; i < 2; i++)
            {
                RunResult r = Rebuild("abc");
                StringAssert.Contains(Made + ": the values are already there, not saved", Lines(r));
                StringAssert.Contains("created 0, rebuilt 0, unchanged 1, already existed 0, failed 0", Lines(r));
                Assert.AreEqual(0, r.Warnings, Lines(r));
                CollectionAssert.AreEqual(before, File.ReadAllBytes(Absolute(Made)));
                Assert.AreEqual(written, File.GetLastWriteTimeUtc(Absolute(Made)));
            }
        }

        // Runs the rebuild, which must fail with reason and leave the file as it is.
        void Refused(string reason, string keys = "")
        {
            byte[] before = File.ReadAllBytes(Absolute(Made));
            RunResult r = Run("CreateAsset", Entry("abcd", keys) + " -rebuild");
            Assert.AreEqual(1, r.ExitCode, Lines(r));
            StringAssert.Contains("CreateAsset failed for " + Made + ". Reason: ", Lines(r));
            StringAssert.Contains(reason, Lines(r));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(Absolute(Made)));
        }

        [Test]
        public void AFailedEntryLeavesTheOldOne()
        {
            Refused("do not fit", ", 'PointSize': 300");
            Refused("cannot be its own fallback", ", 'Fallbacks': ['" + Made + "']");
            DotAssetPaths.Tries = 2;
            AssetDatabase.ReleaseCachedFileHandles();
            using (new FileStream(Absolute(Made), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                Refused("another program");
            }
        }

        [Test]
        public void UnsavedChangesAreRefused()
        {
            Material material = Loaded().material;
            material.SetFloat("_FaceDilate", 0.3f);
            EditorUtility.SetDirty(material);
            Refused(Made + " has unsaved changes in the editor");
            Assert.AreEqual(0.3f, Loaded().material.GetFloat("_FaceDilate"), "the unsaved change is lost");
            EditorUtility.ClearDirty(material);
        }

        [Test]
        public void WhatIsNoFontAssetIsRefused()
        {
            AssetDatabase.DeleteAsset(Made);
            AssetDatabase.CreateAsset(new Material(Shader.Find("TextMeshPro/Distance Field")), Made);
            AssetDatabase.SaveAssets();
            Refused(Made + " is not a TextMeshPro font asset");
        }

        [Test]
        public void ADynamicFontAssetIsRefusedUntilItIsStatic()
        {
            AssetDatabase.DeleteAsset(Made);
            TMP_FontAsset font = TMP_FontAsset.CreateFontAsset(AssetDatabase.LoadAssetAtPath<UnityEngine.Font>(Font));
            AssetDatabase.CreateAsset(font, Made);
            AssetDatabase.AddObjectToAsset(font.atlasTexture, font);
            AssetDatabase.AddObjectToAsset(font.material, font);
            AssetDatabase.SaveAssetIfDirty(font);
            Refused(Made + " is a dynamic font asset");

            Ok("EditAsset", Spec("{'Targets': [{'AssetPath': '" + Made + "', 'Properties': {'m_AtlasPopulationMode': 0}}]}") + " -apply");
            Rebuild("abcd");
            Assert.AreEqual(AtlasPopulationMode.Static, Loaded().atlasPopulationMode);
            CollectionAssert.AreEqual("abcd", Characters());
        }

        [Test]
        public void WhatWasSetByHandIsNamed()
        {
            TMP_FontAsset font = Loaded();
            Material material = font.material;
            material.SetFloat("_OutlineWidth", 0.15f);
            material.EnableKeyword("OUTLINE_ON");
            font.boldStyle = 1.5f;
            var extra = new Material(material) { name = "Extra Glow" };
            AssetDatabase.AddObjectToAsset(extra, font);
            var sheet = new Texture2D(4, 4, TextureFormat.Alpha8, false) { name = "Title SDF Atlas 1" };
            AssetDatabase.AddObjectToAsset(sheet, font);
            string other = Folder + "/Fonts/Digits SDF.asset";
            Ok("CreateAsset", Entry("123", "", other));
            font.fallbackFontAssetTable = new List<TMP_FontAsset> { Loaded(other) };
            EditorUtility.SetDirty(material);
            Save(font);

            RunResult r = Rebuild("abc");
            string warnings = string.Join("\n", r.Lines.Where(l => l.Contains(Made + ": ") && (l.Contains("lost") || l.Contains("gone:"))).ToArray());
            foreach (string named in new[] { "_OutlineWidth", "OUTLINE_ON", "boldStyle", "Digits SDF", "Extra Glow (Material)", "Title SDF Atlas 1 (Texture2D)" })
            {
                StringAssert.Contains(named, warnings, Lines(r));
            }
            StringAssert.DoesNotContain("_GradientScale", Lines(r));
            StringAssert.DoesNotContain("_ScaleRatio", Lines(r));
            Assert.AreEqual(2, r.Warnings, Lines(r));
            Assert.AreEqual(3, AssetDatabase.LoadAllAssetsAtPath(Made).Length);
            Assert.AreEqual(0f, Loaded().material.GetFloat("_OutlineWidth"));
        }

        [Test]
        public void PresetsOfAnotherPaddingOrAtlasSizeAreNamed()
        {
            Material preset = MakePreset();
            RunResult r = Rebuild("abcd");
            StringAssert.DoesNotContain(Preset, Lines(r));
            r = Rebuild("abcd", ", 'Padding': 5");
            string warning = r.Lines.Single(l => l.Contains(Preset));
            StringAssert.Contains("_GradientScale", warning);
            Assert.AreEqual(1, r.Warnings, Lines(r));
            Assert.AreEqual(6, Loaded().material.GetFloat("_GradientScale"));
            Assert.AreEqual(10, preset.GetFloat("_GradientScale"), "a preset file is left alone");

            // A preset that has the new values already is not named.
            preset.SetFloat("_GradientScale", 8);
            Save(preset);
            r = Rebuild("abcd", ", 'Padding': 7");
            StringAssert.DoesNotContain(Preset, Lines(r));
        }

        [Test]
        public void UndoRunBringsTheOldOneBack()
        {
            byte[] before = File.ReadAllBytes(Absolute(Made));
            RunResult r = Rebuild("xyz");
            CollectionAssert.AreNotEqual(before, File.ReadAllBytes(Absolute(Made)));
            string journal = r.Outputs.First(o => o.EndsWith("journal.json"));
            Ok("UndoRun", "-run=" + Path.GetFileName(Path.GetDirectoryName(journal)) + " -apply");
            CollectionAssert.AreEqual(before, File.ReadAllBytes(Absolute(Made)));
            AssetDatabase.ImportAsset(Made, ImportAssetOptions.ForceUpdate);
            CollectionAssert.AreEqual("abc", Characters());
        }
    }
}
#endif
