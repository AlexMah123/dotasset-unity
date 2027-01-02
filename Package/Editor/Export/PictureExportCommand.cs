using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace DotAsset
{
    // Pictures (PNG) of prefabs, models and materials, drawn in a preview scene of their own, so an agent can look at
    // what it changed. A material is shown on a sphere.
    // Usage: dotasset.py PictureExport Assets/Prefabs/Player.prefab[,more or a folder] [--args "-view=corner,front -size=512"]
    // Documentation~/Export.md
    public sealed class PictureExportCommand : DotAssetCommand
    {
        public const int DefaultSize = 512;
        public const int MinSize = 64;
        public const int MaxSize = 2048;

        // From the middle of the object to the camera. The front of an object is its +Z side.
        static readonly Dictionary<string, Vector3> Views = new Dictionary<string, Vector3>(StringComparer.OrdinalIgnoreCase)
        {
            { "corner", new Vector3(0.65f, 0.6f, 1) },
            { "front", Vector3.forward },
            { "back", Vector3.back },
            { "left", Vector3.left },
            { "right", Vector3.right },
            { "top", Vector3.up },
            { "bottom", Vector3.down },
        };

        const float FieldOfView = 30;
        // Share of the picture's width the object may fill.
        const float Fill = 0.9f;
        // The second one is used when an object has exactly the color of the first.
        static readonly Color32[] Backgrounds = { new Color32(128, 128, 128, 255), new Color32(64, 64, 64, 255) };

        public override string Summary
        {
            get { return "Pictures (PNG) of prefabs, models and materials, from one or more sides"; }
        }

        public override IEnumerable<string> Arguments
        {
            get { return new[] { "view", "size" }; }
        }

        public override ExitCode Execute(RunContext ctx)
        {
            List<string> views;
            int size;
            string error = ReadArguments(ctx.Args, out views, out size);
            if (error == null && SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                error = "this Unity runs without a graphics device and cannot draw. Run dotasset.py with --graphics, for a --serve host first --quit it, then start it with --serve --graphics";
            }
            if (error != null)
            {
                ctx.Log.Error(error);
                return ExitCode.Refused;
            }
            // Otherwise a shader that still compiles is drawn in a flat stand-in color.
            bool async = ShaderUtil.allowAsyncCompilation;
            ShaderUtil.allowAsyncCompilation = false;
            try
            {
                return ExportHelper.Run(ctx, Drawable, path => ExportOne(ctx, path, views, size));
            }
            finally
            {
                ShaderUtil.allowAsyncCompilation = async;
            }
        }

        // Why the arguments are refused, or null.
        internal static string ReadArguments(RunArgs args, out List<string> views, out int size)
        {
            views = args.Has("view") ? args.GetList("view") : new List<string> { "corner" };
            views = views.Select(v => v.ToLowerInvariant()).Distinct().ToList();
            size = args.GetInt("size", DefaultSize);
            List<string> unknown = views.Where(v => !Views.ContainsKey(v)).ToList();
            if (views.Count == 0 || unknown.Count > 0)
            {
                return (views.Count == 0 ? "-view needs a value" : "unknown -view " + string.Join(", ", unknown)) + ", use " + string.Join(", ", Views.Keys);
            }
            if ((args.Has("size") && args.Get("size") == null) || size < MinSize || size > MaxSize)
            {
                return "-size is the width and height of the picture in pixels, " + MinSize + " to " + MaxSize;
            }
            return null;
        }

        // Prefabs, models of any importer, materials.
        static bool Drawable(string path)
        {
            Type type = AssetDatabase.GetMainAssetTypeAtPath(path);
            return type == typeof(GameObject) || type == typeof(Material);
        }

        static bool ExportOne(RunContext ctx, string path, List<string> views, int size)
        {
            Object asset = AssetDatabase.LoadMainAssetAtPath(path);
            if (!(asset is GameObject) && !(asset is Material))
            {
                ctx.Log.Error(path + " is not a prefab, model or material");
                return false;
            }
            string reason;
            List<byte[]> pictures = Draw(ctx, asset, path, views, size, out reason);
            if (pictures == null)
            {
                ctx.FailTarget(path, reason);
                return false;
            }
            string file = ExportHelper.FileFor(ctx, path);
            var list = new JArray();
            for (int i = 0; i < views.Count; i++)
            {
                string picture = DotAssetPaths.PictureFile(file, views[i]);
                DotAssetPaths.EnsureParent(picture);
                File.WriteAllBytes(picture, pictures[i]);
                ctx.AddOutput(picture);
                list.Add(new JObject { ["View"] = views[i], ["File"] = DotAssetPaths.ToProjectRelative(picture) });
            }
            JObject json = ExportHelper.Header(ctx, path);
            json["Size"] = size;
            json["Pictures"] = list;
            ExportHelper.Save(ctx, path, json, null, file);
            return true;
        }

        // One PNG per view, or null with the reason.
        static List<byte[]> Draw(RunContext ctx, Object asset, string path, List<string> views, int size, out string reason)
        {
            var preview = new PreviewRenderUtility();
            RenderTexture target = null;
            RenderTexture small = null;
            Texture2D picture = null;
            try
            {
                GameObject shown = asset is Material ? Sphere(preview, (Material)asset) : Instance(preview, (GameObject)asset);
                List<Renderer> renderers = Visible(shown, out reason);
                if (reason != null)
                {
                    return null;
                }
                target = Target(size * 2, 24);
                small = Target(size, 0);
                picture = new Texture2D(size, size, TextureFormat.RGB24, false) { hideFlags = HideFlags.HideAndDontSave };
                List<Vector3> points = Points(renderers);
                bool flat = IsFlat(renderers, points);
                var drawn = new List<byte[]>();
                var empty = new List<string>();
                foreach (string view in views)
                {
                    Aim(preview, DirectionOf(view, flat), points);
                    if (Backgrounds.Any(b => Render(preview, target, small, picture, b)))
                    {
                        drawn.Add(picture.EncodeToPNG());
                    }
                    else
                    {
                        empty.Add(view);
                    }
                }
                // After the drawing, which compiles the shaders.
                foreach (string warning in renderers.SelectMany(r => Magenta(r, asset is Material)).Distinct())
                {
                    ctx.Log.Warn(path + ": " + warning);
                }
                if (empty.Count > 0)
                {
                    reason = "nothing can be seen in the picture from " + string.Join(", ", empty) + ", the object is transparent or too thin from there";
                    return null;
                }
                return drawn;
            }
            finally
            {
                preview.camera.targetTexture = null;
                preview.Cleanup();
                Object.DestroyImmediate(target);
                Object.DestroyImmediate(small);
                Object.DestroyImmediate(picture);
            }
        }

        // Drawn at twice the size and scaled down for smooth edges. Not multisampled: URP 17.7 copies its depth into the
        // target at the end, fails on a multisampled one and draws nothing.
        internal static RenderTexture Target(int size, int depth)
        {
            return new RenderTexture(size, size, depth, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };
        }

        static GameObject Sphere(PreviewRenderUtility preview, Material material)
        {
            GameObject sphere = EditorUtility.CreateGameObjectWithHideFlags("Sphere", HideFlags.HideAndDontSave, typeof(MeshFilter), typeof(MeshRenderer));
            preview.AddSingleGO(sphere);
            sphere.GetComponent<MeshFilter>().sharedMesh = Resources.GetBuiltinResource<Mesh>("New-Sphere.fbx");
            sphere.GetComponent<MeshRenderer>().sharedMaterial = material;
            return sphere;
        }

        static GameObject Instance(PreviewRenderUtility preview, GameObject asset)
        {
            GameObject instance = preview.InstantiatePrefabInScene(asset);
            instance.transform.position = Vector3.zero;
            // A prefab saved switched off, for a pool, is shown as it looks when it is on.
            instance.SetActive(true);
            foreach (LODGroup lod in instance.GetComponentsInChildren<LODGroup>())
            {
                lod.ForceLOD(0);
            }
            // Particles only exist once time has passed. The fixed seed draws the same ones every time.
            foreach (ParticleSystem particles in instance.GetComponentsInChildren<ParticleSystem>())
            {
                particles.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
                particles.useAutoRandomSeed = false;
                particles.randomSeed = 1;
                particles.Simulate(1, false, true);
            }
            return instance;
        }

        // The renderers that have something to draw, or the reason there is none.
        internal static List<Renderer> Visible(GameObject root, out string reason)
        {
            reason = null;
            Renderer[] all = root.GetComponentsInChildren<Renderer>(true);
            List<Renderer> enabled = all.Where(r => r.enabled && r.gameObject.activeInHierarchy).ToList();
            List<Renderer> visible = enabled.Where(r => r.bounds.size != Vector3.zero).ToList();
            if (visible.Count > 0)
            {
                return visible;
            }
            if (all.Length == 0 && (root.GetComponentInChildren<Canvas>(true) != null || root.GetComponentInChildren<CanvasRenderer>(true) != null))
            {
                reason = "it is a UI prefab, pictures of UI are not supported";
            }
            else if (all.Length == 0)
            {
                reason = "it has no renderer, there is nothing to draw";
            }
            else if (enabled.Count == 0)
            {
                reason = "it has no enabled renderer, " + all.Length + " are switched off or on an inactive GameObject";
            }
            else
            {
                reason = "its renderers have nothing to draw: no mesh or sprite, or a scale of 0";
            }
            return visible;
        }

        // Points that enclose what is drawn, in world space: the vertices of a small mesh, otherwise the corners of its box.
        static List<Vector3> Points(List<Renderer> renderers)
        {
            var points = new List<Vector3>();
            foreach (Renderer r in renderers)
            {
                var filter = r is MeshRenderer ? r.GetComponent<MeshFilter>() : null;
                Mesh mesh = filter != null ? filter.sharedMesh : null;
                if (mesh == null)
                {
                    points.AddRange(Corners(r.bounds));
                    continue;
                }
                Matrix4x4 world = r.localToWorldMatrix;
                IEnumerable<Vector3> local = mesh.isReadable && mesh.vertexCount <= 10000 ? mesh.vertices : Corners(mesh.bounds);
                points.AddRange(local.Select(p => world.MultiplyPoint3x4(p)));
            }
            return points;
        }

        internal static IEnumerable<Vector3> Corners(Bounds b)
        {
            for (int i = 0; i < 8; i++)
            {
                yield return b.center + Vector3.Scale(b.extents, new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i & 4) / 2 - 1));
            }
        }

        // Sprites, quads and 3D text face -Z in Unity, so that is their front.
        static bool IsFlat(List<Renderer> renderers, List<Vector3> points)
        {
            Vector3 size = Box(points).size;
            return renderers.All(r => r is SpriteRenderer) || size.z < 0.01f * Mathf.Min(size.x, size.y);
        }

        static Bounds Box(List<Vector3> points)
        {
            var box = new Bounds(points[0], Vector3.zero);
            foreach (Vector3 p in points)
            {
                box.Encapsulate(p);
            }
            return box;
        }

        internal static Vector3 DirectionOf(string view, bool flat)
        {
            Vector3 direction = Views[view].normalized;
            return flat ? new Vector3(direction.x, direction.y, -direction.z) : direction;
        }

        static void Aim(PreviewRenderUtility preview, Vector3 direction, List<Vector3> points)
        {
            Vector3 position;
            Quaternion rotation;
            float near, far;
            Frame(points, direction, out position, out rotation, out near, out far);
            Camera camera = preview.camera;
            camera.transform.SetPositionAndRotation(position, rotation);
            camera.fieldOfView = FieldOfView;
            camera.nearClipPlane = near;
            camera.farClipPlane = far;
            camera.clearFlags = CameraClearFlags.SolidColor;
            // The lights go with the camera, so no side is dark. Together they just do not burn out a white surface.
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            float ambient = linear ? Mathf.LinearToGammaSpace(0.25f) : 0.25f;
            preview.ambientColor = new Color(ambient, ambient, ambient);
            // A linear project reads a light's intensity as a gamma value, unless its pipeline says otherwise.
            bool convert = linear && !GraphicsSettings.lightsUseLinearIntensity;
            Light key = preview.lights[0];
            key.color = Color.white;
            key.intensity = convert ? Mathf.LinearToGammaSpace(0.8f) : 0.8f;
            key.transform.rotation = rotation * Quaternion.Euler(40, 35, 0);
            Light fill = preview.lights[1];
            fill.color = Color.white;
            fill.intensity = convert ? Mathf.LinearToGammaSpace(0.3f) : 0.3f;
            fill.transform.rotation = rotation * Quaternion.Euler(10, -50, 0);
        }

        // The nearest place on that side from which every point is in the picture, with the planes just around them.
        internal static void Frame(List<Vector3> points, Vector3 direction, out Vector3 position, out Quaternion rotation, out float near, out float far)
        {
            Vector3 middle = Box(points).center;
            // Straight from above or below, +Z is up in the picture.
            rotation = Quaternion.LookRotation(-direction, Mathf.Abs(direction.y) > 0.99f ? Vector3.forward : Vector3.up);
            Quaternion toCamera = Quaternion.Inverse(rotation);
            List<Vector3> seen = points.Select(p => toCamera * (p - middle)).ToList();
            float radius = seen.Max(p => p.magnitude);
            // Centered as the camera sees it, which is not always the middle of the box.
            var offset = new Vector3((seen.Min(p => p.x) + seen.Max(p => p.x)) / 2, (seen.Min(p => p.y) + seen.Max(p => p.y)) / 2, 0);
            float slope = Mathf.Tan(FieldOfView * 0.5f * Mathf.Deg2Rad) * Fill;
            float front = seen.Min(p => p.z);
            float distance = seen.Max(p => Mathf.Max(Mathf.Abs(p.x - offset.x), Mathf.Abs(p.y - offset.y)) / slope - p.z);
            distance = Mathf.Max(distance, radius * 0.1f - front);
            position = middle + rotation * (offset + Vector3.back * distance);
            near = (distance + front) * 0.5f;
            far = distance + seen.Max(p => p.z) + radius;
        }

        // False when the picture is nothing but background.
        static bool Render(PreviewRenderUtility preview, RenderTexture target, RenderTexture small, Texture2D picture, Color32 background)
        {
            RenderTexture active = RenderTexture.active;
            preview.BeginStaticPreview(new Rect(0, 0, picture.width, picture.height));
            try
            {
                // The utility's own texture grows with the display's scaling.
                preview.camera.targetTexture = target;
                preview.camera.backgroundColor = background;
                // Twice: in URP's first drawing of a shader that has a shadow pass, every material has the values of one.
                // Twice: in URP's first drawing of a shader, every material has the values of one when its shadow pass reads none.
                preview.Render(true, false);
                preview.Render(true, false);
                Graphics.Blit(target, small);
                RenderTexture.active = small;
                picture.ReadPixels(new Rect(0, 0, picture.width, picture.height), 0, 0);
            }
            finally
            {
                Object.DestroyImmediate(preview.EndStaticPreview());
                RenderTexture.active = active;
            }
            Color32[] pixels = picture.GetPixels32();
            return pixels.Any(p => p.r != pixels[0].r || p.g != pixels[0].g || p.b != pixels[0].b);
        }

        // What this renderer draws in magenta. alone for a material's own picture, which needs no name.
        static IEnumerable<string> Magenta(Renderer renderer, bool alone)
        {
            // The second slot of a particle system is the material of its trails, empty when it has none.
            Material[] materials = renderer is ParticleSystemRenderer ? new[] { renderer.sharedMaterial } : renderer.sharedMaterials;
            if (materials.Length == 0 || materials.Any(m => m == null))
            {
                yield return HierarchyPath.Of(renderer.transform) + " has a missing material, drawn in magenta or not at all";
            }
            foreach (Material m in materials.Where(m => m != null))
            {
                string why = WhyMagenta(m);
                if (why != null)
                {
                    yield return (alone ? string.Empty : "material " + m.name + ": ") + why + ", drawn in magenta";
                }
            }
        }

        static string WhyMagenta(Material material)
        {
            Shader shader = material.shader;
            if (shader == null || shader.name == "Hidden/InternalErrorShader")
            {
                return "its shader is missing";
            }
            string error = ShaderErrors.Of(material);
            if (error != null)
            {
                return error;
            }
            if (AuditMaterialCommand.IsBuiltinUnderPipeline(shader))
            {
                return "shader " + shader.name + " is a Built-in Render Pipeline shader";
            }
            return shader.isSupported ? null : "shader " + shader.name + " is not supported here";
        }
    }
}
