using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // The Bounds an export gives a prefab, a model and its meshes, against what Unity says of the same object in a scene.
    public sealed class BoundsExportTests : RunFixture
    {
        const float Near = 1e-3f;

        static GameObject Cube(string name, GameObject parent = null)
        {
            GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Object.DestroyImmediate(cube.GetComponent<Collider>());
            cube.name = name;
            if (parent != null)
            {
                cube.transform.SetParent(parent.transform, false);
            }
            return cube;
        }

        static GameObject Child(GameObject parent, string name, params System.Type[] components)
        {
            var child = new GameObject(name, components);
            child.transform.SetParent(parent.transform, false);
            return child;
        }

        static string Save(GameObject root)
        {
            string path = Folder + "/" + root.name + ".prefab";
            PrefabUtility.SaveAsPrefabAsset(root, path);
            Object.DestroyImmediate(root);
            return path;
        }

        static JObject BoundsOf(string prefab, string args = "")
        {
            return (JObject)Export("PrefabExport", prefab, args)["Bounds"];
        }

        static Vector3 Vector(JToken array)
        {
            return new Vector3((float)array[0], (float)array[1], (float)array[2]);
        }

        static void AssertBox(Vector3 size, Vector3 center, JToken box, string what)
        {
            Assert.IsNotNull(box, what + ": no box");
            string text = what + " " + box.ToString(Newtonsoft.Json.Formatting.None) + ", expected size " + size.ToString("F4") + " center " + center.ToString("F4");
            Assert.Less((Vector(box["Size"]) - size).magnitude, Near, text);
            Assert.Less((Vector(box["Center"]) - center).magnitude, Near, text);
        }

        // The box Unity gives the prefab placed at position 0: of its renderers, or of its colliders.
        static Bounds InScene(string prefab, bool colliders)
        {
            var placed = (GameObject)Object.Instantiate(AssetDatabase.LoadMainAssetAtPath(prefab));
            try
            {
                placed.transform.position = Vector3.zero;
                placed.SetActive(true);
                Physics.SyncTransforms();
                Physics2D.SyncTransforms();
                Bounds[] all = colliders
                    ? placed.GetComponentsInChildren<Collider>().Where(c => c.enabled && !c.isTrigger).Select(c => c.bounds)
                        .Concat(placed.GetComponentsInChildren<Collider2D>().Where(c => c.enabled && !c.isTrigger).Select(c => c.bounds)).ToArray()
                    : placed.GetComponentsInChildren<Renderer>().Where(r => r.enabled).Select(r => r.bounds).ToArray();
                Assert.IsNotEmpty(all, prefab + " has nothing to measure");
                Bounds box = all[0];
                foreach (Bounds b in all.Skip(1))
                {
                    box.Encapsulate(b);
                }
                return box;
            }
            finally
            {
                Object.DestroyImmediate(placed);
            }
        }

        static void AssertAsInScene(string prefab, bool colliders, float grow = 0)
        {
            JObject bounds = BoundsOf(prefab);
            Assert.IsNotNull(bounds, prefab + " has no Bounds");
            Bounds unity = InScene(prefab, colliders);
            AssertBox(unity.size + new Vector3(grow, grow, 0) * 2, unity.center, colliders ? bounds["Colliders"] : bounds, prefab);
        }

        [Test]
        public void AScaledCubeOffItsPivotIsMeasuredFromThePivot()
        {
            var root = new GameObject("Post");
            root.transform.position = new Vector3(10, 20, 30);
            GameObject cube = Cube("Body", root);
            cube.transform.localPosition = new Vector3(0, 1, 0.5f);
            cube.transform.localScale = new Vector3(2, 3, 4);
            string prefab = Save(root);
            JObject bounds = BoundsOf(prefab);
            AssertBox(new Vector3(2, 3, 4), new Vector3(0, 1, 0.5f), bounds, prefab);
            Assert.IsNull(bounds["Colliders"]);
            AssertAsInScene(prefab, false);
        }

        [Test]
        public void ARotatedAndNestedShapeIsTheBoxUnityDraws()
        {
            var root = new GameObject("Turned");
            root.transform.rotation = Quaternion.Euler(0, 45, 0);
            root.transform.localScale = new Vector3(2, 1, 3);
            GameObject arm = Child(root, "Arm");
            arm.transform.localPosition = new Vector3(1, 2, 3);
            arm.transform.localRotation = Quaternion.Euler(30, 0, 60);
            Cube("Hand", arm).transform.localPosition = new Vector3(0, 0, 2);
            AssertAsInScene(Save(root), false);
        }

        [Test]
        public void AVariantThatChangesTheScaleHasItsOwnSize()
        {
            var root = new GameObject("Base");
            Cube("Body", root);
            string basePrefab = Save(root);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadMainAssetAtPath(basePrefab));
            instance.transform.localScale = new Vector3(3, 3, 3);
            instance.name = "Big";
            string variant = Save(instance);
            AssertBox(Vector3.one, Vector3.zero, BoundsOf(basePrefab), basePrefab);
            AssertBox(new Vector3(3, 3, 3), Vector3.zero, BoundsOf(variant), variant);
        }

        [Test]
        public void HiddenPartsAreLeftOutAndAnInactiveRootCounts()
        {
            var root = new GameObject("Pooled");
            Cube("Body", root);
            GameObject off = Cube("Off", root);
            off.transform.localPosition = new Vector3(10, 0, 0);
            off.SetActive(false);
            GameObject under = Child(root, "OffParent");
            Cube("Under", under).transform.localPosition = new Vector3(0, 10, 0);
            under.SetActive(false);
            GameObject unseen = Cube("Unseen", root);
            unseen.transform.localPosition = new Vector3(0, 0, 10);
            unseen.GetComponent<Renderer>().enabled = false;
            root.SetActive(false);
            AssertBox(Vector3.one, Vector3.zero, BoundsOf(Save(root)), "Pooled");
        }

        [Test]
        public void WhatHasNoFixedSizeIsLeftOutAndNothingGivesNoBlock()
        {
            var empty = new GameObject("Empty");
            Child(empty, "Sparks", typeof(ParticleSystem)).transform.localPosition = new Vector3(5, 0, 0);
            Child(empty, "Line", typeof(LineRenderer));
            Child(empty, "Label", typeof(TextMesh));
            Child(empty, "Panel", typeof(RectTransform), typeof(MeshFilter), typeof(MeshRenderer)).GetComponent<MeshFilter>().sharedMesh =
                Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            string path = Save(empty);
            Assert.IsNull(Export("PrefabExport", path)["Bounds"], "a prefab with nothing of a fixed size");
            var full = new GameObject("Full");
            Cube("Body", full);
            Child(full, "Sparks", typeof(ParticleSystem)).transform.localPosition = new Vector3(5, 0, 0);
            AssertBox(Vector3.one, Vector3.zero, BoundsOf(Save(full)), "Full");
        }

        [Test]
        public void ASubtreeIsMeasuredFromItsOwnPivotInThePrefabsAxes()
        {
            var root = new GameObject("Cart");
            root.transform.position = new Vector3(4, 0, 0);
            Cube("Body", root).transform.localScale = new Vector3(5, 5, 5);
            GameObject wheel = Child(root, "Wheel");
            wheel.transform.localPosition = new Vector3(3, 0, 0);
            wheel.transform.localRotation = Quaternion.Euler(0, 90, 0);
            GameObject tyre = Cube("Tyre", wheel);
            tyre.transform.localPosition = new Vector3(0, 0, 1);
            tyre.transform.localScale = new Vector3(1, 1, 2);
            wheel.SetActive(false);
            // Asked for by name, an inactive part counts as an inactive root does.
            AssertBox(new Vector3(2, 1, 1), new Vector3(1, 0, 0), BoundsOf(Save(root), "-subtree=Cart/Wheel"), "Cart/Wheel");
        }

        [Test]
        public void TriggersAndDisabledCollidersAreLeftOutAndCollidersAloneMakeABlock()
        {
            var root = new GameObject("Zone");
            Child(root, "Wall", typeof(BoxCollider)).GetComponent<BoxCollider>().size = new Vector3(1, 2, 3);
            Child(root, "Area", typeof(SphereCollider)).GetComponent<SphereCollider>().radius = 20;
            root.GetComponentInChildren<SphereCollider>().isTrigger = true;
            Child(root, "Off", typeof(BoxCollider)).GetComponent<BoxCollider>().size = new Vector3(30, 30, 30);
            root.transform.Find("Off").GetComponent<BoxCollider>().enabled = false;
            Child(root, "Hidden", typeof(BoxCollider)).GetComponent<BoxCollider>().size = new Vector3(30, 30, 30);
            root.transform.Find("Hidden").gameObject.SetActive(false);
            string path = Save(root);
            JObject bounds = BoundsOf(path);
            Assert.IsNotNull(bounds, "no Bounds");
            Assert.AreEqual(new[] { "Colliders" }, bounds.Properties().Select(p => p.Name).ToArray());
            AssertBox(new Vector3(1, 2, 3), Vector3.zero, bounds["Colliders"], path);
        }

        // One collider on a child of a turned and unevenly scaled root.
        static string Solid<T>(string name, System.Action<T> set, Quaternion childRotation) where T : Component
        {
            var root = new GameObject(name);
            root.transform.position = new Vector3(3, 4, 5);
            root.transform.rotation = Quaternion.Euler(20, 35, 50);
            root.transform.localScale = new Vector3(1.5f, 1.5f, 1.5f);
            GameObject part = Child(root, "Part");
            part.transform.localPosition = new Vector3(1, 0.5f, -1);
            part.transform.localRotation = childRotation;
            part.transform.localScale = new Vector3(2, 3, 0.5f);
            set(part.AddComponent<T>());
            return Save(root);
        }

        [Test]
        public void SolidCollidersAreTheBoxUnityGivesThem()
        {
            Quaternion straight = Quaternion.identity;
            AssertAsInScene(Solid<BoxCollider>("Box", c => { c.center = new Vector3(0.2f, 0.4f, 0.6f); c.size = new Vector3(1, -2, 3); }, straight), true);
            AssertAsInScene(Solid<SphereCollider>("Ball", c => { c.center = new Vector3(0.2f, 0.4f, 0.6f); c.radius = 0.7f; }, straight), true);
            for (int direction = 0; direction < 3; direction++)
            {
                int d = direction;
                AssertAsInScene(Solid<CapsuleCollider>("Capsule" + d, c => { c.direction = d; c.radius = 0.4f; c.height = 3; c.center = new Vector3(0, 1, 0); }, straight), true);
            }
            AssertAsInScene(Solid<CapsuleCollider>("Stub", c => { c.radius = 2; c.height = 1; }, Quaternion.Euler(0, 0, 40)), true);
            AssertAsInScene(Solid<CharacterController>("Walker", c => { c.center = new Vector3(0, 1, 0.5f); c.radius = 0.4f; c.height = 2; }, straight), true);
        }

        [Test]
        public void AMeshColliderIsTheBoxOfItsMesh()
        {
            var root = new GameObject("Hull");
            root.transform.localScale = new Vector3(2, 3, 4);
            Child(root, "Part", typeof(MeshCollider)).GetComponent<MeshCollider>().sharedMesh = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            AssertAsInScene(Save(root), true);
        }

        [Test]
        public void ATerrainColliderIgnoresRotationAndScale()
        {
            var data = new TerrainData { heightmapResolution = 33 };
            data.size = new Vector3(40, 8, 60);
            var heights = new float[33, 33];
            heights[10, 10] = 1;
            data.SetHeights(0, 0, heights);
            AssetDatabase.CreateAsset(data, Folder + "/Ground.asset");
            var root = new GameObject("Ground");
            root.transform.rotation = Quaternion.Euler(0, 45, 0);
            GameObject part = Child(root, "Part", typeof(TerrainCollider));
            part.transform.localPosition = new Vector3(1, 0, 0);
            part.transform.localScale = new Vector3(2, 2, 2);
            part.GetComponent<TerrainCollider>().terrainData = data;
            AssertAsInScene(Save(root), true);
        }

        static string Flat<T>(string name, System.Action<T> set, float turn = 30) where T : Collider2D
        {
            var root = new GameObject(name);
            root.transform.position = new Vector3(3, 4, 5);
            GameObject part = Child(root, "Part");
            part.transform.localPosition = new Vector3(1, 0.5f, 2);
            part.transform.localRotation = Quaternion.Euler(0, 0, turn);
            part.transform.localScale = new Vector3(2, 3, 1);
            set(part.AddComponent<T>());
            return Save(root);
        }

        [Test]
        public void FlatCollidersAreTheBoxUnityGivesThem()
        {
            AssertAsInScene(Flat<BoxCollider2D>("Box2", c => { c.offset = new Vector2(0.5f, 1); c.size = new Vector2(1, 2); }), true);
            // Collider2D.bounds leaves the edge radius out, physics does not: the next test.
            AssertAsInScene(Flat<BoxCollider2D>("Round", c => { c.size = new Vector2(1, 2); c.edgeRadius = 0.25f; }), true, 0.25f);
            AssertAsInScene(Flat<CircleCollider2D>("Disc", c => { c.offset = new Vector2(0.5f, 1); c.radius = 0.7f; }), true);
            AssertAsInScene(Flat<CapsuleCollider2D>("Pill", c => { c.offset = new Vector2(0.5f, 1); c.size = new Vector2(1, 3); }), true);
            AssertAsInScene(Flat<CapsuleCollider2D>("Flatpill", c => { c.size = new Vector2(3, 1); c.direction = CapsuleDirection2D.Horizontal; }), true);
            AssertAsInScene(Flat<PolygonCollider2D>("Shape", c => { c.offset = new Vector2(1, 0); c.points = new[] { new Vector2(0, 0), new Vector2(2, 0), new Vector2(0, 1) }; }), true);
            AssertAsInScene(Flat<EdgeCollider2D>("Edge", c => { c.points = new[] { new Vector2(0, 0), new Vector2(2, 1) }; c.edgeRadius = 0.1f; }), true, 0.1f);
        }

        // The edge radius is in metres, unscaled, and solid.
        [Test]
        public void TheEdgeRadiusOfAFlatColliderIsPartOfIt()
        {
            var root = new GameObject("Soft");
            root.transform.localScale = new Vector3(2, 3, 1);
            var square = root.AddComponent<BoxCollider2D>();
            square.size = new Vector2(1, 2);
            square.edgeRadius = 0.25f;
            Physics2D.SyncTransforms();
            Assert.IsTrue(square.OverlapPoint(new Vector2(1.2f, 0)), "0.2 beyond the side");
            Assert.IsFalse(square.OverlapPoint(new Vector2(1.4f, 0)), "0.4 beyond the side");
            AssertBox(new Vector3(2.5f, 6.5f, 0), Vector3.zero, BoundsOf(Save(root))["Colliders"], "Soft");
        }

        [Test]
        public void ASkinnedMeshIsMeasuredThroughItsRootBone()
        {
            var root = new GameObject("Skinned");
            GameObject bone = Child(root, "Bone");
            bone.transform.localPosition = new Vector3(0, 2, 0);
            bone.transform.localRotation = Quaternion.Euler(0, 0, 30);
            bone.transform.localScale = new Vector3(2, 2, 2);
            var skin = Child(root, "Skin").AddComponent<SkinnedMeshRenderer>();
            skin.sharedMesh = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            skin.rootBone = bone.transform;
            skin.localBounds = new Bounds(new Vector3(0, 1, 0), new Vector3(1, 2, 3));
            AssertAsInScene(Save(root), false);
        }

        [Test]
        public void SpritesAreMeasuredAsTheyAreDrawn()
        {
            string png = Folder + "/Tile.png";
            var texture = new Texture2D(32, 16);
            File.WriteAllBytes(Absolute(png), texture.EncodeToPNG());
            Object.DestroyImmediate(texture);
            AssetDatabase.ImportAsset(png);
            var importer = (TextureImporter)AssetImporter.GetAtPath(png);
            importer.textureType = TextureImporterType.Sprite;
            var settings = new TextureImporterSettings();
            importer.ReadTextureSettings(settings);
            settings.spriteMode = 1;
            settings.spritePixelsPerUnit = 16;
            settings.spriteAlignment = (int)SpriteAlignment.BottomLeft;
            settings.spriteMeshType = SpriteMeshType.FullRect;
            importer.SetTextureSettings(settings);
            importer.SaveAndReimport();
            var sprite = AssetDatabase.LoadAssetAtPath<Sprite>(png);
            foreach (SpriteDrawMode mode in new[] { SpriteDrawMode.Simple, SpriteDrawMode.Sliced, SpriteDrawMode.Tiled })
            {
                var root = new GameObject(mode.ToString());
                var picture = Child(root, "Picture").AddComponent<SpriteRenderer>();
                picture.sprite = sprite;
                picture.drawMode = mode;
                picture.size = new Vector2(5, 3);
                picture.flipX = mode == SpriteDrawMode.Simple;
                picture.transform.localRotation = Quaternion.Euler(0, 0, 20);
                AssertAsInScene(Save(root), false);
            }
        }

        // An FBX in centimetres (Unity's file scale 0.01): a box of 200 by 100 by 300, its node 50 to the side.
        static string NewBoxModel()
        {
            const string fbx = @"; FBX 7.4.0 project file
FBXHeaderExtension:  {
    FBXHeaderVersion: 1003
    FBXVersion: 7400
}
GlobalSettings:  {
    Version: 1000
    Properties70:  {
        P: ""UpAxis"", ""int"", ""Integer"", """",1
        P: ""UpAxisSign"", ""int"", ""Integer"", """",1
        P: ""FrontAxis"", ""int"", ""Integer"", """",2
        P: ""FrontAxisSign"", ""int"", ""Integer"", """",1
        P: ""CoordAxis"", ""int"", ""Integer"", """",0
        P: ""CoordAxisSign"", ""int"", ""Integer"", """",1
        P: ""UnitScaleFactor"", ""double"", ""Number"", """",1
    }
}
Definitions:  {
    Version: 100
    Count: 3
    ObjectType: ""Model"" {
        Count: 2
    }
    ObjectType: ""Geometry"" {
        Count: 1
    }
}
Objects:  {
    Geometry: 1000, ""Geometry::Block"", ""Mesh"" {
        Vertices: *24 {
            a: 0,0,0,200,0,0,0,100,0,200,100,0,0,0,300,200,0,300,0,100,300,200,100,300
        }
        PolygonVertexIndex: *12 {
            a: 0,1,-3,3,5,-5,6,7,-2,2,4,-8
        }
        GeometryVersion: 124
    }
    Model: 2000, ""Model::Box"", ""Mesh"" {
        Version: 232
        Properties70:  {
            P: ""Lcl Translation"", ""Lcl Translation"", """", ""A"",50,0,0
        }
    }
    Model: 3000, ""Model::Pin"", ""Null"" {
        Version: 232
    }
}
Connections:  {
    C: ""OO"",2000,0
    C: ""OO"",3000,0
    C: ""OO"",1000,2000
}
";
            string path = Folder + "/Block.fbx";
            File.WriteAllText(Absolute(path), fbx);
            AssetDatabase.ImportAsset(path);
            return path;
        }

        [Test]
        public void AModelAndItsMeshesSayHowBigTheyAre()
        {
            string model = NewBoxModel();
            Assert.AreEqual(0.01f, ((ModelImporter)AssetImporter.GetAtPath(model)).fileScale);
            JToken summary = Export("ImporterExport", model)["Summary"];
            // Unity mirrors X. The file's unit is applied to the mesh and to the node's position.
            Assert.IsNotNull(summary["Bounds"], summary["Meshes"] + " " + string.Join(", ", ((GameObject)AssetDatabase.LoadMainAssetAtPath(model)).GetComponentsInChildren<Component>().Select(c => c.name + ":" + c.GetType().Name).ToArray()));
AssertBox(new Vector3(2, 1, 3), new Vector3(-1.5f, 0.5f, 1.5f), summary["Bounds"], "model");
            AssertBox(new Vector3(2, 1, 3), new Vector3(-1, 0.5f, 1.5f), summary["Meshes"].Single()["Bounds"], "mesh");
            Bounds unity = InScene(model, false);
            AssertBox(unity.size, unity.center, summary["Bounds"], "model in a scene");
            AssertBox(unity.size, unity.center, BoundsOf(model), "model as a prefab");
        }
    }
}
