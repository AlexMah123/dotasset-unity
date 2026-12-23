using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;

namespace DotAsset
{
    // The links in UI Toolkit's text files (.uxml, .uss, .tss), read only. Unity keeps no GUID for a link written as a
    // path, so it breaks without a word when the file it names moves. Resolved the way Unity's importers do it.
    public static class TextLinks
    {
        public sealed class Link
        {
            // The text file that holds the link, and the line, from 1.
            public string File;
            public int Line;
            // The GUID of a link that also has fileID and type, else null. With only a GUID, older 6000.0 and all of
            // 2022.3 go by the path, so that link counts as one by path.
            public string Guid;
            // The project path the link names. Null when it has a GUID and no path.
            public string Path;
            // The path as written when it starts from the file's own folder, else null.
            public string Relative;

            // The project path the link names when its file sits at file.
            public string PathFrom(string file)
            {
                return Relative == null ? Path : Resolve(file, Relative);
            }
        }

        static readonly Regex UssComment = new Regex(@"""(?:\\.|[^""\\\r\n])*""|'(?:\\.|[^'\\\r\n])*'|/\*.*?(?:\*/|\z)", RegexOptions.Singleline);
        static readonly Regex UxmlComment = new Regex(@"<!--.*?(?:-->|\z)", RegexOptions.Singleline);
        static readonly Regex UssLink = new Regex(
            @"(?:\burl\(\s*|@import\s+)(?:""(?<link>[^""\r\n]*)""|'(?<link>[^'\r\n]*)')|\burl\(\s*(?<link>[^""'\s)][^)\r\n]*)\)", RegexOptions.IgnoreCase);
        static readonly Regex Attribute = new Regex(@"(?<name>[\w:.\-]+)\s*=\s*(?:""(?<value>[^""]*)""|'(?<value>[^']*)')");
        static readonly Regex Entity = new Regex(@"&(?:#x(?<hex>[0-9a-fA-F]{1,4})|#(?<dec>[0-9]{1,4})|(?<name>quot|apos|lt|gt|amp));");
        static readonly Regex Scheme = new Regex(@"^[A-Za-z][A-Za-z0-9+.\-]*:");

        // Attributes that hold text for the user or a name, never an asset.
        static readonly HashSet<string> TextAttributes = new HashSet<string>(StringComparer.Ordinal)
        {
            "text", "label", "tooltip", "name", "value", "placeholder-text", "binding-path",
        };

        public static bool Holds(string path)
        {
            return AssetScan.HasExtension(path, ".uxml", ".uss", ".tss");
        }

        // Every link in the project's own text files: Assets and the embedded and local packages.
        public static List<Link> All(RunLog log)
        {
            var links = new List<Link>();
            foreach (string file in AssetScan.All(new[] { "Assets" }.Concat(AssetScan.WritablePackages()), Holds))
            {
                string text;
                try
                {
                    text = File.ReadAllText(Physical(file));
                }
                catch (Exception e)
                {
                    log.Warn(file + " could not be read, its links are not checked: " + e.Message);
                    continue;
                }
                links.AddRange(Parse(file, text));
            }
            return links;
        }

        // The links in text, the content of file. Left out: comments, resource(...), and links with a scheme other than
        // project: (unity-theme, http, data), none of which names a project file.
        public static List<Link> Parse(string file, string text)
        {
            var links = new List<Link>();
            if (!AssetScan.HasExtension(file, ".uxml"))
            {
                AddUss(links, file, text, 1);
                return links;
            }
            text = UxmlComment.Replace(text, Blank);
            int line = 1, at = 0;
            foreach (Match m in Attribute.Matches(text))
            {
                Group value = m.Groups["value"];
                line += Lines(text, at, value.Index);
                at = value.Index;
                string name = m.Groups["name"].Value;
                string decoded = Decode(value.Value);
                if (name == "style")
                {
                    AddUss(links, file, decoded, line);
                }
                // Any attribute can take an asset, but only src is known to. Elsewhere a relative path could be any text.
                else if (name == "src" || (!TextAttributes.Contains(name) && (decoded.StartsWith("project:", StringComparison.OrdinalIgnoreCase)
                    || decoded.StartsWith("/Assets/", StringComparison.OrdinalIgnoreCase) || decoded.StartsWith("/Packages/", StringComparison.OrdinalIgnoreCase))))
                {
                    Add(links, file, decoded, line);
                }
            }
            return links;
        }

        static void AddUss(List<Link> links, string file, string text, int line)
        {
            text = UssComment.Replace(text, m => m.Value[0] == '/' ? Blank(m) : m.Value);
            int at = 0;
            foreach (Match m in UssLink.Matches(text))
            {
                Group link = m.Groups["link"];
                line += Lines(text, at, link.Index);
                at = link.Index;
                Add(links, file, link.Value, line);
            }
        }

        static void Add(List<Link> links, string file, string raw, int line)
        {
            string path = raw.Trim(), query = string.Empty;
            int cut = path.LastIndexOf('#');
            if (cut >= 0)
            {
                path = path.Substring(0, cut);
            }
            cut = path.IndexOf('?');
            if (cut >= 0)
            {
                query = path.Substring(cut + 1);
                path = path.Substring(0, cut);
            }
            var link = new Link { File = file, Line = line, Guid = GuidOf(query) };
            bool relative = false;
            if (path.StartsWith("project:", StringComparison.OrdinalIgnoreCase))
            {
                // project://database/Assets/..., project:///Assets/... or project:/Assets/...
                path = path.Substring("project:".Length);
                if (path.StartsWith("//", StringComparison.Ordinal))
                {
                    int slash = path.IndexOf('/', 2);
                    path = slash < 0 ? string.Empty : path.Substring(slash);
                }
            }
            else if (Scheme.IsMatch(path))
            {
                return;
            }
            else
            {
                relative = !path.StartsWith("/", StringComparison.Ordinal);
            }
            path = Uri.UnescapeDataString(path);
            if (path.Trim('/').Length > 0)
            {
                link.Relative = relative ? path : null;
                link.Path = Resolve(relative ? file : null, path);
            }
            if (link.Path != null || link.Guid != null)
            {
                links.Add(link);
            }
        }

        static string GuidOf(string query)
        {
            string guid = null;
            bool fileId = false, type = false;
            foreach (string part in query.Split('&'))
            {
                if (part.StartsWith("guid=", StringComparison.Ordinal))
                {
                    guid = part.Substring("guid=".Length);
                }
                fileId |= part.StartsWith("fileID=", StringComparison.Ordinal);
                type |= part.StartsWith("type=", StringComparison.Ordinal);
            }
            return string.IsNullOrEmpty(guid) || !fileId || !type ? null : guid;
        }

        // path from the folder of file, or from the project root when file is null. Like Unity, a ".." too many stays at
        // the root.
        static string Resolve(string file, string path)
        {
            var parts = new List<string>();
            if (file != null)
            {
                parts.AddRange(file.Split('/'));
                parts.RemoveAt(parts.Count - 1);
            }
            foreach (string part in path.Split('/'))
            {
                if (part == "..")
                {
                    if (parts.Count > 0)
                    {
                        parts.RemoveAt(parts.Count - 1);
                    }
                }
                else if (part != "." && part.Length > 0)
                {
                    parts.Add(part);
                }
            }
            return string.Join("/", parts.ToArray());
        }

        // Where the asset the link's GUID names sits now, or null. Unity goes by it before the path.
        public static string ByGuid(Link link)
        {
            string path = link.Guid == null ? null : AssetDatabase.GUIDToAssetPath(link.Guid);
            // Unity still knows the path of an asset deleted in this session.
            return string.IsNullOrEmpty(path) || !OnDisk(path) ? null : path;
        }

        public static bool OnDisk(string path)
        {
            return File.Exists(Physical(path));
        }

        // Where path is on disk, a local package is not under the project's Packages folder. Not through Path.Combine,
        // which throws on characters a link may hold and a path may not.
        static string Physical(string path)
        {
            string physical = path.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase) ? FileUtil.GetPhysicalPath(path) : path;
            return physical == path ? DotAssetPaths.ProjectRoot + "/" + path : physical;
        }

        // The text files, those in except left out, with a link to one of paths.
        public static List<string> UsersOf(IEnumerable<string> paths, IEnumerable<string> except, RunLog log)
        {
            var targets = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
            var skip = new HashSet<string>(except, StringComparer.OrdinalIgnoreCase);
            return All(log).Where(l => !skip.Contains(l.File) && targets.Contains(ByGuid(l) ?? l.Path ?? string.Empty))
                .Select(l => l.File).Distinct().ToList();
        }

        // A style sheet imported while a file it links to was gone can stay without it when the file is back, until it is
        // imported again. That changes no file, so nothing of it goes into the journal of the run.
        internal static void Reimport(IEnumerable<string> files, string why, RunLog log)
        {
            RunJournal journal = RunJournal.Current;
            RunJournal.Current = null;
            try
            {
                foreach (string file in files)
                {
                    AssetDatabase.ImportAsset(file, ImportAssetOptions.ForceUpdate);
                    log.Info("imported " + file + " again, " + why);
                }
            }
            finally
            {
                RunJournal.Current = journal;
            }
        }

        // A comment as spaces, its line breaks kept for the line numbers.
        static string Blank(Match m)
        {
            return Regex.Replace(m.Value, @"[^\r\n]", " ");
        }

        static int Lines(string text, int from, int to)
        {
            int n = 0;
            for (int i = from; i < to; i++)
            {
                if (text[i] == '\n')
                {
                    n++;
                }
            }
            return n;
        }

        static string Decode(string value)
        {
            return value.IndexOf('&') < 0 ? value : Entity.Replace(value, m =>
            {
                if (m.Groups["hex"].Success)
                {
                    return ((char)Convert.ToInt32(m.Groups["hex"].Value, 16)).ToString();
                }
                if (m.Groups["dec"].Success)
                {
                    return ((char)int.Parse(m.Groups["dec"].Value)).ToString();
                }
                switch (m.Groups["name"].Value)
                {
                    case "quot":
                        return "\"";
                    case "apos":
                        return "'";
                    case "lt":
                        return "<";
                    case "gt":
                        return ">";
                    default:
                        return "&";
                }
            });
        }
    }
}
