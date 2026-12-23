using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;

namespace DotAsset
{
    // Who uses an asset, for the runs that delete one: DeleteAsset, and UndoRun of a run that created it.
    internal static class AssetUsers
    {
        // Assets and the embedded and local packages: a material there can use a texture under Assets/.
        public static List<string> Roots()
        {
            return new[] { "Assets" }.Concat(AssetScan.WritablePackages()).ToList();
        }

        // Why the index misses users, or null: a file nothing can read may use any asset.
        public static string Unknown(List<string> roots)
        {
            List<string> unreadable = AssetScan.Unreadable(roots);
            return unreadable.Count == 0 ? null : unreadable[0] + (unreadable.Count > 1 ? " and " + (unreadable.Count - 1) + " more file(s)" : string.Empty)
                + " cannot be read, another program holds it, so what it uses is unknown";
        }

        // asset path -> the assets under roots that reference it, the assembly definitions that name it, and where the
        // project itself names it.
        public static Dictionary<string, List<string>> Index(List<string> roots, RunContext ctx)
        {
            ctx.Log.Info("indexing references under " + string.Join(", ", roots.ToArray()));
            Dictionary<string, List<string>> index = AssetScan.Referencers(roots, ctx);
            AddAssemblies(index, Texts(AssetScan.All(roots, IsAssembly)), Texts(AssetScan.All(Roots(), p => AssetScan.HasExtension(p, ".asmdef"))));
            // The project's own references count wherever the roots point: their referencer is a setting, not an asset.
            foreach (var named in ProjectRoots.Named())
            {
                Add(index, named.Key, named.Value);
            }
            return index;
        }

        static bool IsAssembly(string path)
        {
            return AssetScan.HasExtension(path, ".asmdef", ".asmref");
        }

        static Dictionary<string, string> Texts(List<string> files)
        {
            var texts = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string file in files)
            {
                try
                {
                    // A local package is not under the project's Packages folder.
                    texts[file] = File.ReadAllText(DotAssetPaths.Absolute(FileUtil.GetPhysicalPath(file)));
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    // Unknown names a file that cannot be read.
                }
            }
            return texts;
        }

        // An .asmdef lists others in "references", an .asmref has one "reference", each a name or GUID:<guid>. Unity
        // counts neither as a dependency. Both arguments are path -> text.
        internal static void AddAssemblies(Dictionary<string, List<string>> index, Dictionary<string, string> users, Dictionary<string, string> definitions)
        {
            var byName = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var definition in definitions)
            {
                JToken name = Parse(definition.Value)["name"];
                if (name != null && name.Type == JTokenType.String)
                {
                    byName[(string)name] = definition.Key;
                }
            }
            foreach (var user in users)
            {
                JObject json = Parse(user.Value);
                IEnumerable<JToken> references = json["references"] as JArray ?? Enumerable.Empty<JToken>();
                foreach (JToken reference in references.Concat(new[] { json["reference"] }).Where(r => r != null && r.Type == JTokenType.String))
                {
                    string text = (string)reference;
                    string path;
                    if (text.StartsWith("GUID:", StringComparison.OrdinalIgnoreCase))
                    {
                        path = AssetDatabase.GUIDToAssetPath(text.Substring("GUID:".Length));
                    }
                    else
                    {
                        byName.TryGetValue(text, out path);
                    }
                    if (!string.IsNullOrEmpty(path) && path != user.Key)
                    {
                        Add(index, path, user.Key);
                    }
                }
            }
        }

        // Empty for text Unity cannot read as an assembly definition either.
        static JObject Parse(string text)
        {
            try
            {
                return JObject.Parse(text);
            }
            catch (Newtonsoft.Json.JsonException)
            {
                return new JObject();
            }
        }

        static void Add(Dictionary<string, List<string>> index, string path, string user)
        {
            List<string> list;
            if (!index.TryGetValue(path, out list))
            {
                list = new List<string>();
                index.Add(path, list);
            }
            if (!list.Contains(user))
            {
                list.Add(user);
            }
        }
    }
}
