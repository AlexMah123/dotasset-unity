using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace DotAsset
{
    // Before a queued task runs, the files another program wrote (a script, a PNG) are imported, as a focused editor
    // would on its own. A refresh reads a file changed on disk over the asset in memory, without asking, and shows a
    // modal dialog for an open scene or the prefab in Prefab Mode. So none is made while unsaved work, or a scene open
    // in the editor, sits on a file that changed on disk.
    internal static class HostRefresh
    {
        public enum Step
        {
            // Take the task as things are.
            Skip,
            // Refresh first, then take the task on a later tick, after the import, compile and domain reload.
            Refresh,
            // No refresh, the run goes on and says so.
            Warn,
            // No refresh, and a run that could write is refused.
            Refuse,
        }

        // What stands in the way of a refresh.
        public enum Held
        {
            Nothing,
            // Unsaved work whose file could not be compared with what Unity imported.
            Unproven,
            // Unsaved work, or an open scene, whose file is not the one Unity imported.
            Changed,
        }

        const string DoneKey = "DotAsset.RefreshedFor";

        // auto, a missing or an unknown mode: always in a headless host, in an editor only when its Auto Refresh is on.
        public static Step Decide(string mode, bool headless, bool autoRefresh, Held held, bool writes)
        {
            if (mode == "never" || (mode != "always" && !headless && !autoRefresh))
            {
                return Step.Skip;
            }
            if (held == Held.Nothing)
            {
                return Step.Refresh;
            }
            return held == Held.Changed && writes ? Step.Refuse : Step.Warn;
        }

        // What to do before the task runs, with the reason for Warn and Refuse. Skip once it was refreshed for, which
        // is kept over the domain reload the refresh may cause.
        public static Step Before(string id, JObject task, bool headless, out string reason)
        {
            reason = null;
            if (SessionState.GetString(DoneKey, string.Empty) == id)
            {
                return Step.Skip;
            }
            string mode = Json.Str(task, "Refresh", "auto");
            bool auto = AutoRefresh;
            bool writes = Groups.CouldWrite(Json.Str(task, "RunName"), Json.Str(task, "ExtraArgs", string.Empty));
            if (Decide(mode, headless, auto, Held.Nothing, writes) == Step.Skip)
            {
                return Step.Skip;
            }
            return Decide(mode, headless, auto, Look(headless, out reason), writes);
        }

        public static void Refresh(string id)
        {
            // Set first, the refresh may end in a domain reload.
            SessionState.SetString(DoneKey, id);
            AssetDatabase.Refresh();
        }

        // Preferences > Asset Pipeline > Auto Refresh. kAutoRefresh is the older on/off value.
        static bool AutoRefresh
        {
            get { return EditorPrefs.GetInt("kAutoRefreshMode", EditorPrefs.GetBool("kAutoRefresh", true) ? 1 : 0) != 0; }
        }

        // A changed file counts before one that could not be compared.
        public static Held Look(bool headless, out string reason)
        {
            Held worst = Held.Nothing;
            reason = null;
            foreach (KeyValuePair<Held, string> found in Findings(headless))
            {
                if (found.Key > worst)
                {
                    worst = found.Key;
                    reason = found.Value;
                }
                if (worst == Held.Changed)
                {
                    break;
                }
            }
            return worst;
        }

        static IEnumerable<KeyValuePair<Held, string>> Findings(bool headless)
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                // Nobody works in a headless host and no dialog shows there, only changes are worth keeping.
                if (!scene.isLoaded || string.IsNullOrEmpty(scene.path) || (headless && !scene.isDirty))
                {
                    continue;
                }
                Held held = Compare(scene.path);
                if (held == Held.Changed)
                {
                    yield return Found(held, File.Exists(DotAssetPaths.Absolute(scene.path))
                        ? scene.path + " is open and was changed on disk. Load the disk version with --open-scene " + scene.path
                            + " (--force discards unsaved changes), or save the open one"
                        : scene.path + " is open and was deleted on disk. Save it to write it again, or open another scene with --open-scene");
                }
                else if (held == Held.Unproven)
                {
                    yield return Found(held, scene.path + " is open and could not be compared with its file");
                }
            }

            PrefabStage stage = PrefabStageUtility.GetCurrentPrefabStage();
            if (stage != null && stage.scene.isDirty)
            {
                Held held = Compare(stage.assetPath);
                if (held != Held.Nothing)
                {
                    yield return Found(held, stage.assetPath + " is open in Prefab Mode with unsaved changes and " + (held == Held.Changed
                        ? "was changed on disk. Save or discard them first"
                        : "could not be compared with its file. Save or discard them first"));
                }
            }

            foreach (string path in DirtyFiles())
            {
                // An edited prefab is also read again when a prefab or model it is built from changes.
                foreach (string source in new[] { path }.Concat(SourcesOf(path)))
                {
                    Held held = Compare(source);
                    if (held != Held.Nothing)
                    {
                        yield return Found(held, path + " has unsaved changes in the editor and "
                            + (source == path ? string.Empty : source + ", which it is built from, ")
                            + (held == Held.Changed ? "was changed on disk" : "could not be compared with its file")
                            + ". Save them (File > Save Project), or discard them with Reimport on the asset");
                    }
                }
            }
        }

        static KeyValuePair<Held, string> Found(Held held, string text)
        {
            return new KeyValuePair<Held, string>(held, text);
        }

        // Files of the project that hold unsaved changes in memory: main and sub-assets, import settings, project settings.
        static List<string> DirtyFiles()
        {
            return Resources.FindObjectsOfTypeAll<Object>()
                .Where(o => EditorUtility.IsDirty(o) && EditorUtility.IsPersistent(o))
                .Select(AssetDatabase.GetAssetPath)
                .Where(p => p.StartsWith("Assets/", StringComparison.Ordinal) || p.StartsWith("Packages/", StringComparison.Ordinal)
                    || p.StartsWith("ProjectSettings/", StringComparison.Ordinal))
                .Distinct().OrderBy(p => p, StringComparer.Ordinal).ToList();
        }

        static IEnumerable<string> SourcesOf(string path)
        {
            if (AssetDatabase.GetMainAssetTypeAtPath(path) != typeof(GameObject))
            {
                return new string[0];
            }
            return AssetDatabase.GetDependencies(path, true)
                .Where(d => d != path && AssetDatabase.GetMainAssetTypeAtPath(d) == typeof(GameObject));
        }

        // Unity keeps the hash of each file and .meta as it last imported or saved them, the same Hash128 of the bytes.
        // Comparing contents also finds a file written with an old date, and lets one through that was only touched.
        // Internal, in 2022.3 to 6000.7. A Unity without it compares nothing, so no refresh runs next to unsaved work.
        static readonly MethodInfo FileHash = HashMethod("GetSourceAssetFileHash");
        static readonly MethodInfo MetaHash = HashMethod("GetSourceAssetMetaFileHash");

        static MethodInfo HashMethod(string name)
        {
            MethodInfo method = typeof(AssetDatabase).GetMethod(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
                null, new[] { typeof(string) }, null);
            return method != null && method.ReturnType == typeof(Hash128) ? method : null;
        }

        static Held Compare(string path)
        {
            try
            {
                if (FileHash == null || MetaHash == null)
                {
                    return Held.Unproven;
                }
                var guid = new object[] { AssetDatabase.AssetPathToGUID(path) };
                var file = (Hash128)FileHash.Invoke(null, guid);
                if (!file.isValid)
                {
                    return Held.Unproven;
                }
                string abs = DotAssetPaths.Absolute(path);
                if (!File.Exists(abs) || Hash128.Compute(File.ReadAllBytes(abs)) != file)
                {
                    return Held.Changed;
                }
                // Project settings have no .meta.
                var meta = (Hash128)MetaHash.Invoke(null, guid);
                if (meta.isValid && (!File.Exists(abs + ".meta") || Hash128.Compute(File.ReadAllBytes(abs + ".meta")) != meta))
                {
                    return Held.Changed;
                }
                return Held.Nothing;
            }
            catch (Exception)
            {
                // Held by another program, or refused by Unity.
                return Held.Unproven;
            }
        }
    }
}
