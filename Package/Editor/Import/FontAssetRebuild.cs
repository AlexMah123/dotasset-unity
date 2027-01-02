using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace DotAsset
{
    // CreateAsset -rebuild for a FontAsset: the font asset built from the spec replaces the one at the path. The font
    // asset, its atlas and its material keep their local IDs, so texts, presets and fallback lists still find them. The
    // new one is saved aside first and its text gets the old IDs before it replaces the file.
    internal static class FontAssetRebuild
    {
        // TextMeshPro works these out and writes them into the material whenever a text draws with it.
        static readonly string[] Ratios = { "_ScaleRatioA", "_ScaleRatioB", "_ScaleRatioC" };
        // Set by the spec or worked out: a changed value is no work by hand.
        static readonly string[] FromSpec = Ratios.Concat(new[] { "_MainTex", "_TextureWidth", "_TextureHeight", "_GradientScale" }).ToArray();
        // What a preset material holds of the atlas it draws from.
        static readonly string[] OfAtlas = { "_GradientScale", "_TextureWidth", "_TextureHeight" };

        // Why the asset at path cannot be built again, or null. Asked before anything is built.
        public static string Refused(RunContext ctx, IFontAssetMaker maker, string path)
        {
            ForgetDrawnRatios(path);
            string refused = WriteTarget.Refused(ctx, path, true);
            if (refused != null)
            {
                return refused;
            }
            FontAssetParts old = maker.Parts(AssetDatabase.LoadMainAssetAtPath(path));
            if (old == null)
            {
                return path + " is not a TextMeshPro font asset";
            }
            return old.Dynamic
                ? path + " is a dynamic font asset, -rebuild would make it static and texts could no longer add characters to it. "
                    + "If that is what you want, set its Atlas Population Mode to Static first (EditAsset, m_AtlasPopulationMode 0)"
                : null;
        }

        // A text that drew with the font leaves its material marked as changed, with nothing but new ratios in it. That is
        // no unsaved work, so the mark is taken off when the material holds the same as the file otherwise.
        static void ForgetDrawnRatios(string path)
        {
            // Not loaded just to be checked: what is not loaded holds no changes.
            if (!AssetDatabase.IsMainAssetAtPathLoaded(path))
            {
                return;
            }
            Material[] marked = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Material>().Where(m => EditorUtility.IsDirty(m)).ToArray();
            if (marked.Length == 0)
            {
                return;
            }
            Object[] saved = InternalEditorUtility.LoadSerializedFileAndForget(DotAssetPaths.Absolute(path));
            try
            {
                foreach (Material material in marked)
                {
                    Material disk = saved.OfType<Material>().FirstOrDefault(m => m.name == material.name);
                    if (disk != null && disk.shader == material.shader && disk.renderQueue == material.renderQueue && Changes(disk, material, Ratios).Count == 0)
                    {
                        EditorUtility.ClearDirty(material);
                    }
                }
            }
            finally
            {
                foreach (Object o in saved)
                {
                    // Destroying the font asset takes its atlas and material along.
                    if (o != null)
                    {
                        Object.DestroyImmediate(o);
                    }
                }
            }
        }

        // Writes made, built from the spec, over the font asset at path. changed is false when the file holds the same
        // already. counts says how the characters differ.
        public static bool Save(RunContext ctx, IFontAssetMaker maker, FontAssetResult made, string path, out bool changed, out string counts, out string error)
        {
            changed = false;
            counts = null;
            Object asset = AssetDatabase.LoadMainAssetAtPath(path);
            // As the disk spells it.
            path = AssetDatabase.GetAssetPath(asset);
            string guid = AssetDatabase.AssetPathToGUID(path);
            // Everything of the old and the new one is read now: the new one is gone after it is saved aside, the old one
            // is loaded anew after the file is replaced.
            FontAssetParts old = maker.Parts(asset);
            FontAssetParts built = maker.Parts(made.Objects[0]);
            Object[] held = AssetDatabase.LoadAllAssetsAtPath(path).Where(o => o != null).ToArray();
            Texture2D atlas = Own(held, old.Atlas);
            Material material = Own(held, old.Material);
            List<string> lost = maker.HandChanges(asset, made.Objects[0]).Concat(Changes(material, built.Material, FromSpec)).ToList();
            List<string> gone = held.Where(o => o != asset && o != atlas && o != material).Select(o => o.name + " (" + o.GetType().Name + ")").ToList();
            List<string> stale = StalePresets(guid, atlas, material, built.Material);
            counts = built.Characters.Except(old.Characters).Count() + " added, " + old.Characters.Except(built.Characters).Count() + " gone";
            long[] oldIds = { LocalId(asset), LocalId(atlas), LocalId(material) };

            string text = null;
            var ids = new Dictionary<long, long>();
            bool saved = RebuildFile.Aside(Path.GetFileName(path), "font asset", aside =>
            {
                string failed;
                if (!FontAssetEntry.Write(ctx, made, aside, out failed))
                {
                    return failed;
                }
                // The font asset, the atlas, the material, as oldIds has them.
                for (int i = 0; i < oldIds.Length; i++)
                {
                    long id = LocalId(made.Objects[i]);
                    if (id == 0)
                    {
                        return "Unity refused to save the new font asset";
                    }
                    if (oldIds[i] != 0)
                    {
                        ids[id] = oldIds[i];
                    }
                }
                text = File.ReadAllText(DotAssetPaths.Absolute(aside)).Replace("\r\n", "\n");
                return null;
            }, out error);
            if (!saved || !ctx.ReadyToSave(out error))
            {
                return false;
            }
            // A link inside the file has no guid.
            text = Sorted(Regex.Replace(text, @"(?<=^--- !u!\d+ &)-?\d+|(?<=\{fileID:\s*)-?\d+(?=\})", m =>
            {
                long id;
                long kept;
                return long.TryParse(m.Value, out id) && ids.TryGetValue(id, out kept) ? kept.ToString() : m.Value;
            }, RegexOptions.Multiline));
            if (Regex.Matches(text, @"^--- !u!\d+ &(-?\d+)", RegexOptions.Multiline).Cast<Match>().GroupBy(m => m.Groups[1].Value).Any(g => g.Count() > 1))
            {
                error = "two objects would get the same local ID";
                return false;
            }
            string unratioed = WithoutRatios(text);
            if (!RebuildFile.Overwrite(path, text, was => WithoutRatios(Sorted(was)) == unratioed,
                () => maker.Parts(AssetDatabase.LoadMainAssetAtPath(path)) != null, "font asset", out changed, out error))
            {
                return false;
            }
            if (!changed)
            {
                return true;
            }
            maker.Refresh(path);
            if (lost.Count > 0)
            {
                ctx.Log.Warn(path + ": set by hand and now lost, the spec does not name it: " + string.Join(", ", lost.ToArray()));
            }
            if (gone.Count > 0)
            {
                ctx.Log.Warn(path + ": gone: " + string.Join(", ", gone.ToArray()) + ". References to them break");
            }
            if (stale.Count > 0)
            {
                ctx.Log.Warn(path + ": the padding or atlas size changed, and these material presets still hold the old "
                    + string.Join(", ", OfAtlas) + ": " + string.Join(", ", stale.ToArray()));
            }
            return true;
        }

        // The one the font asset uses when the file holds it, else the first of its class there.
        static T Own<T>(Object[] held, T used) where T : Object
        {
            return used != null && held.Contains(used) ? used : held.OfType<T>().FirstOrDefault();
        }

        static long LocalId(Object o)
        {
            string guid;
            long id;
            return o != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(o, out guid, out id) ? id : 0;
        }

        // The objects of the file in the order of their IDs.
        static string Sorted(string text)
        {
            string[] objects = Regex.Split(text, @"^(?=--- !u!)", RegexOptions.Multiline);
            return objects[0] + string.Concat(objects.Skip(1).OrderBy(o => long.Parse(Regex.Match(o, @"&(-?\d+)").Groups[1].Value)).ToArray());
        }

        // A project saved after a text drew has other ratios than a new material, and that alone is no reason to write.
        static string WithoutRatios(string text)
        {
            return Regex.Replace(text, @"^\s*- _ScaleRatio[ABC]: .*\n", string.Empty, RegexOptions.Multiline);
        }

        // The shader, properties and keywords of a material that differ from another, the properties in skip left out.
        static List<string> Changes(Material old, Material made, string[] skip)
        {
            var names = new List<string>();
            if (old == null)
            {
                return names;
            }
            if (old.shader != made.shader)
            {
                names.Add("the material's shader " + (old.shader == null ? "" : old.shader.name));
            }
            Shader shader = made.shader;
            for (int i = 0; i < shader.GetPropertyCount(); i++)
            {
                string name = shader.GetPropertyName(i);
                if (!skip.Contains(name) && old.HasProperty(name) && !Same(old, made, name, shader.GetPropertyType(i)))
                {
                    names.Add("material " + name);
                }
            }
            names.AddRange(old.shaderKeywords.Except(made.shaderKeywords).Concat(made.shaderKeywords.Except(old.shaderKeywords)).Select(k => "material keyword " + k));
            return names;
        }

        static bool Same(Material a, Material b, string name, ShaderPropertyType type)
        {
            switch (type)
            {
                case ShaderPropertyType.Color:
                    return a.GetColor(name) == b.GetColor(name);
                case ShaderPropertyType.Vector:
                    return a.GetVector(name) == b.GetVector(name);
                case ShaderPropertyType.Texture:
                    // By name: a material read from the file has its own copy of what is inside that file.
                    return NameOf(a.GetTexture(name)) == NameOf(b.GetTexture(name)) && a.GetTextureScale(name) == b.GetTextureScale(name)
                        && a.GetTextureOffset(name) == b.GetTextureOffset(name);
                case ShaderPropertyType.Float:
                case ShaderPropertyType.Range:
                    return Mathf.Approximately(a.GetFloat(name), b.GetFloat(name));
                default:
                    return a.GetInteger(name) == b.GetInteger(name);
            }
        }

        static string NameOf(Object o)
        {
            return o == null ? null : o.name;
        }

        // The .mat files that draw from the atlas and hold other sizes than it will have. Looked for only when the
        // padding or the atlas size changes.
        static List<string> StalePresets(string guid, Texture2D atlas, Material old, Material made)
        {
            var found = new List<string>();
            if (atlas == null || old == null || OfAtlas.All(p => Mathf.Approximately(old.GetFloat(p), made.GetFloat(p))))
            {
                return found;
            }
            float[] sizes = OfAtlas.Select(p => made.GetFloat(p)).ToArray();
            var link = new Regex(@"\{fileID:\s*" + LocalId(atlas) + @",\s*guid:\s*" + guid + ",");
            foreach (string path in AssetScan.All(AssetUsers.Roots(), p => AssetScan.HasExtension(p, ".mat")))
            {
                string text;
                try
                {
                    text = File.ReadAllText(DotAssetPaths.Absolute(FileUtil.GetPhysicalPath(path)));
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    continue;
                }
                var preset = link.IsMatch(text) ? AssetDatabase.LoadAssetAtPath<Material>(path) : null;
                if (preset != null && OfAtlas.Where((p, i) => preset.HasProperty(p) && !Mathf.Approximately(preset.GetFloat(p), sizes[i])).Any())
                {
                    found.Add(path);
                }
            }
            return found;
        }
    }
}
