using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.TextCore.LowLevel;
using Object = UnityEngine.Object;

namespace DotAsset
{
    // Makes the font asset of a FontAsset entry through TextMeshPro's public API: a dynamic font asset, filled, then
    // made static. FontAssetEntry finds this class by name, it exists only where TextMeshPro is installed.
    internal sealed class FontAssetMaker : IFontAssetMaker
    {
        // The shader TextMeshPro's Font Asset Creator gives a material, and the one CreateFontAsset starts with.
        const string CreatorShader = "TextMeshPro/Distance Field";
        const string FirstShader = "TextMeshPro/Mobile/Distance Field";
        // "Custom Characters" in the Font Asset Creator, so its window opens with the same settings.
        const int CustomCharacters = 7;

        // Asked first: without its settings TextMeshPro opens an import window, and it throws without its shaders.
        public string NotReady()
        {
            return Resources.Load<TMP_Settings>("TMP Settings") != null && Shader.Find(CreatorShader) != null && Shader.Find(FirstShader) != null
                ? null
                : "a FontAsset needs TextMeshPro's own assets, and the project does not have them. "
                    + "Import them once with Window > TextMeshPro > Import TMP Essential Resources";
        }

        public FontAssetResult Make(FontAssetRequest request, out string error)
        {
            var fallbacks = new List<TMP_FontAsset>();
            foreach (string path in request.Fallbacks)
            {
                var fallback = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(path);
                if (fallback == null)
                {
                    error = "Fallbacks: no TextMeshPro font asset at " + path;
                    return null;
                }
                fallbacks.Add(fallback);
            }
            List<uint> letters = InFont(request);
            if (letters == null)
            {
                error = "Font: TextMeshPro cannot read " + request.FontPath;
                return null;
            }
            if (letters.Count == 0)
            {
                error = "Font: " + request.FontPath + " has none of the characters";
                return null;
            }

            int size = request.PointSize > 0 ? request.PointSize : LargestSize(request, letters);
            int left = letters.Count;
            TMP_FontAsset font = size > 0 ? Fill(request, letters, size, true, out left) : null;
            if (font == null || left > 0)
            {
                Destroy(font);
                string sheet = " on one sheet of " + request.AtlasSize + " x " + request.AtlasSize + " with padding " + request.Padding;
                error = request.PointSize > 0
                    ? "PointSize " + size + ": " + left + " of " + letters.Count + " characters do not fit" + sheet + ". Leave PointSize out for the largest size that fits"
                    : "the " + letters.Count + " characters do not fit" + sheet + " at any size";
                return null;
            }

            font.name = request.Name;
            font.atlasPopulationMode = AtlasPopulationMode.Static;
            font.fallbackFontAssetTable = fallbacks;
            font.creationSettings = Settings(request, size);
            Texture2D atlas = font.atlasTextures[0];
            atlas.name = request.Name + " Atlas";
            font.material.name = request.Name + " Material";
            font.material.shader = Shader.Find(CreatorShader);
            // A static atlas is only drawn, a readable one would stay in memory twice. The pixels are saved all the same.
            var so = new SerializedObject(atlas);
            so.FindProperty("m_IsReadable").boolValue = false;
            so.ApplyModifiedPropertiesWithoutUndo();
            error = null;
            return new FontAssetResult
            {
                Objects = new Object[] { font, atlas, font.material },
                PointSize = size,
                Letters = letters.Count,
                Missing = request.Characters.Where(c => !font.characterLookupTable.ContainsKey(c) && Visible(c)).ToList(),
            };
        }

        // The characters the font has a glyph for, null when the font cannot be read.
        static List<uint> InFont(FontAssetRequest request)
        {
            FontEngine.InitializeFontEngine();
            if (FontEngine.LoadFontFace(request.Font, 90) != FontEngineError.Success)
            {
                return null;
            }
            uint glyph;
            return request.Characters.Where(c => FontEngine.TryGetGlyphIndex(c, out glyph) && glyph != 0).ToList();
        }

        // 0 when nothing fits. The upper end is the Font Asset Creator's.
        static int LargestSize(FontAssetRequest request, List<uint> letters)
        {
            int fits = 0;
            int tooLarge = (int)Mathf.Sqrt((float)request.AtlasSize * request.AtlasSize / letters.Count) * 3 + 1;
            while (tooLarge - fits > 1)
            {
                int size = (fits + tooLarge) / 2;
                int left;
                TMP_FontAsset tried = Fill(request, letters, size, false, out left);
                bool all = tried != null && left == 0;
                Destroy(tried);
                if (all)
                {
                    fits = size;
                }
                else
                {
                    tooLarge = size;
                }
            }
            return fits;
        }

        // A dynamic font asset with one atlas that holds the characters. left counts those that found no room.
        static TMP_FontAsset Fill(FontAssetRequest request, List<uint> letters, int size, bool kerning, out int left)
        {
            left = letters.Count;
            TMP_FontAsset font = TMP_FontAsset.CreateFontAsset(request.Font, size, request.Padding, GlyphRenderMode.SDFAA,
                request.AtlasSize, request.AtlasSize, AtlasPopulationMode.Dynamic, false);
            if (font == null)
            {
                return null;
            }
            // Unity 6 reads the numbers as UTF-16 and cuts an emoji to 16 bits. TextMeshPro 3 reads them as whole
            // characters, so what it did not find the first time is asked for again that way.
            font.TryAddCharacters(Text(request).Select(c => (uint)c).ToArray(), kerning);
            uint[] whole = letters.Where(c => c > 0xFFFF && !font.characterLookupTable.ContainsKey(c)).ToArray();
            if (whole.Length > 0)
            {
                font.TryAddCharacters(whole, kerning);
            }
            left = letters.Count(c => !font.characterLookupTable.ContainsKey(c));
            return font;
        }

        static FontAssetCreationSettings Settings(FontAssetRequest request, int size)
        {
            return new FontAssetCreationSettings
            {
                sourceFontFileGUID = AssetDatabase.AssetPathToGUID(request.FontPath),
                pointSizeSamplingMode = request.PointSize > 0 ? 1 : 0,
                pointSize = size,
                padding = request.Padding,
                atlasWidth = request.AtlasSize,
                atlasHeight = request.AtlasSize,
                characterSetSelectionMode = CustomCharacters,
                characterSequence = Text(request),
                renderMode = (int)GlyphRenderMode.SDFAA,
                includeFontFeatures = true,
            };
        }

        static string Text(FontAssetRequest request)
        {
            return string.Concat(request.Characters.Where(c => c < 0xD800 || c > 0xDFFF).Select(c => char.ConvertFromUtf32((int)c)));
        }

        static bool Visible(uint c)
        {
            if (c >= 0xD800 && c <= 0xDFFF)
            {
                return true;
            }
            switch (CharUnicodeInfo.GetUnicodeCategory(char.ConvertFromUtf32((int)c), 0))
            {
                case UnicodeCategory.Control:
                case UnicodeCategory.Format:
                case UnicodeCategory.SpaceSeparator:
                case UnicodeCategory.LineSeparator:
                case UnicodeCategory.ParagraphSeparator:
                    return false;
                default:
                    return true;
            }
        }

        // From Unity 6 on a font asset takes its atlas and material along, on 2022.3 it does not.
        static void Destroy(TMP_FontAsset font)
        {
            if (font == null)
            {
                return;
            }
            var parts = new List<Object>(font.atlasTextures) { font.material };
            Object.DestroyImmediate(font);
            foreach (Object part in parts.Where(p => p != null))
            {
                Object.DestroyImmediate(part);
            }
        }
    }
}
