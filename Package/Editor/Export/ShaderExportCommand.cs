using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace DotAsset
{
    // The properties, attributes and keywords a shader declares, without a material that uses it.
    // Usage: dotasset.py ShaderExport Assets/Shaders[,Assets/Art/Water.shadergraph] [--args "-shader=\"Universal Render Pipeline/Lit\""]
    // Documentation~/Export.md
    public sealed class ShaderExportCommand : DotAssetCommand
    {
        const int MaxSuggestions = 10;

        public override string Summary
        {
            get { return "A shader's properties, attributes and keywords, by asset or by name"; }
        }

        public override IEnumerable<string> Arguments
        {
            get { return new[] { "shader" }; }
        }

        public override ExitCode Execute(RunContext ctx)
        {
            string name = ctx.Args.Get("shader");
            if (ctx.Args.Has("shader") && string.IsNullOrEmpty(name))
            {
                ctx.Log.Error("-shader needs a shader name, e.g. -shader=\"Universal Render Pipeline/Lit\"");
                return ExitCode.Refused;
            }
            if (ctx.Assets.Count == 0 && name == null)
            {
                ctx.Log.Error("ShaderExport needs shader assets or folders in AssetList, or -shader=<name>");
                return ExitCode.Refused;
            }
            ExitCode code = ExitCode.Success;
            if (ctx.Assets.Count > 0)
            {
                code = ExportHelper.Run(ctx, p => AssetDatabase.GetMainAssetTypeAtPath(p) == typeof(Shader), path =>
                {
                    var shader = AssetDatabase.LoadMainAssetAtPath(path) as Shader;
                    if (shader == null)
                    {
                        ctx.Log.Error(path + " is not a shader");
                        return false;
                    }
                    Export(ctx, shader, path);
                    return true;
                });
            }
            if (name != null)
            {
                Shader shader = Shader.Find(name);
                if (shader == null)
                {
                    ctx.Log.Error("no shader named '" + name + "'" + Close(name));
                    return ExitCode.Failed;
                }
                // A built-in shader is inside Unity's own resources, it has no file of its own.
                string path = AssetDatabase.GetAssetPath(shader);
                bool hasFile = path.StartsWith("Assets/", StringComparison.Ordinal) || path.StartsWith("Packages/", StringComparison.Ordinal);
                Export(ctx, shader, hasFile ? path : null);
            }
            return code;
        }

        static string Close(string name)
        {
            string part = name.Substring(name.LastIndexOf('/') + 1);
            var close = ShaderUtil.GetAllShaderInfo().Select(s => s.name)
                .Where(n => n.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(n => n)
                .Take(MaxSuggestions)
                .ToArray();
            return close.Length > 0 ? ". Names containing '" + part + "': " + string.Join(", ", close) : ", and none contains '" + part + "'";
        }

        static void Export(RunContext ctx, Shader shader, string path)
        {
            JObject json = ExportHelper.Header(ctx, path);
            Describe(shader, json, ctx.Args.Has("full"));
            if (path != null)
            {
                json["ShaderAsset"] = path;
                ExportHelper.Save(ctx, path, json);
                return;
            }
            // Named after the shader, so the exports of two shaders are not pruned as one asset's.
            var file = shader.name.Split(Path.GetInvalidFileNameChars());
            ExportHelper.Save(ctx, null, json, string.Join("_", file));
        }

        static void Describe(Shader shader, JObject json, bool full)
        {
            json["Shader"] = shader.name;
            json["RenderQueue"] = shader.renderQueue;
            json["PassCount"] = shader.passCount;
            // Without a graphics device (-nographics) Unity cannot tell, leave it out rather than say false.
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null)
            {
                json["ShaderSupported"] = shader.isSupported;
            }
            if (ShaderUtil.ShaderHasError(shader))
            {
                json["HasErrors"] = true;
            }
            var properties = new JObject();
            int count = shader.GetPropertyCount();
            for (int p = 0; p < count; p++)
            {
                ShaderPropertyType type = shader.GetPropertyType(p);
                var entry = new JObject { ["Type"] = type.ToString(), ["Description"] = shader.GetPropertyDescription(p) };
                if (type == ShaderPropertyType.Texture)
                {
                    entry["Default"] = shader.GetPropertyTextureDefaultName(p);
                    entry["Dimension"] = shader.GetPropertyTextureDimension(p).ToString();
                }
                else
                {
                    entry["Default"] = MaterialExportCommand.DefaultOf(shader, p, type);
                }
                if (type == ShaderPropertyType.Range)
                {
                    Vector2 limits = shader.GetPropertyRangeLimits(p);
                    entry["Range"] = Json.Array(limits.x, limits.y);
                }
                string[] attributes = shader.GetPropertyAttributes(p);
                if (attributes.Length > 0)
                {
                    entry["Attributes"] = new JArray(attributes.Select(a => (object)a).ToArray());
                }
                ShaderPropertyFlags flags = shader.GetPropertyFlags(p);
                var names = Enum.GetValues(typeof(ShaderPropertyFlags)).Cast<ShaderPropertyFlags>()
                    .Where(f => f != ShaderPropertyFlags.None && (flags & f) == f)
                    .Select(f => (object)f.ToString())
                    .ToArray();
                if (names.Length > 0)
                {
                    entry["Flags"] = new JArray(names);
                }
                properties[shader.GetPropertyName(p)] = entry;
            }
            json["Properties"] = properties;

            var keywords = new JArray();
            foreach (LocalKeyword keyword in shader.keywordSpace.keywords)
            {
                if (keyword.type == ShaderKeywordType.BuiltinDefault && !full)
                {
                    continue;
                }
                keywords.Add(new JObject
                {
                    ["Name"] = keyword.name,
                    ["Type"] = keyword.type.ToString(),
                    ["Scope"] = keyword.isOverridable ? "Global" : "Local",
                });
            }
            json["Keywords"] = keywords;
        }
    }
}
