using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine.Serialization;
using Object = UnityEngine.Object;

namespace DotAsset
{
    // Rewrites assets through the current serializer: after a
    // package upgrade, or to normalize YAML before a diff. Pick assets by AssetList, by -dependson (every asset
    // under -scandir that directly uses that asset, e.g. a script), and by -type. Prefab overrides under the old name of
    // a renamed field stay as they are, the files that hold one are named.
    // Usage: dotasset.py ResaveAsset --args "-dependson=Assets/Scripts/Inventory.cs -apply"
    // Documentation~/Migrate.md
    public sealed class ResaveAssetCommand : DotAssetCommand
    {
        public override string Summary
        {
            get { return "Force-reserializes assets, e.g. every asset using a script after a Unity upgrade"; }
        }

        public override IEnumerable<string> Arguments
        {
            get { return new[] { "dependson", "scandir", "type", "metaonly" }; }
        }

        public override ExitCode Execute(RunContext ctx)
        {
            var paths = new HashSet<string>(StringComparer.Ordinal);
            if (ctx.Assets.Count > 0)
            {
                foreach (string p in AssetScan.Expand(ctx.Assets, null, ctx.Log))
                {
                    paths.Add(p);
                }
            }
            List<string> dependsOn = ctx.Args.GetList("dependson");
            if (dependsOn.Count > 0)
            {
                foreach (string d in dependsOn)
                {
                    if (AssetDatabase.GetMainAssetTypeAtPath(d) == null)
                    {
                        ctx.Log.Error("-dependson: " + AssetScan.Missing(d));
                        return ExitCode.Refused;
                    }
                }
                var index = AssetScan.Referencers(AssetScan.Roots(ctx.Args), ctx);
                foreach (string d in dependsOn)
                {
                    foreach (string user in AssetScan.ReferencersOf(index, d))
                    {
                        paths.Add(user);
                    }
                }
            }
            else if (ctx.Args.Has("scandir") && ctx.Assets.Count == 0)
            {
                foreach (string p in AssetScan.All(AssetScan.Roots(ctx.Args)))
                {
                    paths.Add(p);
                }
            }
            if (paths.Count == 0 && ctx.Assets.Count == 0 && dependsOn.Count == 0 && !ctx.Args.Has("scandir"))
            {
                ctx.Log.Error("ResaveAsset needs AssetList, -dependson or -scandir");
                return ExitCode.Refused;
            }

            string typeName = ctx.Args.Get("type");
            if (typeName != null)
            {
                string error;
                Type type = TypeResolver.Find(typeName, typeof(Object), out error);
                if (type == null)
                {
                    ctx.Log.Error(error);
                    return ExitCode.Refused;
                }
                paths.RemoveWhere(p =>
                {
                    Type main = AssetDatabase.GetMainAssetTypeAtPath(p);
                    return main == null || !type.IsAssignableFrom(main);
                });
            }
            // Code and folders have nothing to reserialize.
            paths.RemoveWhere(p => p.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || AssetDatabase.IsValidFolder(p));
            bool metaOnly = ctx.Args.Has("metaonly");
            // What the save drops from a controller, read here so that a file nothing can read is refused like the others.
            var lost = new Dictionary<string, string>();
            foreach (string p in paths.OrderBy(p => p, StringComparer.Ordinal).ToList())
            {
                string refused = Refusal(ctx, p, metaOnly);
                if (refused == null && !metaOnly)
                {
                    lost[p] = ControllerBehaviours.SaveWarning(p, out refused);
                }
                if (refused != null)
                {
                    ctx.FailTarget(p, refused);
                    paths.Remove(p);
                }
            }

            if (!metaOnly)
            {
                foreach (string d in dependsOn)
                {
                    WarnOverridesLeft(ctx, d, AssetScan.Roots(ctx.Args));
                }
            }

            var list = paths.OrderBy(p => p, StringComparer.Ordinal).ToList();
            foreach (string p in list.Take(200))
            {
                ctx.Log.Info((ctx.DryRun ? "would resave " : "resave ") + p);
            }
            if (list.Count > 200)
            {
                ctx.Log.Info("... and " + (list.Count - 200) + " more");
            }
            if (list.Count == 0)
            {
                ctx.Log.Warn("no assets matched");
                return ctx.FailedTargets.Count > 0 ? ExitCode.Failed : ExitCode.Success;
            }
            if (ctx.DryRun)
            {
                foreach (string p in list)
                {
                    ctx.PlanFile("resave", p, null);
                    if (!metaOnly && lost[p] != null)
                    {
                        ctx.Log.Warn(lost[p]);
                    }
                }
                ctx.Log.Info(list.Count + " asset(s) would be resaved");
                return ctx.FailedTargets.Count > 0 ? ExitCode.Failed : ExitCode.Success;
            }
            var options = metaOnly ? ForceReserializeAssetsOptions.ReserializeMetadata : ForceReserializeAssetsOptions.ReserializeAssetsAndMetadata;
            // Kept before the reserialize, not left to the save hook. An imported file (texture, model, audio) is only
            // read, its resave writes the .meta alone, so the journal copies just that.
            list.RemoveAll(p => !ctx.Keep(p, p, metaOnly || IsForeign(p)));
            if (list.Count == 0)
            {
                // An empty list must not reach Unity.
                return ExitCode.Failed;
            }
            var before = list.ToDictionary(p => p, WriteTimes);
            var content = list.ToDictionary(p => p, Content);
            int errors = ctx.Log.ErrorMessages.Count;
            RunJournal.MetaOnlySaves = true;
            try
            {
                AssetDatabase.ForceReserializeAssets(list, options);
            }
            finally
            {
                RunJournal.MetaOnlySaves = false;
            }
            // An open scene holds what was just written, the refusals above left out one that did not.
            foreach (string scene in list.Where(p => AssetScan.HasExtension(p, ".unity")))
            {
                OpenSceneFiles.Note(scene);
            }
            // Unity returns nothing and only logs what it could not save. A file it wrote all the same counts as saved.
            List<string> logged = ctx.Log.ErrorMessages.Skip(errors).ToList();
            int resaved = list.Count;
            // Unity leaves a file alone when nothing would change (6000.7), or writes the same bytes again.
            int unchanged = 0;
            foreach (string path in list)
            {
                string error = logged.FirstOrDefault(m => AssetScan.Names(m, path));
                string metaError = logged.FirstOrDefault(m => AssetScan.Names(m, path + ".meta"));
                if (metaError != null && content[path].EndsWith("|" + RunJournal.Hash(path + ".meta"), StringComparison.Ordinal))
                {
                    ctx.FailTarget(path, "Unity did not write the .meta file: " + metaError);
                    resaved--;
                }
                else if (error != null && WriteTimes(path) == before[path])
                {
                    ctx.FailTarget(path, "Unity did not write the file: " + error);
                    resaved--;
                }
                else if (Content(path) == content[path])
                {
                    unchanged++;
                    resaved--;
                }
                else if (!metaOnly && lost[path] != null)
                {
                    ctx.Log.Warn(lost[path]);
                }
            }
            ctx.Log.Info("resaved " + resaved + " asset(s)" + (unchanged > 0 ? ", " + unchanged + " unchanged" : string.Empty));
            return ctx.FailedTargets.Count > 0 ? ExitCode.Failed : ExitCode.Success;
        }

