using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace DotAsset
{
    // Import settings from the .meta file, read through the importer: textures, models, audio, anything with one.
    // Textures, audio and models also get a Summary block with the settings agents ask about most, in EditImporter's terms.
    // A model's summary also says how big it is and lists its meshes: vertices, triangles, submeshes, blend shapes, bones, size.
    // Usage: dotasset.py ImporterExport Assets/Art/Textures[,Assets/Art/Hero.fbx] [--args "-full"]
    // Documentation~/Export.md
    public sealed class ImporterExportCommand : DotAssetCommand
    {
        public override string Summary
        {
            get { return "Importer settings of textures, models, audio and other source assets"; }
        }

        public override ExitCode Execute(RunContext ctx)
        {
            return ExportHelper.Run(ctx, AssetScan.HasSourceImporter, path =>
            {
                AssetImporter importer = AssetImporter.GetAtPath(path);
                if (importer == null)
                {
                    ctx.Log.Error(path + " has no importer");
                    return false;
                }
                JObject json = ExportHelper.Header(ctx, path);
                json["Importer"] = TypeResolver.DisplayName(importer.GetType());
                var texture = importer as TextureImporter;
                if (texture != null)
                {
                    json["Summary"] = TextureSummary(texture);
                }
                var audio = importer as AudioImporter;
                if (audio != null)
                {
                    json["Summary"] = AudioSummary(audio);
                }
                var model = importer as ModelImporter;
                if (model != null)
                {
                    JObject summary = ModelSummary(model);
                    var main = AssetDatabase.LoadMainAssetAtPath(path) as GameObject;
                    JObject bounds = main != null ? ObjectBounds.Of(main) : null;
                    if (bounds != null)
                    {
                        summary["Bounds"] = bounds;
                    }
                    json["Summary"] = summary;
                }
                json["Properties"] = PropertyIO.Read(importer, ReadOptions.FromArgs(ctx.Args, RefScope.None));
                ExportHelper.Save(ctx, path, json);
                return true;
            });
        }

        // Keys match EditImporter's "Audio" block.
        public static JObject AudioSummary(AudioImporter a)
        {
            var summary = new JObject
            {
                ["ForceToMono"] = a.forceToMono,
                // The inspector's Normalize has no property.
                ["Normalize"] = new SerializedObject(a).FindProperty("m_Normalize").boolValue,
                ["LoadInBackground"] = a.loadInBackground,
                ["Ambisonic"] = a.ambisonic,
            };
            summary.Merge(SampleSummary(a.defaultSampleSettings));
            var platforms = new JObject();
            // "Nintendo Switch" is another name of "Switch".
            foreach (string platform in AudioBlock.Platforms.Where(n => n != "Nintendo Switch"))
            {
                if (a.ContainsSampleSettingsOverride(platform))
                {
                    platforms[platform] = SampleSummary(a.GetOverrideSampleSettings(platform));
                }
            }
            if (platforms.Count > 0)
            {
                summary["Platforms"] = platforms;
            }
            return summary;
        }

        // SampleRate counts only with OverrideSampleRate, a spec that gives it otherwise is refused.
        internal static JObject SampleSummary(AudioImporterSampleSettings s)
        {
            var summary = new JObject
            {
                ["LoadType"] = s.loadType.ToString(),
                ["Preload"] = s.preloadAudioData,
                ["Compression"] = s.compressionFormat.ToString(),
                ["Quality"] = Json.F(s.quality),
                ["SampleRateSetting"] = s.sampleRateSetting.ToString(),
            };
            if (s.sampleRateSetting == AudioSampleRateSetting.OverrideSampleRate)
            {
                summary["SampleRate"] = (long)s.sampleRateOverride;
            }
            return summary;
        }

        // Keys match EditImporter's "Texture" block, so a summary edits and feeds back as is.
        public static JObject TextureSummary(TextureImporter t)
        {
            int width, height;
            t.GetSourceTextureWidthAndHeight(out width, out height);
            var summary = new JObject
            {
                ["SourceSize"] = new JArray(width, height),
                ["TextureType"] = t.textureType.ToString(),
                ["TextureShape"] = t.textureShape.ToString(),
                ["sRGB"] = t.sRGBTexture,
                ["AlphaSource"] = t.alphaSource.ToString(),
                ["AlphaIsTransparency"] = t.alphaIsTransparency,
                ["ReadWrite"] = t.isReadable,
                ["Mipmaps"] = t.mipmapEnabled,
                ["MaxSize"] = t.maxTextureSize,
                ["Compression"] = t.textureCompression.ToString(),
                ["CrunchedCompression"] = t.crunchedCompression,
                ["CompressionQuality"] = t.compressionQuality,
                ["NPOTScale"] = t.npotScale.ToString(),
                ["FilterMode"] = t.filterMode.ToString(),
                ["WrapMode"] = t.wrapMode.ToString(),
                ["AnisoLevel"] = t.anisoLevel,
            };
            // WrapMode is the first direction and sets all of them, so the others are named when they differ.
            if (t.wrapModeV != t.wrapModeU)
            {
                summary["WrapModeV"] = t.wrapModeV.ToString();
            }
            if (t.wrapModeW != t.wrapModeU)
            {
                summary["WrapModeW"] = t.wrapModeW.ToString();
            }
            if (t.textureType == TextureImporterType.Sprite)
            {
                summary["SpriteMode"] = t.spriteImportMode.ToString();
                summary["PixelsPerUnit"] = Json.F(t.spritePixelsPerUnit);
                if (t.spriteImportMode == SpriteImportMode.Multiple)
                {
                    summary["Sprites"] = SpriteSheet.Read(t);
                }
            }
            var platforms = new JObject();
            foreach (string platform in new[] { "Standalone", "Android", "iPhone", "WebGL", "PS4", "PS5", "XboxOne", "GameCoreXboxSeries", "Switch", "Server" })
            {
                TextureImporterPlatformSettings ps = t.GetPlatformTextureSettings(platform);
                if (ps != null && ps.overridden)
                {
                    platforms[platform] = new JObject
                    {
                        ["MaxSize"] = ps.maxTextureSize,
                        ["Format"] = ps.format.ToString(),
                        ["Compression"] = ps.textureCompression.ToString(),
                        ["CompressionQuality"] = ps.compressionQuality,
                        ["CrunchedCompression"] = ps.crunchedCompression,
                    };
                }
            }
            if (platforms.Count > 0)
            {
                summary["Platforms"] = platforms;
            }
            return summary;
        }

        static JObject ModelSummary(ModelImporter m)
        {
            var summary = new JObject
            {
                ["GlobalScale"] = Json.F(m.globalScale),
                ["UseFileScale"] = m.useFileScale,
                ["ImportAnimation"] = m.importAnimation,
                ["AnimationType"] = m.animationType.ToString(),
                ["ImportBlendShapes"] = m.importBlendShapes,
                ["ImportCameras"] = m.importCameras,
                ["ImportLights"] = m.importLights,
                ["MeshCompression"] = m.meshCompression.ToString(),
                ["ReadWrite"] = m.isReadable,
                ["OptimizeMeshes"] = m.optimizeMeshPolygons && m.optimizeMeshVertices,
                ["GenerateColliders"] = m.addCollider,
                ["Normals"] = m.importNormals.ToString(),
                ["Tangents"] = m.importTangents.ToString(),
                ["MaterialImportMode"] = m.materialImportMode.ToString(),
                ["Clips"] = ClipList(m.clipAnimations),
                ["Meshes"] = new JArray(AssetDatabase.LoadAllAssetsAtPath(m.assetPath).OfType<Mesh>()
                    .OrderBy(mesh => mesh.name, System.StringComparer.Ordinal).Select(mesh => (JToken)MeshSummary(mesh)).ToArray()),
            };
            // Clips are the ones set by hand. Without any, Unity makes one of each take in the file.
            if (m.clipAnimations.Length == 0 && m.importAnimation && m.animationType != ModelImporterAnimationType.None && m.defaultClipAnimations.Length > 0)
            {
                summary["DefaultClips"] = ClipList(m.defaultClipAnimations);
            }
            return summary;
        }

        static JArray ClipList(ModelImporterClipAnimation[] clips)
        {
            return new JArray(clips.Select(c => (JToken)new JObject
            {
                ["Name"] = c.name,
                ["Take"] = c.takeName,
                ["FirstFrame"] = Json.F(c.firstFrame),
                ["LastFrame"] = Json.F(c.lastFrame),
                ["Loop"] = c.loopTime,
            }).ToArray());
        }

        // Bones are the bind poses a skinned mesh carries.
        static JObject MeshSummary(Mesh mesh)
        {
            return new JObject
            {
                ["Name"] = mesh.name,
                ["Vertices"] = mesh.vertexCount,
                ["Triangles"] = Triangles(mesh),
                ["SubMeshes"] = mesh.subMeshCount,
                ["BlendShapes"] = mesh.blendShapeCount,
                ["Bones"] = mesh.bindposes.Length,
                // The mesh's own box, before the scale of the object that holds it.
                ["Bounds"] = ObjectBounds.Of(mesh.bounds),
            };
        }

        // From the index counts, so it needs no Read/Write. A quad counts as two triangles, lines and points as none.
        public static long Triangles(Mesh mesh)
        {
            long count = 0;
            for (int i = 0; i < mesh.subMeshCount; i++)
            {
                MeshTopology topology = mesh.GetTopology(i);
                if (topology == MeshTopology.Triangles)
                {
                    count += mesh.GetIndexCount(i) / 3;
                }
                else if (topology == MeshTopology.Quads)
                {
                    count += mesh.GetIndexCount(i) / 4 * 2;
                }
            }
            return count;
        }
    }
}
