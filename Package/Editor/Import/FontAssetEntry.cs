using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DotAsset
{
    // What a FontAsset entry asks for.
    internal sealed class FontAssetRequest
    {
        public Font Font;
        public string FontPath;
        // The assets are named after it, as TextMeshPro's Font Asset Creator does.
        public string Name;
        // Each character once, in the spec's order, without control characters.
        public uint[] Characters;
        public int AtlasSize;
        public int Padding;
        // 0 for the largest size that fits.
        public int PointSize;
        public List<string> Fallbacks;
    }

    internal sealed class FontAssetResult
    {
        // The font asset, its atlas and its material, not on disk yet.
        public Object[] Objects;
        public int PointSize;
        public int Letters;
        // Characters the font does not have, spaces and other invisible ones left out.
        public List<uint> Missing;
    }

    // What a font asset is made of, for -rebuild.
    internal sealed class FontAssetParts
    {
        public Texture2D Atlas;
        public Material Material;
        public bool Dynamic;
        public uint[] Characters;
    }

    // The part that calls TextMeshPro, in Editor/TextMeshPro. That assembly compiles only where TextMeshPro is installed.
    internal interface IFontAssetMaker
    {
        // Why the project cannot make font assets, or null.
        string NotReady();

        // Null with the reason when it failed, and then nothing is left in memory.
        FontAssetResult Make(FontAssetRequest request, out string error);

        // Null when asset is no font asset.
        FontAssetParts Parts(Object asset);

        // What was set on old by hand and is not on made, by name. The material is not looked at.
        List<string> HandChanges(Object old, Object made);

        // After the file at path was replaced: the font asset in memory reads its tables again.
        void Refresh(string path);
    }

    // The FontAsset kind of CreateAsset: a static TextMeshPro font asset with one atlas, made from a TTF or OTF.
    internal static class FontAssetEntry
    {
        const string Maker = "DotAsset.FontAssetMaker, DotAsset.Editor.TextMeshPro";
#if UNITY_2023_2_OR_NEWER
        const string NeededPackage = "com.unity.ugui 2.0 or newer";
#else
        const string NeededPackage = "com.unity.textmeshpro";
#endif
        const int DefaultAtlasSize = 1024;
        const int DefaultPadding = 9;
        const int MaxPadding = 64;
        const int MaxPointSize = 8192;
        const int MostNamed = 50;

        // The sizes TextMeshPro's Font Asset Creator offers.
        static readonly int[] AtlasSizes = { 8, 16, 32, 64, 128, 256, 512, 1024, 2048, 4096, 8192 };

        // En and em dash, curly quotes, low quotes, bullet, ellipsis, euro.
        const string Marks = "\u2013\u2014\u2018\u2019\u201A\u201C\u201D\u201E\u2022\u2026\u20AC";

        // Checked before anything of the spec is created. Null when the entry can run.
        public static string Validate(JToken entry, string label)
        {
            JToken font = Json.Get(entry, "Font");
            if (font == null || font.Type != JTokenType.String)
            {
                return label + " Font: needs the path of a .ttf or .otf file";
            }
            JToken characters = Json.Get(entry, "Characters");
            if (Json.Has(entry, "Characters") && (characters.Type != JTokenType.String || CodePoints((string)characters).Length == 0))
            {
                return label + " Characters: needs a text with the characters to put in";
            }
            try
            {
                int atlas = Json.Int(entry, "AtlasSize", DefaultAtlasSize);
                if (Array.IndexOf(AtlasSizes, atlas) < 0)
                {
                    return label + " AtlasSize: " + atlas + " is not one of " + string.Join(", ", AtlasSizes);
                }
                int padding = Json.Int(entry, "Padding", DefaultPadding);
                if (padding < 0 || padding > MaxPadding)
                {
                    return label + " Padding: " + padding + " is not 0 to " + MaxPadding;
                }
                int size = Json.Int(entry, "PointSize", 0);
                if (size < 0 || size > MaxPointSize)
                {
                    return label + " PointSize: " + size + " is not 0 (the largest that fits) to " + MaxPointSize;
                }
                JArray fallbacks = Json.Arr(entry, "Fallbacks");
                if (fallbacks != null && fallbacks.Any(f => f.Type != JTokenType.String))
                {
                    return label + " Fallbacks: needs paths of font assets";
                }
            }
            catch (SpecValueException e)
            {
                return label + " " + e.Message;
            }
            IFontAssetMaker maker = FindMaker();
            string notReady = maker == null
                ? "a FontAsset needs TextMeshPro, and the package " + NeededPackage + " is not installed"
                : maker.NotReady();
            return notReady == null ? null : label + ": " + notReady;
        }

        static IFontAssetMaker FindMaker()
        {
            Type type = Type.GetType(Maker);
            return type == null ? null : (IFontAssetMaker)Activator.CreateInstance(type);
        }

        // again: something is at path, and a font asset there is built again from the entry, see FontAssetRebuild.
        // changed is false when that made no difference.
        public static bool Create(RunContext ctx, JToken entry, string path, bool again, out bool changed, out string error)
        {
            changed = true;
            if (!path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase))
            {
                error = "a font asset path ends in .asset";
                return false;
            }
            IFontAssetMaker maker = FindMaker();
            error = again ? FontAssetRebuild.Refused(ctx, maker, path) : null;
            if (error != null)
            {
                return false;
            }
            string fontPath = DotAssetPaths.Normalize(Json.Str(entry, "Font"));
            var font = AssetDatabase.LoadAssetAtPath<Font>(fontPath);
            if (font == null)
            {
                error = "Font: no font at " + fontPath;
                return false;
            }
            var importer = AssetImporter.GetAtPath(fontPath) as TrueTypeFontImporter;
            if (importer != null && !importer.includeFontData)
            {
                error = "Font: " + fontPath + " is imported without its font data. Turn on Include Font Data in its import settings";
                return false;
            }
            JArray fallbacks = Json.Arr(entry, "Fallbacks");
            List<string> others = fallbacks == null ? new List<string>() : fallbacks.Select(f => DotAssetPaths.Normalize((string)f)).ToList();
            if (others.Contains(path, StringComparer.OrdinalIgnoreCase) && again)
            {
                error = "Fallbacks: a font asset cannot be its own fallback";
                return false;
            }
            FontAssetResult made = maker.Make(new FontAssetRequest
            {
                Font = font,
                FontPath = fontPath,
                Name = Path.GetFileNameWithoutExtension(path),
                Characters = CodePoints(Json.Str(entry, "Characters") ?? DefaultCharacters()),
                AtlasSize = Json.Int(entry, "AtlasSize", DefaultAtlasSize),
                Padding = Json.Int(entry, "Padding", DefaultPadding),
                PointSize = Json.Int(entry, "PointSize", 0),
                Fallbacks = others,
            }, out error);
            if (made == null)
            {
                return false;
            }
            string counts = null;
            try
            {
                if (again)
                {
                    if (!FontAssetRebuild.Save(ctx, maker, made, path, out changed, out counts, out error))
                    {
                        return false;
                    }
                }
                else
                {
                    if (!CreateAssetCommand.ParentFolder(path, out error) || !ctx.ReadyToSave(out error) || !RunContext.TryKeep(path, out error))
                    {
                        return false;
                    }
                    if (!Write(ctx, made, path, out error))
                    {
                        return false;
                    }
                }
            }
            finally
            {
                foreach (Object o in made.Objects)
                {
                    if (o != null && !EditorUtility.IsPersistent(o))
                    {
                        Object.DestroyImmediate(o);
                    }
                }
            }
            if (changed)
            {
                ctx.Log.Info(path + ": " + made.Letters + " characters at point size " + made.PointSize + (counts == null ? "" : ", " + counts));
            }
            if (made.Missing.Count > 0)
            {
                ctx.Log.Warn(path + ": " + fontPath + " does not have " + string.Join(", ", made.Missing.Take(MostNamed).Select(Named))
                    + (made.Missing.Count > MostNamed ? " and " + (made.Missing.Count - MostNamed) + " more" : ""));
            }
            return true;
        }

        // The font asset as a new file, its atlas and material inside it.
        internal static bool Write(RunContext ctx, FontAssetResult made, string path, out string error)
        {
            AssetDatabase.CreateAsset(made.Objects[0], path);
            foreach (Object part in made.Objects.Skip(1))
            {
                AssetDatabase.AddObjectToAsset(part, made.Objects[0]);
            }
            // The file written by CreateAsset does not name the parts yet.
            EditorUtility.SetDirty(made.Objects[0]);
            return CreateAssetCommand.SaveNew(ctx, made.Objects[0], path, out error);
        }

        static string Named(uint c)
        {
            // Half a surrogate pair has no text form.
            return (c >= 0xD800 && c <= 0xDFFF ? "" : char.ConvertFromUtf32((int)c) + " ") + "(U+" + c.ToString("X4") + ")";
        }

        // Printable ASCII, Latin-1 and the marks a typographer adds.
        static string DefaultCharacters()
        {
            return new string(Enumerable.Range(0x20, 0x5F).Concat(Enumerable.Range(0xA0, 0x60)).Select(c => (char)c).ToArray()) + Marks;
        }

        static uint[] CodePoints(string text)
        {
            var found = new List<uint>();
            for (int i = 0; i < text.Length; i++)
            {
                if (char.IsControl(text[i]))
                {
                    continue;
                }
                if (i + 1 < text.Length && char.IsSurrogatePair(text[i], text[i + 1]))
                {
                    found.Add((uint)char.ConvertToUtf32(text[i], text[i + 1]));
                    i++;
                    continue;
                }
                found.Add(text[i]);
            }
            return found.Distinct().ToArray();
        }
    }
}