        // Why path cannot be resaved, or null. Every check made before the save belongs here, the dry run makes them too.
        static string Refusal(RunContext ctx, string path, bool metaOnly)
        {
            // A resave rewrites the file from disk. One the editor holds unsaved changes for would leave the editor
            // and the file disagreeing, and one side's changes lost.
            string refused = WriteTarget.Refused(ctx, path, true) ?? OpenSceneFiles.Changed(path);
            if (refused != null || metaOnly)
            {
                // The checks below are about the asset file, which -metaonly does not write.
                return refused;
            }
            return MissingScript(path) ?? MissingType(ctx, path);
        }

        // Unity saves no prefab with a Missing Script, also when the script is inherited from a base or nested prefab.
        // Scenes and ScriptableObjects with one are saved.
        static string MissingScript(string path)
        {
            string holder = AssetScan.MissingScriptHolder(path);
            if (holder == null)
            {
                return null;
            }
            string there = UnusableScripts.InFiles(new[] { holder });
            if (there != null)
            {
                return path + " has a Missing Script, Unity does not save it. " + there;
            }
            return path + " has a Missing Script, Unity does not save it. RemapScript or RemoveMissingScripts first"
                + (holder == path ? string.Empty : ", on " + holder + " it comes from");
        }

        // Unity drops [SerializeReference] data of a type it cannot load when it saves a prefab that holds it. Scenes,
        // ScriptableObjects and the overrides of a prefab instance keep it, those get a warning.
        static string MissingType(RunContext ctx, string path)
        {
            if (!AssetScan.HasExtension(path, AssetScan.YamlExtensions))
            {
                return null;
            }
            string text;
            try
            {
                text = File.ReadAllText(DotAssetPaths.Absolute(path));
            }
            catch (Exception e)
            {
                // Only a prefab loses data. What becomes of another file shows after the save.
                return AssetScan.HasExtension(path, ".prefab") ? e.Message : null;
            }
            if (!text.StartsWith("%YAML", StringComparison.Ordinal))
            {
                return null;
            }
            SortedSet<string> lost, kept;
            ManagedTypes.Missing(path, text, ctx.Log, out lost, out kept);
            if (lost.Count > 0)
            {
                return "holds [SerializeReference] data of type " + string.Join(", ", lost.ToArray())
                    + ", which no compiled class has; a resave would delete it. Run RenameSerializeReferenceType first";
            }
            if (kept.Count > 0)
            {
                bool scene = AssetScan.HasExtension(path, ".unity");
                ctx.Log.Warn(path + " holds [SerializeReference] data of type " + string.Join(", ", kept.ToArray())
                    + ", which no compiled class has. The resave leaves it in the file, RenameSerializeReferenceType makes it load again"
                    + (scene ? ". Not needed when a class covers it with [MovedFrom], which the text of a scene does not show" : string.Empty));
            }
            return null;
        }

