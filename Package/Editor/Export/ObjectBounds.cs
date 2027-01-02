using Newtonsoft.Json.Linq;
using UnityEngine;

namespace DotAsset
{
    // How big a GameObject with everything below it is, in metres: the box around what it draws and the box around its
    // solid colliders, both with the center measured from its own pivot, in the world's axes as the object stands.
    // Every number comes from the components' own values, so it works on an asset and on loaded prefab contents,
    // where Collider.bounds is empty.
    // The GameObject itself and its parents count as active, a pooled prefab is saved inactive and still has a size.
    // Documentation~/Export.md
    internal static class ObjectBounds
    {
        sealed class Box
        {
            readonly Vector3 pivot;
            Vector3 min, max;
            bool any;

            public Box(Vector3 pivot)
            {
                this.pivot = pivot;
            }

            public void Add(Vector3 point)
            {
                Vector3 p = point - pivot;
                min = any ? Vector3.Min(min, p) : p;
                max = any ? Vector3.Max(max, p) : p;
                any = true;
            }

            // A ball around a point, the round part of spheres and capsules.
            public void Add(Vector3 point, float radius)
            {
                Add(point - Vector3.one * radius);
                Add(point + Vector3.one * radius);
            }

            public void Add(Matrix4x4 matrix, Bounds local)
            {
                for (int i = 0; i < 8; i++)
                {
                    var corner = new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1);
                    Add(matrix.MultiplyPoint3x4(local.center + Vector3.Scale(local.extents, corner)));
                }
            }

            public JObject ToJson()
            {
                return any ? Of(new Bounds((min + max) * 0.5f, max - min)) : null;
            }
        }

        public static JObject Of(Bounds b)
        {
            return new JObject
            {
                ["Size"] = Json.Array(b.size.x, b.size.y, b.size.z),
                ["Center"] = Json.Array(b.center.x, b.center.y, b.center.z),
            };
        }

        // {"Size", "Center"} of the renderers, with "Colliders" inside it. Null when there is neither.
        public static JObject Of(GameObject go)
        {
            Transform top = go.transform;
            var drawn = new Box(top.position);
            foreach (Renderer renderer in go.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer.enabled && Active(renderer.transform, top))
                {
                    AddRenderer(drawn, renderer);
                }
            }
            var solid = new Box(top.position);
#if DA_PHYSICS
            foreach (Collider collider in go.GetComponentsInChildren<Collider>(true))
            {
                if (collider.enabled && !collider.isTrigger && Active(collider.transform, top))
                {
                    AddCollider(solid, collider);
                }
            }
#endif
#if DA_PHYSICS2D
            foreach (Collider2D collider in go.GetComponentsInChildren<Collider2D>(true))
            {
                if (collider.enabled && !collider.isTrigger && Active(collider.transform, top))
                {
                    AddCollider2D(solid, collider);
                }
            }
#endif
            JObject json = drawn.ToJson();
            JObject colliders = solid.ToJson();
            if (colliders != null)
            {
                json = json ?? new JObject();
                json["Colliders"] = colliders;
            }
            return json;
        }

        static bool Active(Transform t, Transform top)
        {
            for (; t != null && t != top; t = t.parent)
            {
                if (!t.gameObject.activeSelf)
                {
                    return false;
                }
            }
            return true;
        }

        // Particles, trails, lines and 3D text have no fixed size, UI is sized by its canvas.
        static void AddRenderer(Box box, Renderer renderer)
        {
            Transform t = renderer.transform;
            if (t is RectTransform)
            {
                return;
            }
            var skin = renderer as SkinnedMeshRenderer;
            if (skin != null)
            {
                if (skin.sharedMesh != null)
                {
                    box.Add((skin.rootBone != null ? skin.rootBone : t).localToWorldMatrix, skin.localBounds);
                }
                return;
            }
            var sprite = renderer as SpriteRenderer;
            if (sprite != null)
            {
                if (sprite.sprite != null)
                {
                    box.Add(t.localToWorldMatrix, sprite.localBounds);
                }
                return;
            }
            if (renderer is MeshRenderer)
            {
                var filter = renderer.GetComponent<MeshFilter>();
                if (filter != null && filter.sharedMesh != null && filter.sharedMesh.vertexCount > 0)
                {
                    box.Add(t.localToWorldMatrix, filter.sharedMesh.bounds);
                }
            }
        }

        static Vector3 Abs(Vector3 v)
        {
            return new Vector3(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));
        }

