using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.Animations;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DotAsset
{
    // Unity's own asset types CreateAsset makes, and the extension each one's file has.
    public static class NativeTypes
    {
        // PhysicsMaterial is PhysicMaterial before Unity 6, TypeResolver maps both names to the one that exists.
        static readonly string[,] Table =
        {
            { "PhysicsMaterial", ".physicMaterial" },
            { "PhysicsMaterial2D", ".physicsMaterial2D" },
            { "RenderTexture", ".renderTexture" },
            { "CustomRenderTexture", ".asset" },
            { "TerrainLayer", ".terrainlayer" },
            { "AvatarMask", ".mask" },
            { "AnimatorOverrideController", ".overrideController" },
            { "LightingSettings", ".lighting" },
            { "ShaderVariantCollection", ".shadervariants" },
            { "Flare", ".flare" },
        };

        // The type a Native entry names and its extension, or null with why the run is refused.
        public static Type Find(string name, out string extension, out string error)
        {
            extension = null;
            string unused;
            string key = name ?? "";
            if (key.StartsWith("UnityEngine.", StringComparison.Ordinal))
            {
                key = key.Substring("UnityEngine.".Length);
            }
            if (key == "PhysicMaterial")
            {
                key = "PhysicsMaterial";
            }
            for (int i = 0; i < Table.GetLength(0); i++)
            {
                if (!string.Equals(Table[i, 0], key, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                extension = Table[i, 1];
                // By full name, a project may have a Flare of its own.
                Type native = TypeResolver.Find("UnityEngine." + Table[i, 0], typeof(Object), out unused);
                error = native != null ? null : Table[i, 0] + " does not exist in Unity " + Application.unityVersion;
                return native;
            }
            Type type = name == null ? null : TypeResolver.Find(name, typeof(Object), out unused);
            string kind = null;
            if (type != null)
            {
                kind = typeof(ScriptableObject).IsAssignableFrom(type) ? "ScriptableObject"
                    : type == typeof(Material) ? "Material"
                    : type == typeof(AnimationClip) ? "AnimationClip"
                    : type == typeof(AnimatorController) ? "AnimatorController"
                    : null;
            }
            if (kind != null)
            {
                error = name + ": use Kind " + kind;
                return null;
            }
            var names = Enumerable.Range(0, Table.GetLength(0)).Select(i => Table[i, 0]);
            error = "Native makes " + string.Join(", ", names.ToArray()) + ", got " + (name ?? "nothing");
            return null;
        }
    }
}
