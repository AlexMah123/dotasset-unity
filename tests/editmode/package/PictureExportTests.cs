using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace DotAsset.Tests
{
    // PictureExport. What it draws needs a graphics device: run_editmode.py --graphics, otherwise those tests are ignored.
    public sealed class PictureExportTests : RunFixture
    {
        const string Box = Folder + "/Box.prefab";
        static readonly string[] AllViews = { "corner", "front", "back", "left", "right", "top", "bottom" };

        static void NeedsGraphics()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                Assert.Ignore("no graphics device, run_editmode.py --graphics gives one");
            }
        }

        static string Lines(RunResult r)
        {
            return string.Join("\n", r.Lines.ToArray());
        }

        static Material Unlit(string name, Color color)
        {
            // Drawn by the Built-in pipeline and by URP, the color as it is.
            string path = Folder + "/" + name + ".shader";
            File.WriteAllText(Absolute(path), @"Shader ""DotAsset Test/" + name + @"""
{
    Properties { _Color (""Color"", Color) = (1, 1, 1, 1) }
    SubShader
    {
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include ""UnityCG.cginc""
            fixed4 _Color;
            float4 vert(float4 v : POSITION) : SV_POSITION { return UnityObjectToClipPos(v); }
            fixed4 frag() : SV_Target { return _Color; }
            ENDCG
        }
    }
}");
            AssetDatabase.ImportAsset(path);
            var material = new Material(AssetDatabase.LoadAssetAtPath<Shader>(path)) { color = color };
            AssetDatabase.CreateAsset(material, Folder + "/" + name + ".mat");
            return material;
        }

        // A cube as a prefab, changed by setup before it is saved.
        static string Cube(Vector3 scale, Material material, Action<GameObject> setup = null, PrimitiveType type = PrimitiveType.Cube)
        {
            GameObject cube = GameObject.CreatePrimitive(type);
            try
            {
                cube.transform.localScale = scale;
                cube.GetComponent<MeshRenderer>().sharedMaterial = material;
                if (setup != null)
                {
                    setup(cube);
                }
                PrefabUtility.SaveAsPrefabAsset(cube, Box);
            }
            finally
            {
                Object.DestroyImmediate(cube);
            }
            return Box;
        }

        // The pixels of a picture, row by row from the bottom.
        static Color32[] Pixels(JToken picture, out int size)
        {
            var texture = new Texture2D(2, 2);
            try
            {
                Assert.IsTrue(texture.LoadImage(File.ReadAllBytes(Absolute((string)picture["File"]))));
                size = texture.width;
                Assert.AreEqual(size, texture.height);
                return texture.GetPixels32();
            }
            finally
            {
                Object.DestroyImmediate(texture);
            }
        }

        static bool IsBackground(Color32 c)
        {
            return Math.Abs(c.r - 128) <= 1 && Math.Abs(c.g - 128) <= 1 && Math.Abs(c.b - 128) <= 1;
        }

        // The share of the picture's width or height the object reaches over, after checking that it touches no edge.
        static float Share(JToken picture)
        {
            int size;
            Color32[] pixels = Pixels(picture, out size);
            List<int> drawn = Enumerable.Range(0, pixels.Length).Where(i => !IsBackground(pixels[i])).ToList();
            Assert.IsNotEmpty(drawn);
            int left = drawn.Min(i => i % size), right = drawn.Max(i => i % size), low = drawn.Min() / size, high = drawn.Max() / size;
            string where = picture["View"] + ": " + left + " to " + right + ", " + low + " to " + high + " of " + size;
            Assert.IsTrue(left > 0 && low > 0 && right < size - 1 && high < size - 1, "cut off, " + where);
            Assert.Less(Math.Abs(left + right - size), size * 0.1f, "not in the middle, " + where);
            return Mathf.Max(right - left, high - low) / (float)size;
        }

        [Test]
        public void WrongArgumentsAreRefused()
        {
            foreach (string args in new[] { "-view=corner,side", "-view=", "-view", "-size=63", "-size=2049", "-size=big", "-size" })
            {
                RunResult r = Run("PictureExport", args, Red);
                Assert.AreEqual(2, r.ExitCode, args + "\n" + Lines(r));
                StringAssert.Contains(args.Split('=')[0], Lines(r));
                Assert.IsEmpty(r.Outputs);
            }
            StringAssert.Contains("unknown -view side, use corner, front", Lines(Run("PictureExport", "-view=corner,side", Red)));
        }

        [Test]
        public void WithoutAGraphicsDeviceTheRemedyIsNamed()
        {
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null)
            {
                Assert.Ignore("there is a graphics device");
            }
            RunResult r = Run("PictureExport", "", Red);
            Assert.AreEqual(2, r.ExitCode, Lines(r));
            StringAssert.Contains("--serve --graphics", Lines(r));
        }

        [Test]
        public void TheReasonThereIsNothingToDrawIsNamed()
        {
            var root = new GameObject("Root");
            try
            {
                string reason;
                PictureExportCommand.Visible(root, out reason);
                StringAssert.Contains("no renderer", reason);
                var child = new GameObject("Panel", typeof(Canvas), typeof(CanvasRenderer));
                child.transform.SetParent(root.transform);
                PictureExportCommand.Visible(root, out reason);
                StringAssert.Contains("UI prefab", reason);
                // A mesh beside the UI is drawn, a renderer without a mesh has nothing to draw.
                GameObject mesh = GameObject.CreatePrimitive(PrimitiveType.Cube);
                mesh.transform.SetParent(root.transform);
                Assert.AreEqual(1, PictureExportCommand.Visible(root, out reason).Count);
                Assert.IsNull(reason);
                mesh.GetComponent<MeshRenderer>().enabled = false;
                PictureExportCommand.Visible(root, out reason);
                StringAssert.Contains("no enabled renderer", reason);
                mesh.GetComponent<MeshRenderer>().enabled = true;
                mesh.GetComponent<MeshFilter>().sharedMesh = null;
                PictureExportCommand.Visible(root, out reason);
                StringAssert.Contains("no mesh", reason);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        // The camera's frame without drawing: every corner inside, and the same share for a coin and an island.
        [Test]
        public void TheFrameHoldsTheWholeObjectFromEverySide()
        {
            foreach (Vector3 size in new[] { new Vector3(0.02f, 0.002f, 0.02f), new Vector3(200, 30, 120), new Vector3(0.1f, 50, 0.1f), new Vector3(0, 1, 0), new Vector3(3, 0, 1) })
            {
                List<Vector3> points = PictureExportCommand.Corners(new Bounds(new Vector3(5, -3, 2), size)).ToList();
                foreach (string view in AllViews)
                {
                    Vector3 position;
                    Quaternion rotation;
                    float near, far;
                    PictureExportCommand.Frame(points, PictureExportCommand.DirectionOf(view, false), out position, out rotation, out near, out far);
                    string what = view + " of " + size.ToString("F3");
                    Assert.Greater(near, 0, what);
                    Assert.Less(far / near, 1000, what);
                    float reach = 0;
                    foreach (Vector3 p in points.Select(p => Quaternion.Inverse(rotation) * (p - position)))
                    {
                        Assert.IsTrue(p.z > near && p.z < far, what + " is cut by a plane");
                        reach = Mathf.Max(reach, Mathf.Abs(p.x / p.z), Mathf.Abs(p.y / p.z));
                    }
                    Assert.LessOrEqual(reach, Mathf.Tan(15 * Mathf.Deg2Rad) * 0.91f, what);
                }
            }
        }

        [Test]
        public void OldPicturesGoWithTheirExport()
        {
            string folder = DotAssetPaths.ExportRoot + "/DotAssetPictureTest";
            Directory.CreateDirectory(folder);
            try
            {
                string newest = null;
                for (int i = 0; i < 4; i++)
                {
                    newest = folder + "/A.prefab_20270101-00000" + i + ".json";
                    File.WriteAllText(newest, "{}");
                    File.SetLastWriteTimeUtc(newest, new DateTime(2027, 1, 1, 0, 0, i, DateTimeKind.Utc));
                    File.WriteAllText(DotAssetPaths.PictureFile(newest, "front"), "");
                    File.WriteAllText(DotAssetPaths.PictureFile(newest, "top"), "");
                }
                // The second export of that second is another one.
                string other = folder + "/A.prefab_20270101-000000-2_front.png";
                File.WriteAllText(other, "");
                DotAssetPaths.PruneOlder(newest, 2);
                CollectionAssert.AreEquivalent(
                    new[] { "A.prefab_20270101-000000-2_front.png", "A.prefab_20270101-000002.json", "A.prefab_20270101-000002_front.png", "A.prefab_20270101-000002_top.png",
                            "A.prefab_20270101-000003.json", "A.prefab_20270101-000003_front.png", "A.prefab_20270101-000003_top.png" },
                    Directory.GetFiles(folder).Select(Path.GetFileName).ToArray());
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        [Test]
        public void WhatBurstSaysOfUnitysOwnJobsIsNoWarning()
        {
            var log = new RunLog(string.Empty, true);
            log.EngineWarning("Compilation was requested for method `Unity.Jobs.IJobForExtensions+ForJobStruct`1[[UnityEngine.Rendering.Universal.TilingJob]]` but it is not a known Burst entry point.");
            Assert.AreEqual(0, log.Warnings);
            log.EngineWarning("Compilation was requested for method `Game.MoveJob` but it is not a known Burst entry point.");
            Assert.AreEqual(1, log.Warnings);
        }

        // With URP, the first drawing of a shader gives every material the values of one when its shadow pass reads none.
        [Test]
        public void EachMaterialHasItsOwnColorInTheFirstPicture()
        {
            NeedsGraphics();
            if (GraphicsSettings.currentRenderPipeline == null)
            {
                Assert.Ignore("the project does not draw with URP");
            }
            string path = Folder + "/Batched.shader";
            File.WriteAllText(Absolute(path), @"Shader ""DotAsset Test/Batched""
{
    Properties { _BaseColor (""Color"", Color) = (1, 1, 1, 1) }
    SubShader
    {
        Tags { ""RenderPipeline"" = ""UniversalPipeline"" }
        HLSLINCLUDE
        #include ""Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl""
        CBUFFER_START(UnityPerMaterial)
        float4 _BaseColor;
        CBUFFER_END
        float4 vert(float4 v : POSITION) : SV_POSITION { return TransformObjectToHClip(v.xyz); }
        float4 frag() : SV_Target { return _BaseColor; }
        float4 shadow() : SV_Target { return 0; }
        ENDHLSL
        Pass
        {
            Tags { ""LightMode"" = ""UniversalForward"" }
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            ENDHLSL
        }
        Pass
        {
            Tags { ""LightMode"" = ""ShadowCaster"" }
            ColorMask 0
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment shadow
            ENDHLSL
        }
    }
}");
            AssetDatabase.ImportAsset(path);
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
            var root = new GameObject("Box");
            var colors = new[] { Color.red, Color.green, Color.blue };
            for (int i = 0; i < 3; i++)
            {
                GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                cube.transform.SetParent(root.transform);
                cube.transform.localPosition = new Vector3(i - 1, 0, 0);
                var material = new Material(shader);
                material.SetColor("_BaseColor", colors[i]);
                AssetDatabase.CreateAsset(material, Folder + "/Color" + i + ".mat");
                cube.GetComponent<MeshRenderer>().sharedMaterial = material;
            }
            PrefabUtility.SaveAsPrefabAsset(root, Box);
            Object.DestroyImmediate(root);
            // Read from disk again, as they are in a Unity that just started.
            EditorUtility.UnloadUnusedAssetsImmediate();
            int size;
            Color32[] pixels = Pixels(Export("PictureExport", Box, "-size=128 -view=back")["Pictures"][0], out size);
            // Seen from -Z, +X is on the right.
            Assert.AreEqual(new Color32(255, 0, 0, 255), pixels[64 * 128 + 30]);
            Assert.AreEqual(new Color32(0, 255, 0, 255), pixels[64 * 128 + 64]);
            Assert.AreEqual(new Color32(0, 0, 255, 255), pixels[64 * 128 + 98]);
        }

        [Test]
        public void ARedCubeIsRedInTheMiddleFromEverySide()
        {
            NeedsGraphics();
            Cube(new Vector3(1, 2, 3), Unlit("Plain", Color.red));
            string outdir = Path.Combine(Path.GetTempPath(), "DotAssetPictures" + Guid.NewGuid().ToString("N")).Replace('\\', '/');
            try
            {
                JObject export = Export("PictureExport", Box, "-size=128 -view=" + string.Join(",", AllViews) + " -outdir=\"" + outdir + "\"");
                Assert.AreEqual(AllViews, export["Pictures"].Select(p => (string)p["View"]).ToArray());
                foreach (JToken picture in export["Pictures"])
                {
                    StringAssert.StartsWith(outdir, (string)picture["File"]);
                    StringAssert.EndsWith("_" + picture["View"] + ".png", (string)picture["File"]);
                    int size;
                    Color32[] pixels = Pixels(picture, out size);
                    Assert.AreEqual(128, size);
                    Assert.AreEqual(new Color32(255, 0, 0, 255), pixels[64 * 128 + 64], (string)picture["View"]);
                    foreach (int corner in new[] { 0, 127, 127 * 128, 128 * 128 - 1 })
                    {
                        Assert.IsTrue(IsBackground(pixels[corner]), picture["View"] + " " + pixels[corner]);
                    }
                    Assert.That(Share(picture), Is.InRange(0.75f, 0.95f), (string)picture["View"]);
                }
            }
            finally
            {
                if (Directory.Exists(outdir))
                {
                    Directory.Delete(outdir, true);
                }
            }
        }

        [Test]
        public void TinyHugeTallAndRoundObjectsFillTheSameShare()
        {
            NeedsGraphics();
            Material red = Unlit("Plain", Color.red);
            foreach (Vector3 scale in new[] { Vector3.one * 0.002f, new Vector3(0.02f, 0.002f, 0.02f), new Vector3(200, 20, 150), new Vector3(0.5f, 40, 0.5f) })
            {
                Cube(scale, red, c => c.transform.position = new Vector3(900, 0, 0));
                Assert.That(Share(Export("PictureExport", Box, "-size=256")["Pictures"][0]), Is.InRange(0.75f, 0.95f), scale.ToString("F3"));
            }
            Cube(Vector3.one, red, null, PrimitiveType.Sphere);
            Assert.That(Share(Export("PictureExport", Box, "-size=256")["Pictures"][0]), Is.InRange(0.75f, 0.95f), "sphere");
        }

        // The colors of the picture are the colors of the asset, in a linear and a gamma project.
        [Test]
        public void AGreyMaterialKeepsItsGrey()
        {
            NeedsGraphics();
            Unlit("Grey", new Color(0.3f, 0.3f, 0.3f));
            int size;
            Color32 middle = Pixels(Export("PictureExport", Folder + "/Grey.mat", "-size=64")["Pictures"][0], out size)[32 * 64 + 32];
            Assert.That((int)middle.r, Is.InRange(75, 78), middle + " in " + QualitySettings.activeColorSpace);
        }

        // Exactly the color of the background is no empty picture, another background shows it.
        [Test]
        public void AnObjectInTheColorOfTheBackgroundIsStillSeen()
        {
            NeedsGraphics();
            Unlit("Hidden", new Color32(128, 128, 128, 255));
            int size;
            Color32[] pixels = Pixels(Export("PictureExport", Folder + "/Hidden.mat", "-size=64")["Pictures"][0], out size);
            Assert.AreNotEqual(pixels[0], pixels[32 * 64 + 32]);
        }

        [Test]
        public void TheSameAssetGivesTheSamePicture()
        {
            NeedsGraphics();
            Cube(Vector3.one, AssetDatabase.LoadAssetAtPath<Material>(Red), c =>
            {
                var particles = new GameObject("Sparks", typeof(ParticleSystem));
                particles.transform.SetParent(c.transform);
                particles.GetComponent<ParticleSystemRenderer>().sharedMaterial = AssetDatabase.LoadAssetAtPath<Material>(Red);
            });
            byte[][] twice = Enumerable.Range(0, 2).Select(i => File.ReadAllBytes(Absolute((string)Export("PictureExport", Box)["Pictures"][0]["File"]))).ToArray();
            CollectionAssert.AreEqual(twice[0], twice[1]);
        }

        [Test]
        public void AnEmptyPictureFailsItsTarget()
        {
            NeedsGraphics();
            // The fixture's Crate has a renderer without a mesh.
            RunResult r = Run("PictureExport", "", Crate, Red);
            Assert.AreEqual(1, r.ExitCode, Lines(r));
            StringAssert.Contains("PictureExport failed for " + Crate + ". Reason: its renderers have nothing to draw", Lines(r));
            Assert.AreEqual(new[] { Crate }, r.FailedTargets.ToArray());
            Assert.AreEqual(2, r.Outputs.Count, "the material's picture and JSON are still written\n" + Lines(r));
            // A quad has no thickness: seen from its side nothing is drawn, and nothing of the asset is written.
            Cube(Vector3.one, Unlit("Plain", Color.red), null, PrimitiveType.Quad);
            Export("PictureExport", Box, "-view=front,corner");
            r = Run("PictureExport", "-view=front,left", Box);
            Assert.AreEqual(1, r.ExitCode, Lines(r));
            StringAssert.Contains("nothing can be seen in the picture from left", Lines(r));
            Assert.IsEmpty(r.Outputs);
        }

        [Test]
        public void AMissingMaterialAndABrokenShaderAreNamed()
        {
            NeedsGraphics();
            Cube(Vector3.one, null);
            StringAssert.Contains("Box has a missing material", Lines(Ok("PictureExport", "", Box)));
            Material broken = Unlit("Broken", Color.red);
            string shader = Folder + "/Broken.shader";
            File.WriteAllText(Absolute(shader), Text(shader).Replace("return _Color;", "return nothing;"));
            AssetDatabase.ImportAsset(shader);
            Cube(Vector3.one, broken);
            RunResult r = Run("PictureExport", "", Box);
            Assert.AreEqual(0, r.ExitCode, Lines(r));
            StringAssert.Contains("material Broken: shader DotAsset Test/Broken does not compile", Lines(r));
        }

        [Test]
        public void NothingIsChangedOrLeftBehind()
        {
            NeedsGraphics();
            EditorSceneManager.OpenScene(Scene);
            Cube(Vector3.one, AssetDatabase.LoadAssetAtPath<Material>(Red), c => c.SetActive(false));
            Run("PictureExport", "", Box, Red);
            var before = new Dictionary<string, string> { { Box, Text(Box) }, { Red, Text(Red) } };
            bool async = ShaderUtil.allowAsyncCompilation;
            Func<string> counts = () => Resources.FindObjectsOfTypeAll<GameObject>().Length + " objects, " + Resources.FindObjectsOfTypeAll<Texture2D>().Length + " textures, "
                + Resources.FindObjectsOfTypeAll<Camera>().Length + " cameras, " + EditorSceneManager.previewSceneCount + " preview scenes";
            string count = counts();
            Ok("PictureExport", "-view=corner,top", Box, Red);
            Assert.AreEqual(count, counts());
            Assert.AreEqual(async, ShaderUtil.allowAsyncCompilation);
            Assert.IsFalse(UnityEngine.SceneManagement.SceneManager.GetActiveScene().isDirty);
            foreach (string path in before.Keys)
            {
                Assert.IsFalse(EditorUtility.IsDirty(AssetDatabase.LoadMainAssetAtPath(path)), path);
                Assert.AreEqual(before[path], Text(path));
            }
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
        }
    }
}