#if DA_PHYSICS
        // A type not named here, a WheelCollider for one, is left out.
        static void AddCollider(Box box, Collider collider)
        {
            Transform t = collider.transform;
            var cube = collider as BoxCollider;
            var ball = collider as SphereCollider;
            var capsule = collider as CapsuleCollider;
            var walker = collider as CharacterController;
            var mesh = collider as MeshCollider;
            if (cube != null)
            {
                box.Add(t.localToWorldMatrix, new Bounds(cube.center, Abs(cube.size)));
            }
            else if (ball != null)
            {
                // Unity keeps a sphere round: the largest of the three scales.
                Vector3 s = Abs(t.lossyScale);
                box.Add(t.TransformPoint(ball.center), ball.radius * Mathf.Max(s.x, s.y, s.z));
            }
            else if (capsule != null)
            {
                Vector3 axis = Vector3.zero;
                axis[capsule.direction] = 1;
                AddCapsule(box, t, capsule.center, t.rotation * axis, capsule.direction, capsule.radius, capsule.height);
            }
            else if (walker != null)
            {
                // A CharacterController stands upright however its object is turned.
                AddCapsule(box, t, walker.center, Vector3.up, 1, walker.radius, walker.height);
            }
            else if (mesh != null)
            {
                if (mesh.sharedMesh != null && mesh.sharedMesh.vertexCount > 0)
                {
                    box.Add(t.localToWorldMatrix, mesh.sharedMesh.bounds);
                }
            }
#if DA_TERRAIN
            else if (collider is TerrainCollider)
            {
                // Terrain ignores rotation and scale.
                TerrainData data = ((TerrainCollider)collider).terrainData;
                if (data != null)
                {
                    Bounds b = data.bounds;
                    box.Add(t.position + b.min);
                    box.Add(t.position + b.max);
                }
            }
#endif
        }

        // The radius takes the larger of the two other scales, the height the scale along the capsule.
        static void AddCapsule(Box box, Transform t, Vector3 center, Vector3 axis, int direction, float radius, float height)
        {
            Vector3 s = Abs(t.lossyScale);
            float r = radius * Mathf.Max(s[(direction + 1) % 3], s[(direction + 2) % 3]);
            float half = Mathf.Max(0, height * s[direction] * 0.5f - r);
            Vector3 middle = t.TransformPoint(center);
            box.Add(middle + axis * half, r);
            box.Add(middle - axis * half, r);
        }
#endif

#if DA_PHYSICS2D
        // 2D physics sees x and y alone, the box is flat at the object's z. A type not named here is left out.
        static void AddCollider2D(Box box, Collider2D collider)
        {
            Transform t = collider.transform;
            var square = collider as BoxCollider2D;
            var circle = collider as CircleCollider2D;
            var capsule = collider as CapsuleCollider2D;
            var polygon = collider as PolygonCollider2D;
            var edge = collider as EdgeCollider2D;
            var composite = collider as CompositeCollider2D;
            Vector3 s = Abs(t.lossyScale);
            Vector2 offset = collider.offset;
            if (square != null)
            {
                Vector2 h = square.size * 0.5f;
                foreach (var corner in new[] { new Vector2(-h.x, -h.y), new Vector2(h.x, -h.y), new Vector2(-h.x, h.y), new Vector2(h.x, h.y) })
                {
                    AddPoint(box, t, offset + corner, square.edgeRadius);
                }
            }
            else if (circle != null)
            {
                AddPoint(box, t, offset, circle.radius * Mathf.Max(s.x, s.y));
            }
            else if (capsule != null)
            {
                int along = capsule.direction == CapsuleDirection2D.Vertical ? 1 : 0;
                Vector2 size = new Vector2(Mathf.Abs(capsule.size.x) * s.x, Mathf.Abs(capsule.size.y) * s.y);
                float r = size[1 - along] * 0.5f;
                float half = Mathf.Max(0, size[along] * 0.5f - r);
                Vector3 axis = Quaternion.Euler(0, 0, t.eulerAngles.z) * (along == 1 ? Vector3.up : Vector3.right);
                Vector3 middle = t.TransformPoint(offset);
                AddFlat(box, t, middle + axis * half, r);
                AddFlat(box, t, middle - axis * half, r);
            }
            else if (polygon != null)
            {
                for (int i = 0; i < polygon.pathCount; i++)
                {
                    foreach (Vector2 point in polygon.GetPath(i))
                    {
                        AddPoint(box, t, offset + point, 0);
                    }
                }
            }
            else if (edge != null)
            {
                foreach (Vector2 point in edge.points)
                {
                    AddPoint(box, t, offset + point, edge.edgeRadius);
                }
            }
            else if (composite != null)
            {
                for (int i = 0; i < composite.pathCount; i++)
                {
                    var path = new Vector2[composite.GetPathPointCount(i)];
                    composite.GetPath(i, path);
                    foreach (Vector2 point in path)
                    {
                        AddPoint(box, t, offset + point, composite.edgeRadius);
                    }
                }
            }
        }

        static void AddPoint(Box box, Transform t, Vector2 local, float radius)
        {
            AddFlat(box, t, t.TransformPoint(local), radius);
        }

        static void AddFlat(Box box, Transform t, Vector3 world, float radius)
        {
            world.z = t.position.z;
            box.Add(world - new Vector3(radius, radius, 0));
            box.Add(world + new Vector3(radius, radius, 0));
        }
#endif
    }
}
