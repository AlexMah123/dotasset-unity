using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace DotAsset
{
    // Removes "Missing Script" components from prefabs and scenes, and sub-objects with a missing script from .asset
    // files (Unity 6). Ones inside a prefab instance belong to the source prefab and are reported, not touched, and so is
    // an .asset whose main object lost its script. Run RemapScript first if the script still exists under a new GUID.
    // Usage: dotasset.py RemoveMissingScripts Assets/Prefabs[,Assets/Scenes/Main.unity] --args "-apply"
    //        dotasset.py RemoveMissingScripts --args "-scandir=Assets -apply"
    //        dotasset.py RemoveMissingScripts --args '-spec="<AuditMissingReference fix spec>" -apply'
    // Documentation~/Migrate.md
    public sealed class RemoveMissingScriptsCommand : DotAssetCommand
    {
        public override string Summary
        {
            get { return "Removes Missing Script components from prefabs and scenes, and such sub-objects from .asset files"; }
        }

        public override IEnumerable<string> Arguments
        {
            get { return new[] { "scandir", "spec" }; }
        }

        public override ExitCode Execute(RunContext ctx)
        {
            System.Func<string, bool> filter = p => AssetScan.HasExtension(p, ".prefab", ".unity", ".asset");
            var entries = new List<string>(ctx.Assets);
            if (ctx.Args.Has("spec"))
            {
                // AuditMissingReference's fix spec: {"Files": [...]}
                Newtonsoft.Json.Linq.JObject spec;
                if (!Spec.Load(ctx, out spec))
                {
                    return ExitCode.Refused;
                }
                string strays = Json.UnknownKeys(spec, "Files");
                if (strays != null)
                {
                    ctx.Log.Error("spec: " + strays);
                    return ExitCode.Refused;
                }
                var files = Json.Get(spec, "Files") as Newtonsoft.Json.Linq.JArray;
                if (files == null)
                {
                    ctx.Log.Error("the spec has no \"Files\" array");
                    return ExitCode.Refused;
                }
                if (files.Any(f => f.Type != Newtonsoft.Json.Linq.JTokenType.String || string.IsNullOrEmpty((string)f)))
                {
                    ctx.Log.Error("\"Files\" is an array of asset path strings");
                    return ExitCode.Refused;
                }
                if (!Spec.SafePaths(ctx, "Files", files.Select(f => (string)f)))
                {
                    return ExitCode.Refused;
                }
                entries.AddRange(files.Select(f => (string)f));
                if (entries.Count == 0)
                {
                    // An emptied fix spec means "nothing to clean", never "clean the whole project".
                    ctx.Log.Info("the spec lists no files, nothing to do");
                    return ExitCode.Success;
                }
            }
            if (entries.Count == 0 && !ctx.Args.Has("scandir"))
            {
                ctx.Log.Error("RemoveMissingScripts needs AssetList, -spec or -scandir. It does not clean all of Assets unasked");
                return ExitCode.Refused;
            }
            foreach (string skipped in entries.Where(e => !AssetDatabase.IsValidFolder(e) && !filter(e)))
            {
                ctx.Log.Warn(skipped + " is not a prefab, scene or .asset file, a missing script there needs RemapScript");
            }
            List<string> paths = entries.Count > 0
                ? MissingScripts.Expand(entries, filter, ctx.Log).Where(filter).ToList()
                : AssetScan.All(AssetScan.Roots(ctx.Args), filter);
            int total = 0;
            for (int i = 0; i < paths.Count; i++)
            {
                string path = paths[i];
                ctx.Progress(i, paths.Count, path);
                ctx.BeginTarget();
                string error;
                int removed;
                bool ok = path.EndsWith(".unity") ? Scene(ctx, path, out removed, out error)
                    : AssetScan.HasExtension(path, ".asset") ? Asset(ctx, path, out removed, out error) : Prefab(ctx, path, out removed, out error);
                // Nothing is saved when nothing is removed, so an error Unity logged as it loaded the file does not count.
                if (!ok || (ctx.DryRun && removed > 0 && ctx.TargetFailed()))
                {
                    ctx.FailTarget(path, UnusableScripts.Explain(error ?? ctx.TargetError, path));
                    continue;
                }
                if (!ctx.DryRun && removed > 0)
                {
                    ctx.WarnIfSavedWithErrors(path);
                }
                if (removed > 0)
                {
                    ctx.PlanFile("rewrite", path, removed + (AssetScan.HasExtension(path, ".asset") ? " object(s) with a missing script" : " missing script component(s)"));
                }
                total += removed;
            }
            ctx.Log.Info((ctx.DryRun ? "would remove " : "removed ") + total + " missing script(s) in " + paths.Count + " file(s) checked");
            return ctx.FailedTargets.Count > 0 ? ExitCode.Failed : ExitCode.Success;
        }

        // A missing script of the file itself, not one a prefab instance has from its prefab or was given as an override.
        static bool Removable(GameObject go)
        {
            return GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(go) > 0
                && (!PrefabUtility.IsPartOfPrefabInstance(go) || PrefabUtility.IsAddedGameObjectOverride(go));
        }

        static int Clean(RunContext ctx, string path, IEnumerable<GameObject> roots, bool useUndo, bool dryRun)
        {
            int removed = 0;
            var scripts = new UnusableScripts();
            List<GameObject> all = roots.SelectMany(HierarchyPath.DepthFirst).ToList();
            var intact = new HashSet<GameObject>();
            foreach (GameObject go in all)
            {
                UnusableScripts.Cause cause = scripts.Intact(go, path);
                if (cause != null)
                {
                    intact.Add(go);
                    ctx.Log.Warn(UnusableScripts.Left(go, path, cause));
                }
            }
            if (intact.Count > 0 && AssetScan.HasExtension(path, ".prefab"))
            {
                int others = all.Where(go => !intact.Contains(go)).Sum(go => GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(go));
                if (others > 0)
                {
                    ctx.Log.Warn(path + ": its " + others + " other missing script(s) are left as they are too, Unity saves no prefab that keeps one");
                }
                return 0;
            }
            foreach (GameObject go in all.Where(go => !intact.Contains(go)))
            {
                int missing = GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(go);
                if (missing == 0)
                {
                    continue;
                }
                if (!Removable(go))
                {
                    var source = PrefabUtility.GetCorrespondingObjectFromSource(go);
                    var original = PrefabUtility.GetCorrespondingObjectFromOriginalSource(go);
                    int inherited = source != null ? GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(source) : 0;
                    if (missing > inherited)
                    {
                        // Added as an override on this instance: they belong to this file, but are not removed here.
                        ctx.Log.Warn(path + ": " + HierarchyPath.Of(go) + " has " + (missing - inherited) + " missing-script component(s) added on the prefab instance, left as they are. "
                            + "DotAsset does not remove instance overrides, remove them in the Inspector, unpack the instance, or RemapScript their GUID");
                    }
                    if (inherited > 0)
                    {
                        ctx.Log.Warn(path + ": " + HierarchyPath.Of(go) + " has " + inherited + " missing script(s) from its source prefab " + (original != null ? AssetDatabase.GetAssetPath(original) : "?") + ", clean that prefab");
                    }
                    continue;
                }
                ctx.Log.Info(path + ": " + HierarchyPath.Of(go) + " has " + missing + " missing script(s)");
                if (!dryRun)
                {
                    if (useUndo)
                    {
                        // The full hierarchy record also captures the component list, a plain object record does not.
                        Undo.RegisterFullObjectHierarchyUndo(go, "Remove missing scripts");
                    }
                    GameObjectUtility.RemoveMonoBehavioursWithMissingScript(go);
                }
                removed += missing;
            }
            return removed;
        }

        // Sub-objects of an .asset, found in its text, so a binary file has none.
        static bool Asset(RunContext ctx, string path, out int removed, out string error)
        {
            removed = 0;
            error = null;
            List<MissingScripts.Entry> missing;
            string skipped;
            try
            {
                missing = MissingScripts.InAsset(path);
                skipped = missing.Count == 0 ? null : MissingScripts.NotRemovable(path, missing);
            }
            catch (System.Exception e) when (e is System.IO.IOException || e is System.UnauthorizedAccessException)
            {
                error = "cannot read the file: " + e.Message;
                return false;
            }
            if (missing.Count == 0)
            {
                return true;
            }
            if (skipped != null)
            {
                ctx.Log.Warn(path + ": " + missing.Count + " missing script(s) left as they are, " + skipped);
                return true;
            }
            error = WriteTarget.Refused(ctx, path);
            if (error != null)
            {
                return false;
            }
            foreach (MissingScripts.Entry entry in missing)
            {
                ctx.Log.Info(path + ": " + entry.Label + " has a missing script" + (entry.Class.Length > 0 ? ", its class was " + entry.Class : string.Empty));
            }
            if (ctx.DryRun)
            {
                removed = missing.Count;
                return true;
            }
            if (!RunContext.TryKeep(path, out error))
            {
                return false;
            }
            int gone;
            using (RunDispatcher.MuteEngineLog())
            {
                gone = MissingScripts.Remove(path);
            }
            Object main = AssetDatabase.LoadMainAssetAtPath(path);
            if (gone != missing.Count)
            {
                error = "Unity would remove " + gone + " object(s), the file has " + missing.Count + " with a missing script";
            }
            else
            {
                // Unity removes them in memory only.
                EditorUtility.SetDirty(main);
                ctx.BeforeSave(path, main);
                AssetDatabase.SaveAssetIfDirty(main);
                if (ctx.Saved(out error))
                {
                    removed = gone;
                    return true;
                }
            }
            // Reads the file again, so that no later save writes the removal after all.
            foreach (Object o in AssetDatabase.LoadAllAssetsAtPath(path).Where(o => o != null))
            {
                EditorUtility.ClearDirty(o);
            }
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            return false;
        }

        static bool Prefab(RunContext ctx, string path, out int removed, out string error)
        {
            removed = 0;
            using (PrefabSession session = PrefabSession.Open(path, out error))
            {
                if (session == null)
                {
                    return false;
                }
                removed = Clean(ctx, path, new[] { session.Root }, false, ctx.DryRun);
                if (removed == 0 || ctx.DryRun)
                {
                    return true;
                }
                return ctx.ReadyToSave(out error) && session.Save(out error);
            }
        }

        static bool Scene(RunContext ctx, string path, out int removed, out string error)
        {
            removed = 0;
            using (SceneSession session = SceneSession.Open(path, ctx.RunName, out error))
            {
                if (session == null)
                {
                    return false;
                }
                GameObject[] roots = session.Scene.GetRootGameObjects();
                if (!ctx.DryRun && session.UseUndo && roots.SelectMany(HierarchyPath.DepthFirst).Any(Removable) && !session.CanSave(out error))
                {
                    return false;
                }
                removed = Clean(ctx, path, roots, session.UseUndo, ctx.DryRun);
                if (removed == 0 || ctx.DryRun)
                {
                    return true;
                }
                return ctx.ReadyToSave(out error) && session.Save(out error);
            }
        }
    }
}
