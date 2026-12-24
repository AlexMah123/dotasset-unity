using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace DotAsset
{
    // The sprites of a sheet by name, for EditImporter's Texture.Sprites and ImporterExport's Summary.
    // A prefab references a sprite by its id. A name the sheet has keeps its ids, whatever its place in the list.
    public static class SpriteSheet
    {
        const string SpritesPath = "m_SpriteSheet.m_Sprites";
        const string Shape = "expects a list of {\"Name\", \"Rect\", ...} or {\"Grid\": {\"CellSize\" or \"Count\"}, \"Name\", \"Pivot\"}";

        // SpriteAlignment's pivots in its order, 9 (custom) reads m_Pivot.
        static readonly Vector2[] Pivots =
        {
            new Vector2(0.5f, 0.5f), new Vector2(0, 1), new Vector2(0.5f, 1), new Vector2(1, 1), new Vector2(0, 0.5f),
            new Vector2(1, 0.5f), new Vector2(0, 0), new Vector2(0.5f, 0), new Vector2(1, 0),
        };

        // One sprite of the spec. A null array was not given.
        sealed class Entry
        {
            public string Name;
            public string OldName;
            public float[] Rect;
            public float[] Pivot;
            public float[] Border;
        }

        // A sprite the sheet has.
        sealed class Existing
        {
            public string Name;
            public long Id;
            public JObject Shown;
        }

        // The spec form of every sprite, without ids, so it feeds back.
        public static JArray Read(TextureImporter importer)
        {
            SerializedProperty sprites = new SerializedObject(importer).FindProperty(SpritesPath);
            return new JArray(Elements(sprites).Select(s => (object)Show(s)).ToArray());
        }

        // The message for a value of another shape or with an unknown key, checked before any target is written.
        public static string CheckShape(JToken spec)
        {
            var list = spec as JArray;
            if (list != null)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    string error = list[i] is JObject
                        ? Json.UnknownKeys(list[i], "Name", "OldName", "Rect", "Pivot", "Border")
                        : ValueCodec.Show(list[i]) + " is not an object";
                    if (error != null)
                    {
                        return "[" + i + "]: " + error;
                    }
                }
                return null;
            }
            if (!(spec is JObject))
            {
                return ": " + Shape;
            }
            string strays = Json.UnknownKeys(spec, "Grid", "Name", "Pivot");
            if (strays != null)
            {
                return ": " + strays;
            }
            JToken grid = Json.Get(spec, "Grid");
            if (!(grid is JObject))
            {
                return ": " + Shape;
            }
            strays = Json.UnknownKeys(grid, "CellSize", "Count", "Offset", "Padding");
            return strays == null ? null : ".Grid: " + strays;
        }

        // Replaces the sheet's sprites, call it after the typed settings: a typed setter may overwrite the list.
        // Returns the error or null. Changes get one entry per sprite, gone the names that disappear.
        public static string Apply(TextureImporter importer, JToken spec, List<JObject> changes, List<string> gone)
        {
            try
            {
                return Write(importer, spec, changes, gone);
            }
            catch (SpecValueException e)
            {
                return e.Message;
            }
        }

        static string Write(TextureImporter importer, JToken spec, List<JObject> changes, List<string> gone)
        {
            if (importer.textureType != TextureImporterType.Sprite || importer.spriteImportMode != SpriteImportMode.Multiple)
            {
                return "needs \"TextureType\": \"Sprite\" and \"SpriteMode\": \"Multiple\", the texture is "
                    + importer.textureType + ", " + importer.spriteImportMode;
            }
            int width, height;
            importer.GetSourceTextureWidthAndHeight(out width, out height);
            string error;
            List<Entry> entries = spec is JArray ? ReadList((JArray)spec, out error)
                : ReadGrid(spec, Path.GetFileNameWithoutExtension(importer.assetPath), width, height, out error);
            if (error != null)
            {
                return error;
            }

            var so = new SerializedObject(importer);
            SerializedProperty sprites = so.FindProperty(SpritesPath);
            List<Existing> before = Elements(sprites).Select(s => new Existing
            {
                Name = Name(s),
                Id = s.FindPropertyRelative("m_InternalID").longValue,
                Shown = Show(s),
            }).ToList();
            List<Existing> sources;
            error = Match(entries, before, out sources) ?? CheckRects(entries, sources, width, height);
            if (error != null)
            {
                return error;
            }

            Arrange(importer, so, sprites, before, sources);
            var taken = new HashSet<long>(before.Select(b => b.Id)) { 0 };
            var used = new HashSet<long>();
            var found = new List<JObject>();
            for (int i = 0; i < entries.Count; i++)
            {
                SerializedProperty sprite = sprites.GetArrayElementAtIndex(i);
                Existing source = sources[i];
                Fill(sprite, entries[i], source == null);
                JObject shown = Show(sprite);
                string property = "Texture.Sprites." + entries[i].Name;
                if (source == null || !JToken.DeepEquals(source.Shown, shown))
                {
                    found.Add(Change(property, source == null ? (JToken)JValue.CreateNull() : source.Shown, shown));
                }
                SetIds(importer, sprite, source, property, taken, used, found);
            }
            foreach (Existing old in before.Where(b => !sources.Contains(b)))
            {
                found.Add(Change("Texture.Sprites." + old.Name, old.Shown, JValue.CreateNull()));
                gone.Add(old.Name);
            }
            List<Existing> kept = sources.Where(s => s != null).ToList();
            List<Existing> inOrder = before.Where(b => kept.Contains(b)).ToList();
            if (!kept.SequenceEqual(inOrder))
            {
                found.Add(Change("Texture.Sprites", new JArray(before.Select(b => (object)b.Name).ToArray()),
                    new JArray(entries.Select(e => (object)e.Name).ToArray())));
            }
            if (found.Count == 0)
            {
                return null;
            }
            RebuildTables(so, sprites);
            so.ApplyModifiedPropertiesWithoutUndo();
            changes.AddRange(found);
            return null;
        }

        static List<Entry> ReadList(JArray list, out string error)
        {
            error = null;
            var entries = new List<Entry>();
            for (int i = 0; i < list.Count; i++)
            {
                var entry = new Entry { Name = Json.Str(list[i], "Name"), OldName = Json.Str(list[i], "OldName") };
                if (string.IsNullOrEmpty(entry.Name))
                {
                    error = "[" + i + "] needs a Name";
                    return null;
                }
                if (entries.Any(e => e.Name == entry.Name))
                {
                    error = "'" + entry.Name + "' is in the list twice";
                    return null;
                }
                try
                {
                    ValueCodec.Floats(list[i], "Rect", 4, out entry.Rect);
                    ValueCodec.Floats(list[i], "Pivot", 2, out entry.Pivot);
                    ValueCodec.Floats(list[i], "Border", 4, out entry.Border);
                }
                catch (SpecValueException e)
                {
                    error = "'" + entry.Name + "' " + e.Message;
                    return null;
                }
                entries.Add(entry);
            }
            return entries;
        }

        // Cells from the top left, row by row. Only whole cells count.
        static List<Entry> ReadGrid(JToken spec, string file, int width, int height, out string error)
        {
            JObject grid = Json.Obj(spec, "Grid");
            string name = Json.Str(spec, "Name", file + "_{0}");
            float[] pivot;
            ValueCodec.Floats(spec, "Pivot", 2, out pivot);
            int[] offset = Pair(grid, "Offset", 0) ?? new[] { 0, 0 };
            int[] padding = Pair(grid, "Padding", 0) ?? new[] { 0, 0 };
            int[] cell = Pair(grid, "CellSize", 1);
            int[] count = Pair(grid, "Count", 1);
            error = null;
            if ((cell == null) == (count == null))
            {
                error = "Grid takes either CellSize or Count";
                return null;
            }
            if (!name.Contains("{0}"))
            {
                error = "Name '" + name + "' needs {0}, the number of the cell";
                return null;
            }
            var room = new[] { width - offset[0], height - offset[1] };
            if (cell == null)
            {
                cell = new[] { 0, 1 }.Select(i => (int)((room[i] - (long)padding[i] * (count[i] - 1)) / count[i])).ToArray();
            }
            else
            {
                count = new[] { 0, 1 }.Select(i => (int)((room[i] + (long)padding[i]) / ((long)cell[i] + padding[i]))).ToArray();
            }
            if (cell.Any(c => c < 1) || count.Any(c => c < 1))
            {
                error = "no whole cell fits into the image, " + width + " x " + height;
                return null;
            }
            var entries = new List<Entry>();
            for (int row = 0; row < count[1]; row++)
            {
                for (int column = 0; column < count[0]; column++)
                {
                    entries.Add(new Entry
                    {
                        Name = name.Replace("{0}", entries.Count.ToString()),
                        Pivot = pivot,
                        Rect = new float[]
                        {
                            offset[0] + column * (cell[0] + padding[0]),
                            height - offset[1] - row * (cell[1] + padding[1]) - cell[1],
                            cell[0], cell[1],
                        },
                    });
                }
            }
            return entries;
        }

        // Two whole numbers of at least min, null when the key is absent.
        static int[] Pair(JObject grid, string key, int min)
        {
            float[] values;
            if (!ValueCodec.Floats(grid, key, 2, out values))
            {
                return null;
            }
            if (values.Any(v => v < min || v > 65536 || v != Mathf.Floor(v)))
            {
                throw new SpecValueException("Grid." + key + ": " + ValueCodec.Show(Json.Get(grid, key)) + " is not two whole numbers from " + min);
            }
            return values.Select(v => (int)v).ToArray();
        }

        // The sprite each entry continues, null for a new one.
        static string Match(List<Entry> entries, List<Existing> before, out List<Existing> sources)
        {
            sources = new List<Existing>();
            foreach (Entry entry in entries)
            {
                string from = entry.Name;
                if (entry.OldName != null && entry.OldName != entry.Name)
                {
                    bool hasOld = before.Any(b => b.Name == entry.OldName);
                    bool hasNew = before.Any(b => b.Name == entry.Name);
                    if (!hasOld && !hasNew)
                    {
                        return "OldName: the sheet has no sprite '" + entry.OldName + "'";
                    }
                    if (hasOld && hasNew)
                    {
                        return "'" + entry.Name + "' is in the sheet already, it cannot take over '" + entry.OldName
                            + "'. Rename through a free name, in two runs";
                    }
                    // Without the old name the rename is done already, by an earlier run of this spec.
                    from = hasOld ? entry.OldName : entry.Name;
                }
                List<Existing> named = before.Where(b => b.Name == from).ToList();
                if (named.Count > 1)
                {
                    return "the sheet has " + named.Count + " sprites named '" + from + "', rename them through the raw list in Properties first";
                }
                if (named.Count == 1 && sources.Contains(named[0]))
                {
                    return "'" + from + "' is used twice, as a Name or an OldName";
                }
                sources.Add(named.FirstOrDefault());
            }
            return null;
        }

        static string CheckRects(List<Entry> entries, List<Existing> sources, int width, int height)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                float[] r = entries[i].Rect;
                if (r == null && sources[i] == null)
                {
                    return "'" + entries[i].Name + "' is new and needs a Rect";
                }
                if (r == null)
                {
                    ValueCodec.Floats(sources[i].Shown, "Rect", 4, out r);
                }
                string shown = "'" + entries[i].Name + "': Rect [" + string.Join(", ", r.Select(v => Json.F(v).ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()) + "]";
                if (r[2] <= 0 || r[3] <= 0)
                {
                    return shown + " has no size";
                }
                if (r[0] < 0 || r[1] < 0 || r[0] + r[2] > width || r[1] + r[3] > height)
                {
                    return shown + " is outside the image, " + width + " x " + height + " as Unity imported it";
                }
            }
            return null;
        }

        // Moves the kept elements to their new places with all they hold, and puts blank ones between them.
        static void Arrange(TextureImporter importer, SerializedObject so, SerializedProperty sprites, List<Existing> before, List<Existing> sources)
        {
            // An inserted element is a copy of its neighbour, outline and bones included. Blank ones come from a
            // list grown from nothing, which is never applied.
            var scratch = new SerializedObject(importer);
            SerializedProperty blank = scratch.FindProperty(SpritesPath);
            blank.ClearArray();
            blank.arraySize = sources.Count;

            var order = new List<Existing>(before);
            for (int i = 0; i < sources.Count; i++)
            {
                if (sources[i] == null)
                {
                    sprites.InsertArrayElementAtIndex(i);
                    order.Insert(i, null);
                    so.CopyFromSerializedProperty(blank.GetArrayElementAtIndex(i));
                    continue;
                }
                int at = order.IndexOf(sources[i], i);
                if (at != i)
                {
                    sprites.MoveArrayElement(at, i);
                    order.RemoveAt(at);
                    order.Insert(i, sources[i]);
                }
            }
            sprites.arraySize = sources.Count;
        }

        static void Fill(SerializedProperty sprite, Entry entry, bool isNew)
        {
            sprite.FindPropertyRelative("m_Name").stringValue = entry.Name;
            if (entry.Rect != null)
            {
                sprite.FindPropertyRelative("m_Rect").rectValue = new Rect(entry.Rect[0], entry.Rect[1], entry.Rect[2], entry.Rect[3]);
            }
            if (isNew)
            {
                sprite.FindPropertyRelative("m_Pivot").vector2Value = Pivots[0];
            }
            // A pivot that is there already keeps its alignment name.
            if (entry.Pivot != null && Pivot(sprite) != new Vector2(entry.Pivot[0], entry.Pivot[1]))
            {
                sprite.FindPropertyRelative("m_Alignment").intValue = (int)SpriteAlignment.Custom;
                sprite.FindPropertyRelative("m_Pivot").vector2Value = new Vector2(entry.Pivot[0], entry.Pivot[1]);
            }
            if (entry.Border != null)
            {
                sprite.FindPropertyRelative("m_Border").vector4Value = new Vector4(entry.Border[0], entry.Border[1], entry.Border[2], entry.Border[3]);
            }
        }

        // A kept sprite keeps its ids. A new one gets its own, and so does one that shares an id with a sprite before it.
        static void SetIds(TextureImporter importer, SerializedProperty sprite, Existing source, string property,
            HashSet<long> taken, HashSet<long> used, List<JObject> found)
        {
            SerializedProperty id = sprite.FindPropertyRelative("m_InternalID");
            SerializedProperty spriteId = sprite.FindPropertyRelative("m_SpriteID");
            long value = source == null ? 0 : source.Id;
            if (source != null && value == 0)
            {
                // A .meta from before Unity wrote ids: the imported sprite has the one references use.
                value = ImportedId(importer, source.Name);
            }
            bool shared = value != 0 && !used.Add(value);
            if (value == 0 || shared)
            {
                do
                {
                    value = BitConverter.ToInt64(Guid.NewGuid().ToByteArray(), 8) ^ BitConverter.ToInt64(Guid.NewGuid().ToByteArray(), 0);
                }
                while (!taken.Add(value));
                used.Add(value);
                spriteId.stringValue = Guid.NewGuid().ToString("N");
            }
            if (shared)
            {
                found.Add(Change(property + ".m_InternalID", ValueCodec.Whole(source.Id), ValueCodec.Whole(value)));
            }
            id.longValue = value;
            if (string.IsNullOrEmpty(spriteId.stringValue))
            {
                spriteId.stringValue = Guid.NewGuid().ToString("N");
            }
        }

        static long ImportedId(TextureImporter importer, string name)
        {
            foreach (Sprite sprite in AssetDatabase.LoadAllAssetsAtPath(importer.assetPath).OfType<Sprite>().Where(s => s.name == name))
            {
                string guid;
                long id;
                if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(sprite, out guid, out id))
                {
                    return id;
                }
            }
            return 0;
        }

        // Name -> id from the list alone, otherwise the names that are gone stay in the .meta.
        static void RebuildTables(SerializedObject so, SerializedProperty sprites)
        {
            var names = new Dictionary<long, string>();
            foreach (SerializedProperty sprite in Elements(sprites))
            {
                names[sprite.FindPropertyRelative("m_InternalID").longValue] = Name(sprite);
            }
            SerializedProperty table = so.FindProperty("m_SpriteSheet.m_NameFileIdTable");
            if (table != null)
            {
                table.ClearArray();
                table.arraySize = names.Count;
                int i = 0;
                foreach (var pair in names.OrderBy(n => n.Value, StringComparer.Ordinal))
                {
                    SerializedProperty row = table.GetArrayElementAtIndex(i++);
                    row.FindPropertyRelative("first").stringValue = pair.Value;
                    row.FindPropertyRelative("second").longValue = pair.Key;
                }
            }
            // {class id, id} -> name, filled by older versions. 213 is Sprite.
            SerializedProperty older = so.FindProperty("m_InternalIDToNameTable");
            for (int i = older == null ? -1 : older.arraySize - 1; i >= 0; i--)
            {
                SerializedProperty row = older.GetArrayElementAtIndex(i);
                if (row.FindPropertyRelative("first.first").intValue != 213)
                {
                    continue;
                }
                string name;
                if (names.TryGetValue(row.FindPropertyRelative("first.second").longValue, out name))
                {
                    row.FindPropertyRelative("second").stringValue = name;
                }
                else
                {
                    older.DeleteArrayElementAtIndex(i);
                }
            }
        }

        static IEnumerable<SerializedProperty> Elements(SerializedProperty sprites)
        {
            for (int i = 0; sprites != null && i < sprites.arraySize; i++)
            {
                yield return sprites.GetArrayElementAtIndex(i);
            }
        }

        static string Name(SerializedProperty sprite)
        {
            return sprite.FindPropertyRelative("m_Name").stringValue;
        }

        static Vector2 Pivot(SerializedProperty sprite)
        {
            int alignment = sprite.FindPropertyRelative("m_Alignment").intValue;
            return alignment >= 0 && alignment < Pivots.Length ? Pivots[alignment] : sprite.FindPropertyRelative("m_Pivot").vector2Value;
        }

        static JObject Show(SerializedProperty sprite)
        {
            Rect rect = sprite.FindPropertyRelative("m_Rect").rectValue;
            Vector2 pivot = Pivot(sprite);
            Vector4 border = sprite.FindPropertyRelative("m_Border").vector4Value;
            return new JObject
            {
                ["Name"] = Name(sprite),
                ["Rect"] = Json.Array(rect.x, rect.y, rect.width, rect.height),
                ["Pivot"] = Json.Array(pivot.x, pivot.y),
                ["Border"] = Json.Array(border.x, border.y, border.z, border.w),
            };
        }

        static JObject Change(string property, JToken before, JToken after)
        {
            return new JObject { ["Property"] = property, ["Before"] = before, ["After"] = after };
        }
    }
}
