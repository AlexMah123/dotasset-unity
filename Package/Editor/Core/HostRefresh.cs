using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace DotAsset
{
    // Before a queued task runs, the files another program wrote (a script, a PNG) are imported, as a focused editor
    // would on its own. A refresh reads a file changed on disk over the asset in memory, without asking, and shows a
    // modal dialog for an open scene or the prefab in Prefab Mode. So none is made while an asset or Prefab Mode holds
    // unsaved changes, or a scene open in the editor was changed on disk.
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
            // Unsaved work an import could read over, or an open scene that could not be compared with its file.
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
            UnsavedWindows.BeforeRefresh();
            OpenGraphs.Watch();
            AssetDatabase.Refresh();
            OpenGraphs.TakeBack();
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
                yield return Unsaved(stage.assetPath, stage.assetPath + " is open in Prefab Mode with unsaved changes",
                    "Save or discard them first");
            }
            foreach (string path in DirtyFiles().Where(p => !headless || !IsDynamicFont(p)))
            {
                yield return Unsaved(path, path + " has unsaved changes in the editor", OpenWork.SaveHow(path));
            }
        }

        // Unsaved work in an asset stops the refresh even when its file is as Unity knows it: a material whose file only
        // got a new date, and a prefab whose base or script changed, were seen to lose it. Unity does not tell which
        // assets a refresh will read again.
        static KeyValuePair<Held, string> Unsaved(string path, string what, string remedy)
        {
            return Compare(path) == Held.Changed
                ? Found(Held.Changed, what + " and was changed on disk. " + remedy)
                : Found(Held.Unproven, what + ", which an import could read over. " + remedy);
        }

        static KeyValuePair<Held, string> Found(Held held, string text)
        {
            return new KeyValuePair<Held, string>(held, text);
        }

        // A font asset that takes in each new letter a text lays out, which marks it as changed though nobody changed it. The
        // letters come again with the next text. Read by its field, TextMeshPro may not be in the project.
        internal static bool IsDynamicFont(string path)
        {
            Type type = AssetDatabase.GetMainAssetTypeAtPath(path);
            if (type == null || (type.FullName != "TMPro.TMP_FontAsset" && type.FullName != "UnityEngine.TextCore.Text.FontAsset"))
            {
                return false;
            }
            using (var font = new SerializedObject(AssetDatabase.LoadMainAssetAtPath(path)))
            {
                SerializedProperty mode = font.FindProperty("m_AtlasPopulationMode");
                return mode != null && mode.intValue != 0;
            }
        }

        // Files of the project that hold unsaved changes in memory: main and sub-assets, import settings, project settings.
        internal static List<string> DirtyFiles()
        {
            return DirtyObjects().Select(o => o.Value).Distinct().OrderBy(p => p, StringComparer.Ordinal).ToList();
        }

        internal static IEnumerable<KeyValuePair<Object, string>> DirtyObjects()
        {
            foreach (Object o in Resources.FindObjectsOfTypeAll<Object>())
            {
                if (EditorUtility.IsDirty(o) && EditorUtility.IsPersistent(o))
                {
                    string path = AssetDatabase.GetAssetPath(o);
                    if ((path.StartsWith(SettingsFile.Folder, StringComparison.Ordinal) && !SettingsFile.IsAsOnDisk(o, path))
                        || ((path.StartsWith("Assets/", StringComparison.Ordinal) || path.StartsWith("Packages/", StringComparison.Ordinal)) && CanBeSaved(o, path)))
                    {
                        yield return new KeyValuePair<Object, string>(o, path);
                    }
                }
            }
        }

        // The files Unity would write over as it closes: unsaved changes in memory, and changed on disk since.
        internal static List<string> UnsavedOverChanged()
        {
            return DirtyFiles().Where(p => Compare(p) == Held.Changed).ToList();
        }

        // Before a forced quit. Unity saves what is marked dirty, without the mark the file on disk stays. Nothing is
        // imported: that could rebuild other assets, and drop the unsaved changes in them that are still to be saved.
        internal static void DropUnsavedOverChanged()
        {
            var changed = new HashSet<string>(UnsavedOverChanged());
            foreach (KeyValuePair<Object, string> found in DirtyObjects().Where(o => changed.Contains(o.Value)).ToList())
            {
                EditorUtility.ClearDirty(found.Key);
            }
        }

        // URP's shader graphs stay marked dirty after their import, and TextMeshPro marks the texture of a .ttf when it
        // draws text. What an importer built from a font, a texture, a model or the like is never saved back to the file,
        // and a read-only package takes no save either, so neither holds a user's work. Unity's own formats are saved to
        // their file, the VFX Graph window does edit a .vfx in memory, and import settings are the user's.
        internal static bool CanBeSaved(Object o, string path)
        {
            bool importResult = !(o is AssetImporter) && AssetScan.HasSourceImporter(path)
                && !AssetScan.HasExtension(path, ".vfx") && !AssetScan.HasExtension(path, AssetScan.YamlExtensions);
            return !importResult && ReadOnly.Reason(path) == null;
        }

        // Unity keeps a hash of each file and .meta as it last imported or saved them. Comparing contents also finds a
        // file written with an old date, and lets one through that was only touched. The methods are internal, in
        // 2022.3 to 6000.7. Without them, or with an unknown hash, an open scene stops the refresh.
        static readonly MethodInfo FileHash = Internal(typeof(AssetDatabase), "GetSourceAssetFileHash", typeof(string));
        static readonly MethodInfo MetaHash = Internal(typeof(AssetDatabase), "GetSourceAssetMetaFileHash", typeof(string));
        // xxHash3, which 6000.7 uses. Older versions use the one behind Hash128.Compute.
        static readonly MethodInfo X3Hash = Internal(typeof(AssetDatabase).Assembly.GetType("UnityEditor.Build.Content.UnifiedBuildPipelineInternalApi"),
            "X3HashData", typeof(byte).MakePointerType(), typeof(ulong));
        // A file of this package that nobody edits, it tells which hash this Unity uses.
        const string KnownFile = "Packages/com.alexmah.dotasset/package.json";
        static Func<byte[], Hash128> hashInUse;

        static MethodInfo Internal(Type type, string name, params Type[] arguments)
        {
            MethodInfo method = type == null ? null : type.GetMethod(name,
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, arguments, null);
            return method != null && method.ReturnType == typeof(Hash128) ? method : null;
        }

        static Hash128 X3(byte[] data)
        {
            GCHandle pinned = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                return (Hash128)X3Hash.Invoke(null, new object[] { pinned.AddrOfPinnedObject(), (ulong)data.Length });
            }
            finally
            {
                pinned.Free();
            }
        }

        static Hash128 KeptHash(MethodInfo method, string path)
        {
            return (Hash128)method.Invoke(null, new object[] { AssetDatabase.AssetPathToGUID(path) });
        }

        // Null when no known hash gives what Unity kept for the known file.
        static Func<byte[], Hash128> HashInUse()
        {
            if (hashInUse == null && FileHash != null && MetaHash != null)
            {
                byte[] known = File.ReadAllBytes(DotAssetPaths.Absolute(KnownFile));
                Hash128 kept = KeptHash(FileHash, KnownFile);
                if (Hash128.Compute(known) == kept)
                {
                    hashInUse = data => Hash128.Compute(data);
                }
                else if (X3Hash != null && X3(known) == kept)
                {
                    hashInUse = X3;
                }
            }
            return hashInUse;
        }

        internal static Held Compare(string path)
        {
            try
            {
                string abs = DotAssetPaths.Absolute(path);
                if (!File.Exists(abs) && AssetDatabase.GetMainAssetTypeAtPath(path) == null)
                {
                    // Deleted, and Unity knows: an open scene stays open, with no file a refresh could read over it.
                    return Held.Nothing;
                }
                Func<byte[], Hash128> hash = HashInUse();
                Hash128 file = hash == null ? default(Hash128) : KeptHash(FileHash, path);
                if (!file.isValid)
                {
                    return Held.Unproven;
                }
                if (!File.Exists(abs) || hash(File.ReadAllBytes(abs)) != file)
                {
                    return Held.Changed;
                }
                // Project settings have no .meta.
                Hash128 meta = KeptHash(MetaHash, path);
                if (meta.isValid && (!File.Exists(abs + ".meta") || hash(File.ReadAllBytes(abs + ".meta")) != meta))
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

    // The errors of the last script compile. It causes no domain reload then: the last good build keeps running, and a
    // type written since is not in it. Kept in SessionState, a reload for another reason does not fix them.
    [InitializeOnLoad]
    internal static class CompileErrors
    {
        const string Key = "DotAsset.CompileErrors";

        static CompileErrors()
        {
            CompilationPipeline.compilationStarted += context => SessionState.EraseString(Key);
            CompilationPipeline.assemblyCompilationFinished += (assembly, messages) => Add(messages);
        }

        static void Add(CompilerMessage[] messages)
        {
            string[] errors = messages.Where(m => m.type == CompilerMessageType.Error).Select(m => m.message.Split('\n')[0].Trim()).ToArray();
            if (errors.Length > 0)
            {
                SessionState.SetString(Key, SessionState.GetString(Key, string.Empty) + string.Join("\n", errors) + "\n");
            }
        }

        static string[] Known
        {
            get { return SessionState.GetString(Key, string.Empty).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries); }
        }

        // What every run warns while the scripts do not compile, null when they do.
        public static string Warning
        {
            get { return WarningFor(EditorUtility.scriptCompilationFailed, Known); }
        }

        // What a type that was not found adds, null when the scripts compile.
        public static string Hint
        {
            get { return EditorUtility.scriptCompilationFailed ? "the scripts do not compile: " + First(Known) : null; }
        }

        public static string WarningFor(bool failed, IList<string> errors)
        {
            if (!failed)
            {
                return null;
            }
            return "the scripts do not compile, this run used the last good build: " + First(errors)
                + (errors.Count > 1 ? " (and " + (errors.Count - 1) + " more)" : string.Empty);
        }

        static string First(IList<string> errors)
        {
            return errors.Count > 0 ? errors[0] : "the errors are in Unity's Console";
        }
    }
}