        static readonly Regex Override = new Regex(
            @"- target: \{fileID: (-?\d+),\s+guid: ([0-9a-f]{32}),\s+type: \d+\}\r?\n\s*propertyPath: '?([^'\r\n]+)", RegexOptions.Compiled);

        // What Unity itself saves on every component, no field of the class.
        static readonly HashSet<string> BuiltIn = new HashSet<string>(PropertyIO.Skip) { "m_Enabled", "references" };

        sealed class OldOverride
        {
            public string Guid;
            public long Id;
            public string Name;
            // The field's name now, from its [FormerlySerializedAs], or null.
            public string NewName;
        }

        // A resave writes a component's own values under the new name of a renamed field, a prefab override keeps the old
        // one. It counts while [FormerlySerializedAs] is there and is silently ignored after. One warning per prefab or
        // scene under the roots with an override on a component of the script, of a field its class does not have.
        static void WarnOverridesLeft(RunContext ctx, string scriptPath, List<string> roots)
        {
            var script = scriptPath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ? AssetDatabase.LoadAssetAtPath<MonoScript>(scriptPath) : null;
            Type type = script != null ? script.GetClass() : null;
            if (type == null)
            {
                return;
            }
            if (!AssetScan.IsForceText())
            {
                ctx.Log.Warn("overrides under the old name of a renamed field are not looked for, that needs Asset Serialization Mode = Force Text");
                return;
            }
            string scriptGuid = AssetDatabase.AssetPathToGUID(scriptPath);
            Regex scriptRef = RenameFieldCommand.ScriptRef(new[] { scriptGuid });
            var targets = new RenameFieldCommand.Targets();
            var found = new List<KeyValuePair<string, List<OldOverride>>>();
            // The prefab that holds the component may sit outside the roots.
            var everywhere = roots.Concat(new[] { "Assets" }).Concat(AssetScan.WritablePackages());
            foreach (string path in AssetScan.All(everywhere, p => AssetScan.HasExtension(p, ".prefab", ".unity")))
            {
                string text;
                try
                {
                    text = File.ReadAllText(DotAssetPaths.Absolute(path));
                }
                catch (Exception e)
                {
                    ctx.Log.Warn(path + " cannot be read, overrides it holds under an old field name are not named: " + e.Message);
                    continue;
                }
                if (text.IndexOf(scriptGuid, StringComparison.Ordinal) >= 0 || text.IndexOf("m_SourcePrefab:", StringComparison.Ordinal) >= 0)
                {
                    targets.Scan(AssetDatabase.AssetPathToGUID(path), text, scriptRef);
                }
                if (AssetScan.Under(path, roots))
                {
                    List<OldOverride> old = OldOverrides(text, type);
                    if (old.Count > 0)
                    {
                        found.Add(new KeyValuePair<string, List<OldOverride>>(path, old));
                    }
                }
            }
            targets.Follow();
            foreach (var file in found)
            {
                List<string> names = file.Value.Where(o => targets.Contains(o.Guid, o.Id))
                    .Select(o => o.NewName == null ? o.Name : o.Name + " (now " + o.NewName + ")").Distinct().ToList();
                if (names.Count > 0)
                {
                    ctx.Log.Warn(file.Key + " overrides " + string.Join(", ", names.ToArray()) + " on " + type.Name + ", which has no such field. "
                        + "A resave does not rename overrides, without [FormerlySerializedAs] their values are lost. RenameField -script="
                        + scriptPath + " -from=<old name> -to=<new name> -apply carries them over");
                }
            }
        }

