using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace DotAsset
{
    // All-or-nothing writes. Each session holds one target. Save() writes it, disposing without Save() drops every change.
    public interface IEditSession : IDisposable
    {
        bool Save(out string error);
    }

    // A prefab loaded into an isolated preview scene. Dropping it is free, nothing touched the asset.
    public sealed class PrefabSession : IEditSession
    {
        public GameObject Root { get; private set; }
        public string Path { get; private set; }

        PrefabSession()
        {
        }

        public static PrefabSession Open(string path, out string error)
        {
            error = null;
            var asset = AssetDatabase.LoadMainAssetAtPath(path) as GameObject;
            if (asset == null)
            {
                error = "no prefab at " + path + AssetScan.Waiting(path);
                return null;
            }
            PrefabAssetType type = PrefabUtility.GetPrefabAssetType(asset);
            if (type == PrefabAssetType.Model)
            {
                error = path + " is a model, its hierarchy comes from the importer. Make a prefab variant of it to edit";
                return null;
            }
            if (type == PrefabAssetType.NotAPrefab || type == PrefabAssetType.MissingAsset)
            {
                error = path + " is not an editable prefab";
                return null;
            }
            string readOnly = ReadOnly.Reason(path);
            if (readOnly != null)
            {
                error = readOnly;
                return null;
            }
            string unsaved = OpenWork.UnsavedIn(path);
            if (unsaved != null)
            {
                error = unsaved;
                return null;
            }
            GameObject root;
            try
            {
                root = PrefabUtility.LoadPrefabContents(path);
            }
            catch (Exception e)
            {
                error = "Unity could not load the contents of " + path + ": " + e.Message;
                return null;
            }
            if (root == null)
            {
                error = "Unity could not load the contents of " + path;
                return null;
            }
            return new PrefabSession { Root = root, Path = path };
        }

        public bool Save(out string error)
        {
            error = null;
            bool success;
            try
            {
                // Throws on cyclic nesting and on immutable folders, which a dry run never reaches.
                if (!RunContext.TryKeep(Path, out error))
                {
                    return false;
                }
                PrefabUtility.SaveAsPrefabAsset(Root, Path, out success);
            }
            catch (Exception e)
            {
                error = "Unity refused to save " + Path + ": " + e.Message;
                return false;
            }
            if (!success)
            {
                error = "Unity refused to save " + Path;
            }
            return success;
        }

        public void Dispose()
        {
            if (Root != null)
            {
                PrefabUtility.UnloadPrefabContents(Root);
                Root = null;
            }
        }
    }

    // A scene edited in place.
    //   Not loaded: opened additively, closed without saving when dropped.
    //   Loaded in the editor: every change is recorded on one undo group, dropped by reverting the group,
    //   and after Save() the whole run is a single Ctrl+Z.
    public sealed class SceneSession : IEditSession
    {
        public Scene Scene { get; private set; }
        public bool OpenedByUs { get; private set; }
        public bool UseUndo
        {
            get { return !OpenedByUs; }
        }

        // What an open scene holds that a revert would lose, as it was before the run. Nothing for a scene the run opened.
        internal SceneGhosts Ghosts { get; private set; }

        SceneCopy copy;
        int undoGroup;
        string undoName;
        bool saved;
        bool wasListed;
        Scene previousActive;

        // Scenes open in the editor that the current run saved. Unity can still change some of what was just added
        // on a later frame (a new Light gets its baking state), which marks the scene dirty again after the save. The
        // editor queue saves these again once Unity settles, before it reports the run as done (SceneSettle).
        public static readonly System.Collections.Generic.List<string> SavedOpenScenes = new System.Collections.Generic.List<string>();

        SceneSession()
        {
        }

        public static SceneSession Open(string path, string label, out string error)
        {
            error = null;
            if (AssetDatabase.GetMainAssetTypeAtPath(path) != typeof(SceneAsset))
            {
                error = "no scene at " + path + AssetScan.Waiting(path);
                return null;
            }
            string readOnly = ReadOnly.Reason(path);
            if (readOnly != null)
            {
                error = readOnly;
                return null;
            }
            var session = new SceneSession();
            Scene scene = SceneManager.GetSceneByPath(path);
            if (scene.IsValid() && scene.isLoaded)
            {
                if (scene.isDirty)
                {
                    error = path + " is open in the editor with unsaved changes. Save or discard them first";
                    return null;
                }
                error = OpenSceneFiles.Changed(path);
                if (error != null)
                {
                    return null;
                }
                session.OpenedByUs = false;
                session.Ghosts = SceneGhosts.In(scene);
            }
            else
            {
                // Listed in the Hierarchy but unloaded: load it for the run, and leave it listed afterwards.
                session.wasListed = scene.IsValid();
                scene = OpenForRun(path, out error);
                if (!scene.IsValid())
                {
                    return null;
                }
                session.OpenedByUs = true;
            }
            session.Scene = scene;
            // New GameObjects land in the active scene. Make it this one, so creating objects never touches
            // another open scene, then hand the active scene back when the session ends.
            session.previousActive = SceneManager.GetActiveScene();
            if (session.previousActive != scene)
            {
                SceneManager.SetActiveScene(scene);
            }
            session.undoName = "DotAsset: " + label;
            session.StartUndoGroup();
            return session;
        }

        void StartUndoGroup()
        {
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName(undoName);
            undoGroup = Undo.GetCurrentGroup();
        }

        // The scene as its file has it, to try ops on that a revert of the open scene could not take back whole. Open
        // refuses a scene with unsaved changes or a changed file, so both hold the same. Closed with the session, or
        // before by CloseCopy. Not valid, with the reason, when Unity cannot load it.
        internal Scene OpenCopy(out string error)
        {
            copy = SceneCopy.Open(Scene.path, out error);
            return copy == null ? default(Scene) : copy.Scene;
        }

        internal void CloseCopy()
        {
            if (copy == null)
            {
                return;
            }
            // Unity 2022.3 records undo for a duplicate wherever it is.
            Undo.RevertAllDownToGroup(undoGroup);
            copy.Dispose();
            copy = null;
            StartUndoGroup();
        }

        // Asked before the first change to an open scene with ghosts: a save that fails afterwards means a revert, which
        // loses their values. Unity replaces the file, which nobody may hold open then.
        internal bool CanSave(out string error)
        {
            error = null;
            try
            {
                DotAssetPaths.RetryWhileHeld(() => new FileStream(DotAssetPaths.Absolute(Scene.path), FileMode.Open, FileAccess.Read, FileShare.None).Dispose(),
                    null, RunJournal.WaitFor(Scene.path));
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                error = "Unity could not save " + Scene.path + ", another program holds it: " + e.Message;
                return false;
            }
        }

        public bool Save(out string error)
        {
            error = null;
            if (!RunContext.TryKeep(Scene.path, out error))
            {
                return false;
            }
            if (!EditorSceneManager.SaveScene(Scene))
            {
                error = "Unity refused to save " + Scene.path;
                return false;
            }
            saved = true;
            if (!OpenedByUs)
            {
                Undo.CollapseUndoOperations(undoGroup);
                if (!SavedOpenScenes.Contains(Scene.path))
                {
                    SavedOpenScenes.Add(Scene.path);
                }
            }
            return true;
        }

        // A test sets it to take the paths of an open editor.
        internal static bool? HeadlessInTest;

        internal static bool Headless
        {
            get { return HeadlessInTest ?? Application.isBatchMode; }
        }

        // Whether a scene the run opens may take the place of what is open: headless with nothing but an Untitled scene,
        // nobody's work. A --serve host can hold a scene from --open-scene, with changes a script made, so there the run's
        // scene opens next to it, as in the editor. own is the run's scene once it is open.
        internal static bool Alone(Scene own = default(Scene))
        {
            if (!Headless)
            {
                return false;
            }
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                if (scene != own && !string.IsNullOrEmpty(scene.path))
                {
                    return false;
                }
            }
            return true;
        }

        internal const string OpenASavedScene = "Open a saved scene with --open-scene <scene>, then run it again";

        // In an open editor Unity makes no new scene next to an Untitled one, a freshly started editor may show just that.
        // True with untitled not valid when there is none, or valid when it is alone and holds no unsaved changes: the
        // new scene may take its place. False with the way out otherwise.
        internal static bool MayReplaceUntitled(out Scene untitled, out string error)
        {
            untitled = default(Scene);
            error = null;
            for (int i = 0; i < SceneManager.sceneCount && !Alone(); i++)
            {
                if (string.IsNullOrEmpty(SceneManager.GetSceneAt(i).path))
                {
                    untitled = SceneManager.GetSceneAt(i);
                }
            }
            if (!untitled.IsValid())
            {
                return true;
            }
            if (untitled.isDirty)
            {
                error = "Unity makes no new scene next to an Untitled one, and the one in the editor has unsaved changes. Save it, or drop the changes by opening a saved scene: --open-scene <scene> --force";
            }
            else if (SceneManager.sceneCount > 1 || PrefabStageUtility.GetCurrentPrefabStage() != null)
            {
                error = "Unity makes no new scene next to an Untitled one, and the one in the editor is open together with "
                    + (SceneManager.sceneCount > 1 ? "other scenes" : "Prefab Mode") + ". " + OpenASavedScene;
            }
            return error == null;
        }

        // Next to the scenes that are open, and closes again afterwards. Headless it replaces a lone Untitled one.
        public static Scene OpenForRun(string path, out string error)
        {
            error = null;
            bool alone = Alone();
            Scene scene;
            try
            {
                scene = EditorSceneManager.OpenScene(path, alone ? OpenSceneMode.Single : OpenSceneMode.Additive);
            }
            catch (Exception e)
            {
                error = "Unity could not open " + path + ": " + e.Message;
                return default(Scene);
            }
            if (!scene.IsValid())
            {
                error = "Unity could not open " + path + (alone ? string.Empty : ". " + OpenASavedScene);
            }
            return scene;
        }

        // keepListed: the scene was in the Hierarchy (unloaded) before the run, unload it but keep the entry.
        public static void CloseAfterRun(Scene scene, bool keepListed = false)
        {
            if (!scene.IsValid())
            {
                return;
            }
            if (!keepListed && Alone(scene))
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            }
            else
            {
                EditorSceneManager.CloseScene(scene, !keepListed);
            }
        }

        public void Dispose()
        {
            CloseCopy();
            if (previousActive.IsValid() && previousActive.isLoaded && previousActive != Scene)
            {
                SceneManager.SetActiveScene(previousActive);
            }
            if (OpenedByUs)
            {
                CloseAfterRun(Scene, wasListed);
                return;
            }
            if (!saved)
            {
                Undo.FlushUndoRecordObjects();
                // Asked before the revert, after it Unity can say that the scene is clean.
                bool changed = Scene.isDirty;
                Undo.RevertAllDownToGroup(undoGroup);
                if (changed && Ghosts.Any && Ghosts.LostIn(Scene))
                {
                    // Left marked as changed: every run refuses the scene until it is loaded again, or the next -apply
                    // would write the loss and report success. Loading it here would close Prefab Mode and drop the
                    // user's undo, and leaves an empty scene while another program holds the file.
                    EditorSceneManager.MarkSceneDirty(Scene);
                    if (RunLog.Current != null)
                    {
                        RunLog.Current.Warn(Scene.path + ": taking back the changes lost saved values of its missing scripts or types in the open scene, the file still has them. "
                            + "Do not save the scene, load it again with --open-scene " + Scene.path + " --force");
                    }
                    return;
                }
                // The scene was clean when the session took it (dirty scenes are refused). Undo leaves it marked dirty,
                // which would refuse the -apply run that follows a dry run.
                ClearDirtiness(Scene);
            }
        }

        static void ClearDirtiness(Scene scene)
        {
            try
            {
                var method = typeof(EditorSceneManager).GetMethod("ClearSceneDirtiness",
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
                if (method != null && scene.IsValid() && scene.isLoaded)
                {
                    method.Invoke(null, new object[] { scene });
                }
            }
            catch (Exception)
            {
                // Internal API, absent in some version: the scene just stays marked dirty.
            }
        }
    }

    // Work open in the editor and not saved: a loaded scene, the prefab in Prefab Mode, or an asset whose loaded
    // objects carry changes (a material edited in the Inspector before Save Project). Every run that writes refuses
    // a target that holds such work: a save would write the user's changes out with the run's, a delete or resave
    // would lose them.
    public static class OpenWork
    {
        // The unsaved work at path, or anywhere under it when path is a folder. Null when there is none.
        public static string UnsavedIn(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return null;
            }
            var roots = new[] { path };
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                if (scene.isLoaded && scene.isDirty && !string.IsNullOrEmpty(scene.path) && AssetScan.Under(scene.path, roots))
                {
                    return scene.path + " is open in the editor with unsaved changes. Save or discard them first";
                }
            }
            PrefabStage stage = PrefabStageUtility.GetCurrentPrefabStage();
            if (stage != null && stage.scene.isDirty && AssetScan.Under(stage.assetPath, roots))
            {
                return stage.assetPath + " is open in Prefab Mode with unsaved changes. Save or discard them first";
            }
            bool folder = AssetDatabase.IsValidFolder(path);
            if (folder || AssetScan.HasExtension(path, ".inputactions"))
            {
                string window;
                string held = UnsavedWindows.InputActionsUnder(roots, out window);
                if (held != null)
                {
                    return held + " has unsaved changes in the window " + window + ". Save or discard them there first";
                }
            }
            // Objects that are not loaded hold no changes, so nothing is loaded just to be checked.
            var files = folder ? AssetScan.All(roots) : new System.Collections.Generic.List<string> { path };
            foreach (string file in files)
            {
                // A scene is checked above. Its asset holds no work, and Unity logs an error when its objects are asked for.
                if (AssetScan.HasExtension(file, ".unity") || !AssetDatabase.IsMainAssetAtPathLoaded(file))
                {
                    continue;
                }
                foreach (Object o in AssetDatabase.LoadAllAssetsAtPath(file))
                {
                    if (o != null && EditorUtility.IsDirty(o) && HostRefresh.CanBeSaved(o, file))
                    {
                        return file + " has unsaved changes in the editor. " + SaveHow(file);
                    }
                }
            }
            return null;
        }

        // How to be rid of the unsaved changes in file. A headless host has no menu and no Project window.
        internal static string SaveHow(string file)
        {
            return SaveHow(file, Application.isBatchMode);
        }

        internal static string SaveHow(string file, bool headless)
        {
            if (headless)
            {
                return HostRefresh.Compare(file) == HostRefresh.Held.Changed ? "Close the host with --quit --force, it keeps the file on disk"
                    : "Close the host with --quit, it saves them";
            }
            return "Save them (File > Save Project)" + (file.StartsWith("ProjectSettings/", StringComparison.Ordinal) ? string.Empty : ", or discard them with Reimport on the asset");
        }

        // What unsaved work open in the editor uses, which the files on disk do not show yet: every asset a loaded
        // scene with unsaved changes or a changed Prefab Mode stage reaches, mapped to that scene or prefab.
        public static System.Collections.Generic.Dictionary<string, string> UnsavedUses()
        {
            var uses = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                if (scene.isLoaded && scene.isDirty)
                {
                    AddUses(scene.GetRootGameObjects(), string.IsNullOrEmpty(scene.path) ? "an untitled scene" : scene.path, uses);
                }
            }
            PrefabStage stage = PrefabStageUtility.GetCurrentPrefabStage();
            if (stage != null && stage.scene.isDirty)
            {
                AddUses(new Object[] { stage.prefabContentsRoot }, stage.assetPath + " (Prefab Mode)", uses);
            }
            return uses;
        }

        static void AddUses(Object[] roots, string holder, System.Collections.Generic.Dictionary<string, string> uses)
        {
            foreach (Object o in EditorUtility.CollectDependencies(roots))
            {
                // Built-in resources have paths too ("Resources/unity_builtin_extra"), but are no project asset.
                string path = o == null ? null : AssetDatabase.GetAssetPath(o);
                bool asset = path != null && (path.StartsWith("Assets/", StringComparison.Ordinal) || path.StartsWith("Packages/", StringComparison.Ordinal));
                if (asset && !uses.ContainsKey(path))
                {
                    uses.Add(path, holder);
                }
            }
        }
    }

    // May a run write the file at path? Every run that saves an asset from what Unity has loaded asks here first.
    internal static class WriteTarget
    {
        // Why path must not be written, or null. Call it before anything is loaded from path: a file another program
        // changed since Unity imported it is imported again, or the save would put the old content back over it. A dry
        // run does the same, it only reads the disk. A prefab is left alone, PrefabSession reads the file itself: only a
        // run that saves what Unity has loaded passes loadedPrefab.
        public static string Refused(RunContext ctx, string path, bool loadedPrefab = false)
        {
            return ReadOnly.Reason(path) ?? OpenWork.UnsavedIn(path) ?? ReadAgain(ctx, path, loadedPrefab);
        }

        static string ReadAgain(RunContext ctx, string path, bool loadedPrefab)
        {
            // SceneSession reads a scene from its file or asks OpenSceneFiles, SettingsFile reads ProjectSettings/.
            if (string.IsNullOrEmpty(path) || AssetScan.HasExtension(path, ".unity") || (!loadedPrefab && AssetScan.HasExtension(path, ".prefab"))
                || SettingsFile.Is(path) || AssetDatabase.IsValidFolder(path) || HostRefresh.Compare(path) != HostRefresh.Held.Changed)
            {
                return null;
            }
            string abs = DotAssetPaths.Absolute(path);
            if (!File.Exists(abs) || !File.Exists(abs + ".meta"))
            {
                // An import would drop the asset, or write a new .meta. A save would bring back what somebody deleted.
                return path + (File.Exists(abs) ? ": its .meta" : string.Empty) + " was deleted on disk and Unity has not noticed. " + AssetScan.RefreshHow;
            }
            if (AssetDatabase.GetMainAssetTypeAtPath(path) == typeof(GameObject))
            {
                // The import of a model or a prefab also builds the prefabs made from it again, over their unsaved changes.
                string user = HostRefresh.DirtyFiles().FirstOrDefault(p => AssetScan.HasExtension(p, ".prefab")
                    && AssetDatabase.GetDependencies(p, true).Contains(path, StringComparer.OrdinalIgnoreCase));
                if (user != null)
                {
                    return path + " was changed on disk, and reading it again would drop the unsaved changes of " + user
                        + " in the editor. " + OpenWork.SaveHow(user);
                }
            }
            AssetDatabase.ImportAsset(path);
            ctx.Log.Info("read " + path + " again, it was changed on disk");
            return null;
        }
    }

    // Assets in a package from the registry, git or a tarball are immutable, a write cannot reach disk.
    public static class ReadOnly
    {
        public static string Reason(string path)
        {
            if (path == null || !path.StartsWith("Packages/", StringComparison.Ordinal))
            {
                return null;
            }
            var info = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(path);
            if (info == null)
            {
                return null;
            }
            if (info.source == UnityEditor.PackageManager.PackageSource.Embedded || info.source == UnityEditor.PackageManager.PackageSource.Local)
            {
                return null;
            }
            return path + " belongs to the " + info.source + " package " + info.name + ", which is read-only. Embed the package to change it";
        }
    }

    public static class GameObjects
    {
        // A new GameObject placed straight into the target scene. Created hidden and not saved first, so the
        // scene that happens to be active is never touched, and without the editor's default parent.
        public static GameObject Spawn(string name, Scene target)
        {
            if (!target.IsValid() || target == SceneManager.GetActiveScene())
            {
                // The usual case: sessions make their scene the active one, so a plain new object lands right there.
                return new GameObject(name);
            }
            // A preview scene (prefab contents) cannot be active. Create hidden, move, then show.
            GameObject go = EditorUtility.CreateGameObjectWithHideFlags(name, HideFlags.HideAndDontSave);
            try
            {
                SceneManager.MoveGameObjectToScene(go, target);
                go.hideFlags = HideFlags.None;
            }
            catch (Exception)
            {
                // Should Unity refuse to move a hidden object, show it first and move it then.
                go.hideFlags = HideFlags.None;
                try
                {
                    SceneManager.MoveGameObjectToScene(go, target);
                }
                catch (Exception)
                {
                    Object.DestroyImmediate(go);
                    throw;
                }
            }
            return go;
        }
    }

    // Somewhere to build a new prefab without touching the user's scenes.
    // Headless with just an Untitled scene that one takes the objects, it is nobody's work, so nothing is set up.
    // Otherwise a new empty scene opens next to the user's and becomes active while the prefab is built;
    // when Unity refuses that (an Untitled scene is open) a preview scene takes the objects instead.
    public sealed class ScratchScene : IDisposable
    {
        Scene scene;
        Scene previous;
        bool preview;
        bool disposed;

        public ScratchScene()
        {
            if (SceneSession.Alone())
            {
                return;
            }
            previous = SceneManager.GetActiveScene();
            try
            {
                scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
                SceneManager.SetActiveScene(scene);
            }
            catch (Exception)
            {
                scene = EditorSceneManager.NewPreviewScene();
                preview = true;
            }
        }

        public Scene Scene
        {
            get { return scene; }
        }

        // A root GameObject in the scratch scene, or in the active Untitled one when that takes the objects.
        public GameObject Spawn(string name)
        {
            return GameObjects.Spawn(name, scene.IsValid() ? scene : SceneManager.GetActiveScene());
        }

        public void Dispose()
        {
            if (disposed || !scene.IsValid())
            {
                return;
            }
            disposed = true;
            if (preview)
            {
                EditorSceneManager.ClosePreviewScene(scene);
                return;
            }
            if (previous.IsValid() && previous.isLoaded)
            {
                SceneManager.SetActiveScene(previous);
            }
            if (scene.IsValid())
            {
                EditorSceneManager.CloseScene(scene, true);
            }
        }
    }

    // Any other asset object. A clone taken up front is copied back when the session is dropped.
    // The types KeepsProperties names are kept in a SerializedObject instead, a script's ScriptableObject as JSON.
    public sealed class AssetSnapshot : IDisposable
    {
        readonly Object target;
        readonly Object clone;
        readonly string json;
        readonly SerializedObject saved;
        readonly string name;
        readonly HideFlags hideFlags;
        readonly bool wasDirty;
        bool committed;
        bool disposed;

        public AssetSnapshot(Object target)
        {
            this.target = target;
            name = target.name;
            hideFlags = target.hideFlags;
            wasDirty = EditorUtility.IsDirty(target);
            var so = target as ScriptableObject;
            if (KeepsProperties(target))
            {
                // A SerializedObject keeps the values it read until it is updated, so it is the copy.
                saved = new SerializedObject(target);
            }
            else if (so != null && MonoScript.FromScriptableObject(so) != null)
            {
                // Cloning a script's ScriptableObject would run its Awake, OnEnable and OnDestroy, it is kept as
                // its serialized JSON instead.
                json = EditorJsonUtility.ToJson(target);
            }
            else
            {
                clone = Object.Instantiate(target);
                clone.hideFlags = HideFlags.HideAndDontSave;
            }
        }

        // The types a clone does not work for.
        static bool KeepsProperties(Object o)
        {
            // Importers cannot be cloned, and their JSON does not bring texture settings back.
            return o is AssetImporter
                // Unity refuses to clone a texture whose pixels it may not read, the atlas of a static font for one.
                || (o is Texture && !(o is RenderTexture) && !((Texture)o).isReadable)
                // Unity 2022.3 and 6000.0 log an assertion when they clone a state machine, a state with a transition or
                // a behaviour, a blend tree with children, a controller with behaviours on a synced layer or a shader
                // variant collection.
                || o is AnimatorController || o is AnimatorStateMachine || o is AnimatorState || o is BlendTree || o is ShaderVariantCollection
                // Destroying the clone of a terrain takes the alpha maps of the restored one along.
                || o is TerrainData
                // The clone of a mixer group has a new id. The types of a mixer's parts are internal.
                || o.GetType().Namespace == "UnityEditor.Audio";
        }

        public void Commit()
        {
            committed = true;
        }

        // Safe to call twice: an early Dispose puts the object back before a reimport, the using block's does nothing.
        public void Dispose()
        {
            if (disposed)
            {
                return;
            }
            disposed = true;
            if (!committed && target != null)
            {
                if (saved != null)
                {
                    var now = new SerializedObject(target);
                    SerializedProperty p = saved.GetIterator();
                    if (p.Next(true))
                    {
                        do
                        {
                            now.CopyFromSerializedProperty(p);
                        }
                        while (p.Next(false));
                    }
                    now.ApplyModifiedPropertiesWithoutUndo();
                }
                else if (json != null)
                {
                    EditorJsonUtility.FromJsonOverwrite(json, target);
                }
                else if (clone != null)
                {
                    EditorUtility.CopySerialized(clone, target);
                    // The clone is named "<name>(Clone)" and hidden, CopySerialized may carry both over.
                    target.name = name;
                    target.hideFlags = hideFlags;
                }
                if (!wasDirty)
                {
                    // Only clear what this run dirtied. Unsaved edits the user already had stay unsaved-but-dirty.
                    EditorUtility.ClearDirty(target);
                }
            }
            if (clone != null)
            {
                Object.DestroyImmediate(clone);
            }
            if (saved != null)
            {
                saved.Dispose();
            }
        }
    }
}
