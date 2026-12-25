using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DotAsset
{
    // CreateAsset -rebuild: writes a newly built prefab over the one at the path, so that what was there before keeps its
    // local ID and the links to it hold.
    // Unity's own save over a prefab matches GameObjects by name alone, anywhere in the prefab: with two children named
    // Mesh, even in different parents, one gets the ID of the other or a new one. So the new prefab is saved in a
    // folder of its own first, where every ID is new, and its text gets the old IDs by path before it replaces the file.
    // A failure up to there leaves the old prefab untouched.
    internal static class PrefabRebuild
    {
        // Why the prefab at path cannot be built again, or null. Asked before anything is built.
        public static string Refused(RunContext ctx, string path)
        {
            var asset = AssetDatabase.LoadMainAssetAtPath(path) as GameObject;
            PrefabAssetType type = asset == null ? PrefabAssetType.NotAPrefab : PrefabUtility.GetPrefabAssetType(asset);
            if (type == PrefabAssetType.Model)
            {
                return path + " is a model, its hierarchy comes from the importer";
            }
            if (type == PrefabAssetType.Variant)
            {
                return path + " is a prefab variant, -rebuild would cut it off its base. Change it with EditPrefab";
            }
            if (type != PrefabAssetType.Regular)
            {
                return path + " is not an editable prefab";
            }
            return WriteTarget.Refused(ctx, path, true) ?? AssetScan.OpenInEditor(path);
        }

        // Writes root, built from the spec, over the prefab at path. changed is false when the file holds the same already.
        public static bool Save(RunContext ctx, GameObject root, string path, out bool changed, out string error)
        {
            changed = false;
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            // As the disk spells it: Unity names the root after the file.
            path = AssetDatabase.GetAssetPath(asset);
            string guid = AssetDatabase.AssetPathToGUID(path);
            string absolute = DotAssetPaths.Absolute(path);
            List<Part> before = Part.Of(asset);
            List<Part> built;
            string text;
            if (!SaveAside(root, Path.GetFileName(path), out text, out built, out error))
            {
                return false;
            }
            string holder = HolderOf(guid, text, new HashSet<string>());
            if (holder != null)
            {
                error = "a prefab cannot contain itself, " + holder + " holds an instance of it";
                return false;
            }
            if (!ctx.ReadyToSave(out error))
            {
                return false;
            }
            text = Sorted(WithOldIds(text, guid, before, built));
            if (Headers(text).GroupBy(h => h).Any(g => g.Count() > 1))
            {
                error = "two objects would get the same local ID";
                return false;
            }
            byte[] old;
            try
            {
                old = File.ReadAllBytes(absolute);
                if (Sorted(File.ReadAllText(absolute).Replace("\r\n", "\n")) == text)
                {
                    return true;
                }
                if (!RunContext.TryKeep(path, out error))
                {
                    return false;
                }
                DotAssetPaths.ReplaceText(absolute, text);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                error = e.Message;
                return false;
            }
            changed = true;
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (asset == null)
            {
                DotAssetPaths.ReplaceFile(absolute, tmp => File.WriteAllBytes(tmp, old));
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                error = "Unity could not import the new prefab, the old one is back";
                return false;
            }
            Report(ctx.Log, path, before, Part.Of(asset));
            return true;
        }

        // Saves root as a prefab of that file name in a folder that is gone again afterwards, and reads what Unity made.
        // The journal keeps none of it.
        static bool SaveAside(GameObject root, string file, out string text, out List<Part> built, out string error)
        {
            text = null;
            built = null;
            error = null;
            RunJournal journal = RunJournal.Current;
            RunJournal.Current = null;
            string folder = null;
            try
            {
                folder = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets", "DotAssetRebuild" + Guid.NewGuid().ToString("N")));
                if (string.IsNullOrEmpty(folder))
                {
                    error = "Unity could not make a folder under Assets to build the prefab in";
                    return false;
                }
                bool success;
                GameObject saved = PrefabUtility.SaveAsPrefabAsset(root, folder + "/" + file, out success);
                if (!success || saved == null)
                {
                    error = "Unity refused to save the new prefab";
                    return false;
                }
                text = File.ReadAllText(DotAssetPaths.Absolute(folder + "/" + file)).Replace("\r\n", "\n");
                built = Part.Of(saved);
                return true;
            }
            catch (Exception e)
            {
                error = "Unity could not save the new prefab: " + e.Message;
                return false;
            }
            finally
            {
                if (!string.IsNullOrEmpty(folder))
                {
                    AssetDatabase.DeleteAsset(folder);
                }
                RunJournal.Current = journal;
            }
        }

        // The prefab in text, or one nested in it at any depth, that holds an instance of the prefab guid. Null without one.
        // Unity refuses such a save, but not a file that says so.
        static string HolderOf(string guid, string text, HashSet<string> seen)
        {
            foreach (Match m in Regex.Matches(text, @"m_SourcePrefab:\s*\{fileID:\s*-?\d+,\s*guid:\s*([0-9a-f]{32})"))
            {
                string source = m.Groups[1].Value;
                if (source == guid)
                {
                    return "the spec";
                }
                string path = AssetDatabase.GUIDToAssetPath(source);
                if (!seen.Add(source) || !AssetScan.HasExtension(path, ".prefab"))
                {
                    continue;
                }
                string file = DotAssetPaths.Absolute(FileUtil.GetPhysicalPath(path));
                if (File.Exists(file) && HolderOf(guid, File.ReadAllText(file), seen) != null)
                {
                    return path;
                }
            }
            return null;
        }

        // One GameObject or component of a prefab. Key is its path with an index among same-named siblings, for a component
        // also its type and an index among those, so the same key means the same place in the old and the new prefab.
        sealed class Part
        {
            public string Key;
            // The parent, or a component's GameObject. Null for the root.
            public string Owner;
            // What shares the name or type, and so differs only by the index.
            public string Group;
            public string GroupLabel;
            public string Label;
            public long Id;
            // Comes from a nested prefab: its ID follows from the ID of the instance.
            public bool Nested;
            // Set on the root of a nested instance.
            public long Instance;
            public string Source;

            public static List<Part> Of(GameObject root)
            {
                var parts = new List<Part>();
                Add(root, "root", null, null, null, 0, parts);
                return parts;
            }

            static void Add(GameObject go, string key, string owner, string group, string groupLabel, long outer, List<Part> parts)
            {
                string path = HierarchyPath.Of(go);
                var source = PrefabUtility.GetCorrespondingObjectFromSource(go);
                var part = new Part { Key = key, Owner = owner, Group = group, GroupLabel = groupLabel, Label = path, Id = LocalId(go), Nested = source != null };
                long instance = source == null ? 0 : LocalId(PrefabUtility.GetPrefabInstanceHandle(go));
                if (instance != outer)
                {
                    part.Instance = instance;
                    part.Source = source == null ? null : AssetDatabase.GetAssetPath(source);
                }
                parts.Add(part);
                var counts = new Dictionary<string, int>();
                foreach (Component c in go.GetComponents<Component>())
                {
                    string type = c == null ? "missing script" : c.GetType().FullName;
                    string shown = c == null ? type : TypeResolver.DisplayName(c.GetType());
                    string typeKey = key + "\n:" + type;
                    int index = Next(counts, typeKey);
                    parts.Add(new Part
                    {
                        Key = typeKey + "\n" + index,
                        Owner = key,
                        Group = typeKey,
                        GroupLabel = "components of type " + shown,
                        Label = path + " " + shown + (index > 0 ? "[" + index + "]" : string.Empty),
                        Id = c == null ? 0 : LocalId(c),
                        Nested = c != null && PrefabUtility.GetCorrespondingObjectFromSource(c) != null,
                    });
                }
                foreach (Transform child in go.transform)
                {
                    string nameKey = key + "\n/" + child.name;
                    Add(child.gameObject, nameKey + "\n" + Next(counts, nameKey), key, nameKey, "children named " + child.name, instance, parts);
                }
            }

            static int Next(Dictionary<string, int> counts, string key)
            {
                int count;
                counts.TryGetValue(key, out count);
                counts[key] = count + 1;
                return count;
            }

            static long LocalId(Object o)
            {
                string guid;
                long id;
                return o != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(o, out guid, out id) ? id : 0;
            }
        }

        // text with the ID an object had in the old prefab wherever the new one has it in the same place.
        static string WithOldIds(string text, string guid, List<Part> before, List<Part> built)
        {
            Dictionary<string, Part> old = before.ToDictionary(p => p.Key);
            var ids = new Dictionary<long, long>();
            foreach (Part part in built)
            {
                Part was;
                if (!old.TryGetValue(part.Key, out was))
                {
                    continue;
                }
                if (!part.Nested && !was.Nested && part.Id != 0 && was.Id != 0)
                {
                    ids[part.Id] = was.Id;
                }
                if (part.Instance != 0 && was.Instance != 0 && part.Source == was.Source)
                {
                    ids[part.Instance] = was.Instance;
                }
            }
            // An object of a nested prefab has the ID of the instance XOR its ID in that prefab. Where that does not hold it
            // is left alone, and Report names it.
            foreach (Match m in Regex.Matches(text, @"^--- !u!\d+ &(-?\d+) stripped\n\w+:\n\s*m_CorrespondingSourceObject:\s*\{fileID:\s*(-?\d+)[^}]*\}\n\s*m_PrefabInstance:\s*\{fileID:\s*(-?\d+)\}", RegexOptions.Multiline))
            {
                long id = long.Parse(m.Groups[1].Value);
                long source = long.Parse(m.Groups[2].Value);
                long instance = long.Parse(m.Groups[3].Value);
                long kept;
                if (ids.TryGetValue(instance, out kept) && ((instance ^ source) & long.MaxValue) == id)
                {
                    ids[id] = (kept ^ source) & long.MaxValue;
                }
            }
            // The header of an object, a link inside the file, and a link to the old prefab itself, which is one inside
            // the file now and has an old ID already.
            string pattern = @"(?<=^--- !u!\d+ &)-?\d+|(?<=\{fileID:\s*)-?\d+(?=\})|(?<own>(?<=\{fileID:\s*)-?\d+),\s*guid:\s*" + guid + @",\s*type:\s*\d+(?=\})";
            return Regex.Replace(text, pattern, m =>
            {
                if (m.Groups["own"].Success)
                {
                    return m.Groups["own"].Value;
                }
                long id;
                long kept;
                return long.TryParse(m.Value, out id) && ids.TryGetValue(id, out kept) ? kept.ToString() : m.Value;
            }, RegexOptions.Multiline);
        }

        static IEnumerable<string> Headers(string text)
        {
            return Regex.Matches(text, @"^--- !u!\d+ &(-?\d+)", RegexOptions.Multiline).Cast<Match>().Select(m => m.Groups[1].Value);
        }

        // The objects in the order Unity writes them, so that only what changed shows in a diff: by ID, a component after
        // its GameObject, and the nested instances last, each with what belongs to it.
        static string Sorted(string text)
        {
            string[] objects = Regex.Split(text, @"^(?=--- !u!)", RegexOptions.Multiline);
            var sections = new List<List<KeyValuePair<long, string>>> { new List<KeyValuePair<long, string>>() };
            foreach (string one in objects.Skip(1))
            {
                Match m = Regex.Match(one, @"^--- !u!(\d+) &(-?\d+)( stripped)?");
                bool instance = m.Groups[1].Value == "1001";
                if (instance)
                {
                    sections.Add(new List<KeyValuePair<long, string>>());
                }
                List<KeyValuePair<long, string>> section = sections[sections.Count - 1];
                if (instance || m.Groups[1].Value == "1" || m.Groups[3].Success || section.Count == 0)
                {
                    section.Add(new KeyValuePair<long, string>(long.Parse(m.Groups[2].Value), one));
                }
                else
                {
                    KeyValuePair<long, string> last = section[section.Count - 1];
                    section[section.Count - 1] = new KeyValuePair<long, string>(last.Key, last.Value + one);
                }
            }
            IEnumerable<string> plain = sections[0].OrderBy(o => o.Key).Select(o => o.Value);
            IEnumerable<string> nested = sections.Skip(1).OrderBy(s => s[0].Key)
                .SelectMany(s => s.Take(1).Concat(s.Skip(1).OrderBy(o => o.Key))).Select(o => o.Value);
            return objects[0] + string.Concat(plain.Concat(nested));
        }

        // Names every link into the prefab that no longer holds, from the IDs Unity shows after the import.
        static void Report(RunLog log, string path, List<Part> before, List<Part> after)
        {
            Dictionary<string, Part> now = after.ToDictionary(p => p.Key);
            Dictionary<string, Part> old = before.ToDictionary(p => p.Key);
            List<string> gone = before.Where(p => !now.ContainsKey(p.Key) && (p.Owner == null || now.ContainsKey(p.Owner))).Select(p => p.Label).ToList();
            if (gone.Count > 0)
            {
                log.Warn(path + ": gone, the spec does not name them: " + string.Join(", ", gone) + ". References to them break");
            }
            Func<Part, bool> renewed = p => p != null && now.ContainsKey(p.Key) && now[p.Key].Id != p.Id;
            foreach (Part part in before.Where(renewed))
            {
                // What belongs to a GameObject with a new ID is covered by its line.
                if (part.Owner == null || !renewed(old[part.Owner]))
                {
                    log.Warn(path + ": " + part.Label + " has a new ID, references to it and to what is on it break");
                }
            }
            Dictionary<string, int> counts = after.Where(p => p.Group != null).GroupBy(p => p.Group).ToDictionary(g => g.Key, g => g.Count());
            foreach (IGrouping<string, Part> group in before.Where(p => p.Group != null).GroupBy(p => p.Group))
            {
                int count;
                if (counts.TryGetValue(group.Key, out count) && count != group.Count())
                {
                    log.Warn(path + ": " + old[group.First().Owner].Label + " had " + group.Count() + " " + group.First().GroupLabel + ", now " + count
                        + ". They keep their IDs in order, so a reference to one may mean another now");
                }
            }
        }
    }
}
