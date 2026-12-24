using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DotAsset
{
    // What an open scene holds that Unity cannot load: components whose script is missing, and [SerializeReference] data
    // of a missing type. Unity keeps their saved values, but its undo does not bring them back: after a revert the next
    // save writes the scene without them.
    internal struct SceneGhosts
    {
        // Scripts of a prefab instance count too. Their values are in the prefab and safe, so they only cost the copy.
        public int Scripts;
        public int References;

        public bool Any
        {
            get { return Scripts > 0 || References > 0; }
        }

        public static SceneGhosts In(Scene scene)
        {
            var found = new SceneGhosts();
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (MonoBehaviour c in root.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (c != null && SerializationUtility.HasManagedReferencesWithMissingTypes(c))
                    {
                        found.References += SerializationUtility.GetManagedReferencesWithMissingTypes(c).Length;
                    }
                }
                foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
                {
                    found.Scripts += GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject);
                }
            }
            return found;
        }

        // Whether scene, reverted to what its file holds, lost some of these values. Nothing in Unity shows the values of
        // a missing script but a save, so the scene is saved to a copy under Temp/ and compared with its file.
        public bool LostIn(Scene scene)
        {
            SceneGhosts now = In(scene);
            if (now.Scripts != Scripts || now.References != References)
            {
                return true;
            }
            if (Scripts == 0)
            {
                return false;
            }
            string copy = "Temp/DotAssetScene" + Guid.NewGuid().ToString("N") + ".unity";
            try
            {
                using (RunDispatcher.MuteEngineLog())
                {
                    if (!EditorSceneManager.SaveScene(scene, copy, true))
                    {
                        return true;
                    }
                }
                string before = Read(scene.path);
                string after = Read(copy);
                return MissingScripts.NotLoaded(scene.GetRootGameObjects(), MissingScripts.Entries(before))
                    .Any(e => MissingScripts.Body(before, e.LocalId) != MissingScripts.Body(after, e.LocalId));
            }
            catch (Exception)
            {
                // Not known, so it counts as lost.
                return true;
            }
            finally
            {
                File.Delete(DotAssetPaths.Absolute(copy));
            }
        }

        // The save may have failed because another program has the file open for writing, it can be read all the same.
        static string Read(string path)
        {
            using (var reader = new StreamReader(new FileStream(DotAssetPaths.Absolute(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)))
            {
                return reader.ReadToEnd();
            }
        }
    }

    // A scene file loaded out of sight, next to the open scene of the same path. Closing it drops every change.
    internal sealed class SceneCopy : IDisposable
    {
        public Scene Scene { get; private set; }

        public static SceneCopy Open(string path, out string error)
        {
            error = null;
            Scene scene = default(Scene);
            try
            {
                // The open scene said the same about its missing scripts when it was loaded.
                using (RunDispatcher.MuteEngineLog())
                {
                    scene = Load(path);
                }
            }
            catch (Exception e)
            {
                error = (e.InnerException ?? e).Message;
            }
            if (scene.IsValid() && scene.isLoaded)
            {
                return new SceneCopy { Scene = scene };
            }
            error = path + " holds missing scripts or types, whose values a failed or dry run would lose in the open scene, and Unity could not load a copy to try the ops on"
                + (error == null ? string.Empty : " (" + error + ")") + ". Open another scene with --open-scene, then run it again";
            return null;
        }

        static Scene Load(string path)
        {
#if UNITY_6000_0_OR_NEWER
            return EditorSceneManager.OpenPreviewScene(path);
#else
            // The same method, internal before Unity 6.
            var method = typeof(EditorSceneManager).GetMethod("OpenPreviewScene",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public,
                null, new[] { typeof(string) }, null);
            if (method == null)
            {
                throw new NotSupportedException("this Unity version has no OpenPreviewScene");
            }
            return (Scene)method.Invoke(null, new object[] { path });
#endif
        }

        public void Dispose()
        {
            if (Scene.IsValid())
            {
                using (RunDispatcher.MuteEngineLog())
                {
                    EditorSceneManager.ClosePreviewScene(Scene);
                }
                Scene = default(Scene);
            }
        }
    }
}
