using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace DotAsset
{
    // Lists assets nothing in the project reaches. Roots, taken from the whole project whatever -scandir says: every
    // scene (only the enabled Build Settings scenes with -buildonly), everything under a Resources, StreamingAssets,
    // Editor, Editor Default Resources or Gizmos folder, every GUID ProjectSettings/*.asset names (render pipeline,
    // preloaded assets, package settings) and Addressables entries. What the roots use, directly or not, is used.
    //   U1  nothing reachable uses the asset
    //   U2  a scene outside Build Settings, with -buildonly
    // Code, shaders, plugins and files Unity does not import as an asset type are never listed: they are used by name.
    // Assets and folders after the run name, or else -scandir, are what is listed.
    // Fix spec: DeleteAsset {"Assets": [...]} for U1, which checks the references again before it deletes.
    // Usage: dotasset.py AuditUnusedAsset [Assets/Art] --args "-scandir=Assets/Art -buildonly"
    // Documentation~/Audit.md
    public sealed class AuditUnusedAssetCommand : DotAssetCommand
    {
        static readonly string[] RootFolders = { "Resources", "StreamingAssets", "Editor", "Editor Default Resources", "Gizmos" };
        static readonly string[] NeverListed =
        {
            ".cs", ".asmdef", ".asmref", ".rsp", ".dll", ".so", ".a", ".aar", ".jar", ".bundle", ".jslib", ".jspre",
            ".shader", ".shadergraph", ".shadersubgraph", ".compute", ".hlsl", ".cginc", ".glslinc", ".raytrace",
        };
        static readonly Regex AddressableEntry = new Regex(@"m_GUID: ([0-9a-f]{32})", RegexOptions.Compiled);

        public override string Summary
        {
            get { return "Assets that no scene, Resources folder, project setting, Build Profile, Addressables entry or AssetBundle reaches"; }
        }

        public override IEnumerable<string> Arguments
        {
            get { return new[] { "scandir", "rules", "buildonly" }; }
        }

        static bool InRootFolder(string path)
        {
            string[] parts = path.Split('/');
            for (int i = 0; i < parts.Length - 1; i++)
            {
                if (RootFolders.Contains(parts[i]))
                {
                    return true;
                }
            }
            return false;
        }

        static bool Listable(string path)
        {
            if (AssetScan.HasExtension(path, NeverListed))
            {
                return false;
            }
            Type type = AssetDatabase.GetMainAssetTypeAtPath(path);
            return type != null && type != typeof(DefaultAsset) && type != typeof(MonoScript) && !typeof(Shader).IsAssignableFrom(type);
        }

        static void AddGuid(string guid, HashSet<string> roots)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (string.IsNullOrEmpty(path))
            {
                return;
            }
            if (AssetDatabase.IsValidFolder(path))
            {
                roots.UnionWith(AssetScan.All(new[] { path }));
            }
            else
            {
                roots.Add(path);
            }
        }

        public override ExitCode Execute(RunContext ctx)
        {
            var report = new AuditReport(ctx);
            report.Rule("U1", "nothing reachable uses the asset");
            report.Rule("U2", "scene outside Build Settings (-buildonly)");
            Func<string, bool> on = report.RuleFilter();
            if (on == null)
            {
                return ExitCode.Refused;
            }
            bool buildOnly = ctx.Args.Has("buildonly");

            List<string> project = AssetScan.All(new[] { "Assets" });
            bool text = AssetScan.IsForceText();
            var buildScenes = ProjectRoots.BuildScenes();
            var roots = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < project.Count; i++)
            {
                string path = project[i];
                if (i % 500 == 0)
                {
                    ctx.Progress(i, project.Count, "finding roots");
                }
                bool scene = path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase);
                if ((scene && (!buildOnly || buildScenes.ContainsKey(path))) || InRootFolder(path))
                {
                    roots.Add(path);
                }
                else if (text && path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase))
                {
                    // Addressables groups keep their entries as GUID strings, which GetDependencies does not follow.
                    string yaml = File.ReadAllText(DotAssetPaths.Absolute(path));
                    if (yaml.IndexOf("m_SerializeEntries:", StringComparison.Ordinal) >= 0)
                    {
                        roots.Add(path);
                        foreach (Match m in AddressableEntry.Matches(yaml))
                        {
                            AddGuid(m.Groups[1].Value, roots);
                        }
                    }
                }
            }
            // Project settings, Build Profiles, Addressables and AssetBundles, read through the loaded objects so binary
            // serialization works too.
            roots.UnionWith(ProjectRoots.Named().Keys);
            // What unsaved work open in the editor uses is used, though no file on disk shows it yet.
            var unsaved = OpenWork.UnsavedUses();
            if (unsaved.Count > 0)
            {
                ctx.Log.Info(string.Join(", ", unsaved.Values.Distinct().ToArray()) + " open with unsaved changes, what it uses counts as used");
                roots.UnionWith(unsaved.Keys);
            }
            ctx.Log.Info(roots.Count + " root asset(s), following their dependencies");
            var used = new HashSet<string>(AssetDatabase.GetDependencies(roots.ToArray(), true), StringComparer.Ordinal);

            List<string> scanned = ctx.Assets.Count > 0 ? AssetScan.Expand(ctx.Assets, null, ctx.Log) : AssetScan.All(AssetScan.Roots(ctx.Args));
            report.Checked = scanned.Count;
            // Asked about by name, no issue would read as "it is used".
            foreach (string path in scanned.Where(p => ctx.Assets.Contains(p, StringComparer.OrdinalIgnoreCase) && !Listable(p)))
            {
                ctx.Log.Warn(path + " is never listed: code, shaders, plugins and files of no asset type are used by name, the audit cannot tell whether it is used");
            }
            var unused = new JArray();
            long bytes = 0;
            foreach (string path in scanned)
            {
                bool scene = path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase);
                if (scene && buildOnly && !buildScenes.ContainsKey(path))
                {
                    if (on("U2") && !used.Contains(path))
                    {
                        report.Add("U2", "Info", path, "scene is not in Build Settings and nothing in the build uses it");
                    }
                    continue;
                }
                if (used.Contains(path) || !Listable(path) || !on("U1"))
                {
                    continue;
                }
                long size = new FileInfo(DotAssetPaths.Absolute(path)).Length;
                bytes += size;
                JObject issue = report.Add("U1", "Warning", path, "nothing reachable uses it (" + size + " bytes)");
                issue["Bytes"] = size;
                unused.Add(path);
            }
            report.Extra["Roots"] = roots.Count;
            report.Extra["BuildOnly"] = buildOnly;
            report.Extra["UnusedBytes"] = bytes;
            report.FixSpec = new JObject { ["Assets"] = unused };
            report.FixRun = "DeleteAsset";
            return report.Finish();
        }
    }
}
