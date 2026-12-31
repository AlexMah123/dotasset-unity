using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DotAsset
{
    // The asset files a run changed in memory and did not save. A --serve host would take them for unsaved work and refuse
    // every writing run after it, and Unity would save them as it closes. Made before the run, asked after it.
    internal sealed class Leftovers
    {
        readonly HashSet<string> before = new HashSet<string>(HostRefresh.DirtyFiles(), StringComparer.Ordinal);
        readonly List<string> marked = UrpSave.Marked;

        // Headless, what a failed or dry run left is put back to what the files on disk have. What a run that succeeded left
        // stays, and in an open editor everything does. Returns the warning, or null. Nothing that was unsaved before the
        // run is touched, nor an open scene.
        public string AfterRun(bool failed, bool dryRun)
        {
            // A material the run imported is marked by URP, not by the run, and importing it again would only repeat that.
            var urp = new HashSet<string>(UrpSave.Marked.Except(marked), StringComparer.Ordinal);
            var left = HostRefresh.DirtyObjects().Where(o => !before.Contains(o.Value) && !urp.Contains(o.Value))
                .GroupBy(o => o.Value).OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
            if (!failed && !dryRun)
            {
                left.RemoveAll(g => HostRefresh.IsDynamicFont(g.Key));
            }
            if (left.Count == 0)
            {
                return null;
            }
            if (!failed && !dryRun)
            {
                return "the run changed " + UrpSave.Names(left.Select(g => g.Key).ToList()) + " and did not save it, the file on disk is as before."
                    + " Call AssetDatabase.SaveAssetIfDirty in the run";
            }
            var dropped = new List<string>();
            var kept = new List<string>();
            foreach (var file in left)
            {
                (SceneSession.Headless && Drop(file.Key, file.Select(o => o.Key).ToList()) ? dropped : kept).Add(file.Key);
            }
            string run = failed ? "the failed run" : "the dry run";
            return (dropped.Count == 0 ? string.Empty : run + " left unsaved changes in " + UrpSave.Names(dropped) + ". They were dropped, the values are those on disk again")
                + (dropped.Count > 0 && kept.Count > 0 ? ". " : string.Empty)
                + (kept.Count == 0 ? string.Empty : run + " left unsaved changes in " + UrpSave.Names(kept) + ". " + OpenWork.SaveHow(kept[0]));
        }

        // Unity has no one call for this: an import reads a prefab again but not a ScriptableObject, unloading works for
        // everything but a prefab, and settings are never unloaded.
        bool Drop(string path, List<Object> changed)
        {
            bool prefab = changed.Any(o => o is GameObject || o is Component);
            bool settings = SettingsFile.Is(path);
            if (!File.Exists(DotAssetPaths.Absolute(path)) || (!settings && path.StartsWith(SettingsFile.Folder, StringComparison.Ordinal))
                || (prefab && UsedByUnsaved(path)))
            {
                return false;
            }
            try
            {
                using (RunDispatcher.MuteEngineLog())
                {
                    if (settings)
                    {
                        SettingsFile.Reload(path);
                        return true;
                    }
                    foreach (Object o in changed)
                    {
                        // Without the mark first, or an import saves the import settings it finds changed.
                        EditorUtility.ClearDirty(o);
                    }
                    foreach (Object o in changed.Where(o => !(o is GameObject) && !(o is Component)))
                    {
                        Resources.UnloadAsset(o);
                    }
                    if (prefab)
                    {
                        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                    }
                }
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // The import of a prefab also builds the prefabs made from it again, over what was unsaved in them before the run.
        bool UsedByUnsaved(string path)
        {
            return before.Any(p => AssetScan.HasExtension(p, ".prefab") && AssetDatabase.GetDependencies(p, true).Contains(path, StringComparer.OrdinalIgnoreCase));
        }
    }
}
