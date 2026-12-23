using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DotAsset
{
    // The content of its file each open scene was read from or saved to. Another program can change the file while the
    // scene stays open, and the next save of the open copy would put the old content back. Unity does not tell: a
    // --serve host imports the new file and keeps the old copy, and the Unity CLI's route imports nothing before a run.
    [InitializeOnLoad]
    internal static class OpenSceneFiles
    {
        // SessionState lives through a domain reload, as the open scenes do.
        const string Key = "DotAsset.OpenSceneFile.";

        static OpenSceneFiles()
        {
            EditorSceneManager.sceneOpened += (scene, mode) => Note(scene.path);
            EditorSceneManager.sceneSaved += scene => Note(scene.path);
        }

        // The open copy and the file at path hold the same now. Kept by GUID, a moved scene stays the same scene.
        public static void Note(string path)
        {
            string guid = AssetDatabase.AssetPathToGUID(path);
            if (!string.IsNullOrEmpty(guid))
            {
                SessionState.SetString(Key + guid, Content(path) ?? string.Empty);
            }
        }

        // Why the open copy of the scene at path must not be saved, or null when the scene is not open or its file is the
        // one it came from. A new date alone is no change.
        public static string Changed(string path)
        {
            Scene scene = SceneManager.GetSceneByPath(path);
            if (!scene.IsValid() || !scene.isLoaded)
            {
                return null;
            }
            string known = SessionState.GetString(Key + AssetDatabase.AssetPathToGUID(path), string.Empty);
            string now = Content(path);
            // Not noted: the scene was open before this package was loaded.
            bool changed = known.Length == 0 ? HostRefresh.Compare(path) == HostRefresh.Held.Changed : now != null && now != known;
            return changed ? path + " is open and was changed on disk. Load the disk version with --open-scene " + path : null;
        }

        // Null for a file that cannot be read now. A save would fail on it as well.
        static string Content(string path)
        {
            try
            {
                string abs = DotAssetPaths.Absolute(path);
                return File.Exists(abs) ? Hash128.Compute(File.ReadAllBytes(abs)).ToString() : "absent";
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return null;
            }
        }
    }
}