        // The overrides in the text of a field the class does not have, whatever component they target.
        static List<OldOverride> OldOverrides(string text, Type type)
        {
            var old = new List<OldOverride>();
            var all = Override.Matches(text).Cast<Match>().ToList();
            var keys = new HashSet<string>(all.Select(m => m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value), StringComparer.Ordinal);
            foreach (Match m in all)
            {
                string path = m.Groups[3].Value;
                string name = path.Split('.')[0];
                if (BuiltIn.Contains(name) || name.StartsWith("managedReferences[", StringComparison.Ordinal) || RenameFieldCommand.FieldOf(type, name) != null)
                {
                    continue;
                }
                string newName = RenamedTo(type, name);
                // Unity writes a resaved variant's override a second time under the new name, that one keeps the value.
                if (newName != null && keys.Contains(m.Groups[1].Value + m.Groups[2].Value + newName + path.Substring(name.Length)))
                {
                    continue;
                }
                old.Add(new OldOverride { Guid = m.Groups[2].Value, Id = long.Parse(m.Groups[1].Value), Name = name, NewName = newName });
            }
            return old;
        }

        // The field whose [FormerlySerializedAs] names the old name, or null.
        static string RenamedTo(Type type, string oldName)
        {
            for (Type t = type; t != null; t = t.BaseType)
            {
                foreach (FieldInfo f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (f.GetCustomAttributes(typeof(FormerlySerializedAsAttribute), false).Cast<FormerlySerializedAsAttribute>().Any(a => a.oldName == oldName))
                    {
                        return f.Name;
                    }
                }
            }
            return null;
        }

        // When the file and its .meta were last written.
        static string WriteTimes(string path)
        {
            string file = DotAssetPaths.Absolute(path);
            return File.GetLastWriteTimeUtc(file).Ticks + "|" + File.GetLastWriteTimeUtc(file + ".meta").Ticks;
        }

        // The bytes of the file and its .meta, as hashes.
        static string Content(string path)
        {
            return RunJournal.Hash(path) + "|" + RunJournal.Hash(path + ".meta");
        }

        // Importers of formats Unity reads but never writes (PNG, FBX, WAV, MP4, TTF). Not IsForeignAsset, which is
        // true for a prefab too. Anything else counts as native, which journals the whole file.
        internal static bool IsForeign(string path)
        {
            AssetImporter importer = AssetImporter.GetAtPath(path);
            return importer is TextureImporter || importer is ModelImporter || importer is AudioImporter
                || importer is VideoClipImporter || importer is TrueTypeFontImporter;
        }
    }
}
