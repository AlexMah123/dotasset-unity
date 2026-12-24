using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // ImporterExport's Summary says what the import settings are, and written back it changes nothing it does not name.
    public sealed class ImporterSummaryTests : RunFixture
    {
        const string Fence = Folder + "/Fence.png";

        static TextureImporter Importer
        {
            get { return (TextureImporter)AssetImporter.GetAtPath(Fence); }
        }

        static void NewFence(TextureWrapMode u, TextureWrapMode v, TextureWrapMode w)
        {
            WritePng(Fence);
            TextureImporter importer = Importer;
            importer.wrapModeU = u;
            importer.wrapModeV = v;
            importer.wrapModeW = w;
            importer.SaveAndReimport();
        }

        static string Wrap()
        {
            TextureImporter t = Importer;
            return t.wrapModeU + "/" + t.wrapModeV + "/" + t.wrapModeW;
        }

        string Texture(string block)
        {
            return Spec("{\"Targets\": [{\"AssetPath\": \"" + Fence + "\", \"Texture\": " + block + "}]}");
        }

        static string Planned(RunResult r)
        {
            return string.Join(", ", r.Plan.Where(p => p["Property"] != null)
                .Select(p => p["Property"] + " " + p["Before"] + " > " + p["After"]).OrderBy(p => p, System.StringComparer.Ordinal).ToArray());
        }

        [Test]
        public void ASummaryKeepsEveryDirection()
        {
            NewFence(TextureWrapMode.Repeat, TextureWrapMode.Clamp, TextureWrapMode.Mirror);
            var summary = (JObject)Export("ImporterExport", Fence)["Summary"];
            RunResult same = Ok("EditImporter", Texture(summary.ToString(Formatting.None)));
            Assert.AreEqual("", Planned(same));
            summary["FilterMode"] = "Point";
            string spec = Texture(summary.ToString(Formatting.None));
            Assert.AreEqual("Texture.FilterMode Bilinear > Point", Planned(Ok("EditImporter", spec)));
            Ok("EditImporter", spec + " -apply");
            Assert.AreEqual("Repeat/Clamp/Mirror", Wrap());
            Assert.AreEqual(FilterMode.Point, Importer.filterMode);
        }

        [Test]
        public void TheOtherDirectionsAreShownOnlyWhenTheyDiffer()
        {
            NewFence(TextureWrapMode.Clamp, TextureWrapMode.Clamp, TextureWrapMode.Clamp);
            var summary = (JObject)Export("ImporterExport", Fence)["Summary"];
            Assert.AreEqual("Clamp", (string)summary["WrapMode"]);
            Assert.IsNull(summary["WrapModeV"]);
            Assert.IsNull(summary["WrapModeW"]);
        }

        // Before is the state of the three directions, after what the block makes of it.
        [TestCase("Repeat/Clamp/Repeat", "{'WrapMode': 'Repeat'}", "Repeat/Repeat/Repeat", "Texture.WrapModeV Clamp > Repeat")]
        [TestCase("Repeat/Repeat/Repeat", "{'WrapMode': 'Clamp'}", "Clamp/Clamp/Clamp",
            "Texture.WrapMode Repeat > Clamp, Texture.WrapModeV Repeat > Clamp, Texture.WrapModeW Repeat > Clamp")]
        [TestCase("Repeat/Repeat/Repeat", "{'WrapModeV': 'Clamp', 'WrapMode': 'Repeat'}", "Repeat/Clamp/Repeat", "Texture.WrapModeV Repeat > Clamp")]
        [TestCase("Repeat/Repeat/Repeat", "{'WrapModeW': 'mirror', 'wrapmodev': 'Clamp', 'wrapmode': 'Repeat'}", "Repeat/Clamp/Mirror",
            "Texture.WrapModeV Repeat > Clamp, Texture.WrapModeW Repeat > Mirror")]
        [TestCase("Clamp/Repeat/Clamp", "{'WrapModeV': 'Clamp'}", "Clamp/Clamp/Clamp", "Texture.WrapModeV Repeat > Clamp")]
        public void EachDirectionIsSetAndPlanned(string before, string block, string after, string plan)
        {
            var modes = before.Split('/').Select(m => (TextureWrapMode)System.Enum.Parse(typeof(TextureWrapMode), m)).ToArray();
            NewFence(modes[0], modes[1], modes[2]);
            string spec = Texture(block);
            Assert.AreEqual(plan, Planned(Ok("EditImporter", spec)));
            Assert.AreEqual(before, Wrap(), "the dry run wrote");
            Ok("EditImporter", spec + " -apply");
            Assert.AreEqual(after, Wrap());
        }

        // Marks from an old .meta file. Unity moves such settings and clears the mark as soon as somebody reads them.
        static readonly string[] Migrated = { "m_MaxTextureSizeSet", "m_CompressionQualitySet", "m_TextureFormatSet" };

        // Every value of the importer in turn gets another one, then the summary is written back in both orders.
        // What one key of the summary cannot say would come back changed.
        [Test]
        public void ASummaryFedBackChangesNoSetting([Values(TextureImporterType.Default, TextureImporterType.Sprite, TextureImporterType.NormalMap)] TextureImporterType type)
        {
            WritePng(Fence);
            TextureImporter importer = Importer;
            importer.textureType = type;
            importer.SetPlatformTextureSettings(new TextureImporterPlatformSettings { name = "Android", overridden = true, maxTextureSize = 512 });
            importer.SaveAndReimport();
            importer = Importer;
            var problems = new List<string>();
            int tried = 0;
            foreach (string path in Numbers(importer).Where(p => p != "m_TextureType" && !Migrated.Contains(p)))
            {
                foreach (int step in new[] { 1, -1 })
                {
                    var clean = new AssetSnapshot(importer);
                    using (var so = new SerializedObject(importer))
                    {
                        SerializedProperty p = so.FindProperty(path);
                        if (p.propertyType == SerializedPropertyType.Boolean)
                        {
                            p.boolValue = !p.boolValue;
                        }
                        else if (p.propertyType == SerializedPropertyType.Float)
                        {
                            p.floatValue += step * 0.25f;
                        }
                        else
                        {
                            // A size is a power of two.
                            p.intValue = p.name.EndsWith("MaxTextureSize", System.StringComparison.Ordinal)
                                ? step > 0 ? p.intValue * 2 : p.intValue / 2 : p.intValue + step;
                        }
                        // No values Unity has. Unity 6 corrects the last two by itself, 2022.3 does not.
                        if ((path == "m_AlphaIsTransparency" && (p.intValue < 0 || p.intValue > 1)) || (path == "m_TextureShape" && p.intValue == 0)
                            || (path == "m_NPOTScale" && p.intValue < 0) || (p.name == "m_TextureFormat" && p.intValue == 0))
                        {
                            clean.Dispose();
                            continue;
                        }
                        so.ApplyModifiedPropertiesWithoutUndo();
                    }
                    string before = EditorJsonUtility.ToJson(importer);
                    JObject summary = ImporterExportCommand.TextureSummary(importer);
                    foreach (JObject block in new[] { summary, new JObject(summary.Properties().Reverse()) })
                    {
                        var errors = new List<string>();
                        using (new AssetSnapshot(importer))
                        {
                            EditImporterCommand.ApplyTexture(importer, block, errors);
                            if (errors.Count > 0 || EditorJsonUtility.ToJson(importer) != before)
                            {
                                problems.Add(path + " " + step + ": " + string.Join(", ", errors.ToArray()) + Difference(before, EditorJsonUtility.ToJson(importer)));
                            }
                        }
                        if (EditorJsonUtility.ToJson(importer) != before)
                        {
                            problems.Add(path + " " + step + " not put back: " + Difference(before, EditorJsonUtility.ToJson(importer)));
                        }
                    }
                    clean.Dispose();
                    tried++;
                }
            }
            EditorUtility.ClearDirty(importer);
            Assert.Greater(tried, 60);
            Assert.IsEmpty(problems, string.Join("\n", problems.ToArray()));
        }

        // Clips lists what is set by hand. A model on Unity's own clips is animated all the same.
        [Test]
        public void AModelOnDefaultClipsListsThem()
        {
            string model = FrozenFormatTests.NewModel(true);
            var summary = (JObject)Export("ImporterExport", model)["Summary"];
            Assert.IsEmpty(summary["Clips"]);
            var clips = (JArray)summary["DefaultClips"];
            Assert.IsNotNull(clips, "the model has clips and the summary shows none");
            var byHand = (JArray)Export("ImporterExport", FrozenFormatTests.NewModel())["Summary"]["Clips"];
            Assert.AreEqual(1, byHand.Count);
            Assert.AreEqual(byHand.ToString(), clips.ToString());
            Assert.IsNull(Export("ImporterExport", model)["Summary"]["DefaultClips"], "listed twice");

            FrozenFormatTests.NewModel(true);
            var importer = (ModelImporter)AssetImporter.GetAtPath(model);
            importer.importAnimation = false;
            importer.SaveAndReimport();
            Assert.IsNull(Export("ImporterExport", model)["Summary"]["DefaultClips"], "the model imports no clips");
        }

        static List<string> Numbers(Object o)
        {
            var paths = new List<string>();
            using (var so = new SerializedObject(o))
            {
                SerializedProperty p = so.GetIterator();
                bool enter = true;
                while (p.Next(enter))
                {
                    enter = p.propertyType == SerializedPropertyType.Generic;
                    bool number = p.propertyType == SerializedPropertyType.Boolean || p.propertyType == SerializedPropertyType.Integer
                        || p.propertyType == SerializedPropertyType.Enum || p.propertyType == SerializedPropertyType.Float;
                    if (number && !PropertyIO.Skip.Contains(p.name))
                    {
                        paths.Add(p.propertyPath);
                    }
                }
            }
            return paths;
        }

        static string Difference(string a, string b)
        {
            int at = 0;
            while (at < a.Length && at < b.Length && a[at] == b[at])
            {
                at++;
            }
            int from = System.Math.Max(0, at - 40);
            return at == a.Length && at == b.Length ? string.Empty
                : " " + a.Substring(from, System.Math.Min(70, a.Length - from)) + " > " + b.Substring(from, System.Math.Min(70, b.Length - from));
        }
    }
}
