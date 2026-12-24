using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor.PackageManager;

namespace DotAsset.Tests
{
    // The files under tests/frozen of the repository, which the package under test lies in. tests/test_surface.py
    // checks the names it can read from the source, the Frozen...Tests what only a run or the compiler shows.
    // Each file is {group: {name: value}}. A name that is gone or changed is a BREAK, a new one is ADDED and may come
    // in any release. Both fail until they are approved, so that each one is a line in a diff.
    internal static class Frozen
    {
        // What the tests found, for test_surface.py --update.
        public static string FoundFolder
        {
            get { return DotAssetPaths.Absolute("Library/DotAssetTests/frozen"); }
        }

        public static string Folder
        {
            get
            {
                string package = PackageInfo.FindForAssembly(typeof(DotAssetCommand).Assembly).resolvedPath;
                return Path.GetFullPath(Path.Combine(package, "..", "tests", "frozen"));
            }
        }

        // Fails with every difference of the groups to tests/frozen/<file>.json.
        public static void Check(string file, IDictionary<string, Dictionary<string, string>> groups)
        {
            List<string> messages = groups.Select(g => Compare(file, g.Key, g.Value)).Where(m => m != null).ToList();
            if (messages.Count > 0)
            {
                Assert.Fail(string.Join("\n", messages.ToArray()));
            }
        }

        // Writes what was found for the update. The message for the differences, null without one.
        static string Compare(string file, string group, Dictionary<string, string> found)
        {
            Assert.IsNotEmpty(found, "nothing was read for " + group);
            var json = new JObject();
            foreach (var kv in found.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                json[kv.Key] = kv.Value;
            }
            Directory.CreateDirectory(FoundFolder);
            File.WriteAllText(Path.Combine(FoundFolder, file + "." + group.Replace(' ', '-') + ".json"),
                new JObject { [group] = json }.ToString());

            string path = Path.Combine(Folder, file + ".json");
            JObject all = File.Exists(path) ? JObject.Parse(File.ReadAllText(path)) : new JObject();
            JObject frozen = all[group] as JObject ?? new JObject();
            List<string> lines = Differences(frozen.Properties().ToDictionary(p => p.Name, p => (string)p.Value), found);
            if (lines.Count == 0)
            {
                return null;
            }
            bool breaks = lines.Any(l => l.StartsWith("BREAK", StringComparison.Ordinal));
            return group + ", " + lines.Count + " difference(s) to tests/frozen/" + file + ".json, "
                + (breaks ? "a BREAK needs a major release from 1.0.0 on" : "only additions, which any release may bring")
                + ":\n  " + string.Join("\n  ", lines.ToArray())
                + "\nIf this is meant, approve it with: python tests/test_surface.py --update " + (breaks ? "--breaking " : "") + "--project <this test project>";
        }

        public static List<string> Differences(IDictionary<string, string> frozen, IDictionary<string, string> found)
        {
            var lines = new List<string>();
            foreach (var kv in frozen.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                string now;
                if (!found.TryGetValue(kv.Key, out now))
                {
                    lines.Add("BREAK removed '" + kv.Key + "' (" + kv.Value + ")");
                }
                else if (now != kv.Value)
                {
                    // A key that was there only sometimes and now always is: nobody who reads it breaks.
                    lines.Add((now + Shape.Optional == kv.Value ? "ADDED always there '" : "BREAK changed '") + kv.Key + "' (" + kv.Value + " -> " + now + ")");
                }
            }
            foreach (var kv in found.Where(kv => !frozen.ContainsKey(kv.Key)).OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                lines.Add("ADDED '" + kv.Key + "' (" + kv.Value + ")");
            }
            return lines;
        }
    }

    // What an earlier run found must not be approved with this one's.
    // Not named Frozen: it holds every test, a --filter that matches its name runs them all.
    [SetUpFixture]
    public sealed class ClearFoundNames
    {
        [OneTimeSetUp]
        public void Clear()
        {
            if (Directory.Exists(Frozen.FoundFolder))
            {
                Directory.Delete(Frozen.FoundFolder, true);
            }
        }
    }

    // The key paths of JSON documents with the type of each value: "Hierarchy[].Path": "string". Values are left out.
    internal sealed class Shape
    {
        public const string Optional = ", optional";

        // Objects whose keys are content: asset paths, property names, rule ids, platforms. A * stands for each key.
        readonly HashSet<string> maps;
        // Objects in the value format, which FrozenFormTests covers. Not looked into.
        readonly HashSet<string> values;
        readonly Dictionary<string, HashSet<string>> types = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        readonly Dictionary<string, int> seen = new Dictionary<string, int>(StringComparer.Ordinal);
        readonly Dictionary<string, string> parents = new Dictionary<string, string>(StringComparer.Ordinal);
        readonly Dictionary<string, int> objects = new Dictionary<string, int>(StringComparer.Ordinal);

        // maps and values are the names of keys, wherever they stand in the document.
        public Shape(string[] maps = null, string[] values = null)
        {
            this.maps = new HashSet<string>(maps ?? new string[0], StringComparer.Ordinal);
            this.values = new HashSet<string>(values ?? new string[0], StringComparer.Ordinal);
        }

        public Shape Add(JToken token, string path = "")
        {
            var obj = token as JObject;
            var array = token as JArray;
            if (obj != null)
            {
                Count(objects, path);
                bool map = maps.Contains(path.Substring(path.LastIndexOf('.') + 1));
                foreach (JProperty p in obj.Properties())
                {
                    string name = map ? "*" : p.Name;
                    string key = path.Length == 0 ? name : path + "." + name;
                    // A struct field in a struct field, or a sub-state machine in another, has the same keys again.
                    key = key.Replace(".Fields[].Fields", ".Fields").Replace(".StateMachines[].StateMachines", ".StateMachines");
                    Count(seen, key);
                    parents[key] = map ? null : path;
                    bool fields = p.Name == "Properties" || p.Name == "Inherited";
                    if (values.Contains(p.Name) && !map && (!fields || p.Value is JObject))
                    {
                        Type(key, fields ? "object of values" : "value");
                        continue;
                    }
                    Type(key, Name(p.Value));
                    Add(p.Value, key);
                }
            }
            else if (array != null)
            {
                foreach (JToken item in array)
                {
                    if (!(item is JObject))
                    {
                        Type(path + "[]", Name(item));
                    }
                    Add(item, path + "[]");
                }
            }
            return this;
        }

        public Dictionary<string, string> Read()
        {
            return types.ToDictionary(kv => kv.Key, kv =>
            {
                string parent;
                bool optional = parents.TryGetValue(kv.Key, out parent) && parent != null && seen[kv.Key] < objects[parent];
                return string.Join("|", kv.Value.OrderBy(t => t, StringComparer.Ordinal).ToArray()) + (optional ? Optional : string.Empty);
            });
        }

        static string Name(JToken token)
        {
            switch (token.Type)
            {
                case JTokenType.Integer:
                case JTokenType.Float:
                    return "number";
                case JTokenType.String:
                case JTokenType.Date:
                    return "string";
                default:
                    return token.Type.ToString().ToLowerInvariant();
            }
        }

        void Type(string key, string type)
        {
            HashSet<string> known;
            if (!types.TryGetValue(key, out known))
            {
                types[key] = known = new HashSet<string>(StringComparer.Ordinal);
            }
            known.Add(type);
        }

        static void Count(Dictionary<string, int> counts, string key)
        {
            int n;
            counts.TryGetValue(key, out n);
            counts[key] = n + 1;
        }
    }
}
