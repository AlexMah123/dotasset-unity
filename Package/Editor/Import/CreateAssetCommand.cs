using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace DotAsset
{
    // Creates assets from a spec, in order, so later entries can reference earlier ones:
    //   {"Kind": "Folder", "Path": "Assets/Data/Items"}
    //   {"Kind": "ScriptableObject", "Type": "ItemDefinition", "Path": "Assets/Data/Items/Sword.asset", "Properties": {...}}
    //   {"Kind": "Native", "Type": "PhysicsMaterial", "Path": "Assets/Physics/Ice.physicMaterial", "Properties": {...}}
    //   {"Kind": "Material", "Path": "Assets/Mat/Red.mat", "Shader": "Universal Render Pipeline/Lit", "Properties": {...}}
    //   {"Kind": "Prefab", "Path": "Assets/Prefabs/Crate.prefab", "Root": "Crate", "Components": [...], "Ops": [...]}
    //   {"Kind": "PrefabVariant", "Path": "Assets/Prefabs/RedCrate.prefab", "Base": "Assets/Prefabs/Crate.prefab", "Ops": [...]}
    //   {"Kind": "AnimatorController", "Path": "Assets/Anim/Door.controller", "Ops": [...]}
    //   {"Kind": "AnimationClip", "Path": "Assets/Anim/Walk.anim", "FrameRate": 30, "Legacy": false, "Settings": {...}, "Ops": [...]}
    //   {"Kind": "Scene", "Path": "Assets/Scenes/Test.unity", "Setup": "Empty" | "Default", "Ops": [...]}
    //   {"Kind": "FontAsset", "Path": "Assets/Fonts/Title SDF.asset", "Font": "Assets/Fonts/Title.ttf", "Characters": "...", "AtlasSize": 1024, "Padding": 9, "PointSize": 0, "Fallbacks": [...]}
    // An existing path is skipped with a warning, never overwritten. Each entry is all or nothing.
    // -rebuild builds an existing prefab or font asset again from its entry, see PrefabRebuild and FontAssetRebuild.
    // Usage: dotasset.py CreateAsset --args '-spec="C:/temp/create.json"'
    // Documentation~/Import.md
    public sealed class CreateAssetCommand : DotAssetCommand
    {
        static readonly string[] Kinds = { "Folder", "ScriptableObject", "Native", "Material", "Prefab", "PrefabVariant", "AnimatorController", "AnimationClip", "Scene", "FontAsset" };

        public override string Summary
        {
            get { return "Creates folders, ScriptableObjects, Unity's own asset types, materials, prefabs, variants, controllers, animation clips, scenes and TextMeshPro font assets from a spec"; }
        }

        public override bool TakesAssetList
        {
            get { return false; }
        }

        public override bool WritesWithoutApply
        {
            get { return true; }
        }

        public override IEnumerable<string> Arguments
        {
            get { return new[] { "spec", "rebuild" }; }
        }

        public override ExitCode Execute(RunContext ctx)
        {
            JArray entries = Spec.LoadTargets(ctx, "Assets");
            if (entries == null)
            {
                return ExitCode.Refused;
            }
            for (int i = 0; i < entries.Count; i++)
            {
                // A bad Kind, Path or op is refused here, before any asset of the spec exists.
                string kind = Json.Str(entries[i], "Kind");
                if (Array.IndexOf(Kinds, kind) < 0)
                {
                    ctx.Log.Error("Assets[" + i + "]: \"Kind\" is " + string.Join(", ", Kinds) + ", got " + (kind ?? "nothing"));
                    return ExitCode.Refused;
                }
                string entryPath = DotAssetPaths.Normalize(Json.Str(entries[i], "Path"));
                if (string.IsNullOrEmpty(entryPath) || !(entryPath.StartsWith("Assets/") || entryPath == "Assets"))
                {
                    ctx.Log.Error("Assets[" + i + "]: \"Path\" must be under Assets/, got " + (entryPath ?? "nothing"));
                    return ExitCode.Refused;
                }
                string unsafePath = DotAssetPaths.Unsafe(entryPath);
                if (unsafePath != null)
                {
                    ctx.Log.Error("Assets[" + i + "]: " + unsafePath);
                    return ExitCode.Refused;
                }
                if (!Spec.CheckKeys(ctx, entries[i], "Assets[" + i + "]", AllowedKeys(kind)))
                {
                    return ExitCode.Refused;
                }
                if (kind == "Native")
                {
                    string extension;
                    string typeError;
                    string typeName = Json.Str(entries[i], "Type");
                    if (NativeTypes.Find(typeName, out extension, out typeError) == null)
                    {
                        ctx.Log.Error("Assets[" + i + "]: " + typeError);
                        return ExitCode.Refused;
                    }
                    if (!entryPath.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                    {
                        ctx.Log.Error("Assets[" + i + "]: a " + typeName + " path ends in " + extension);
                        return ExitCode.Refused;
                    }
                }
                var ops = Json.Get(entries[i], "Ops") as JArray;
                if (Json.Get(entries[i], "Ops") != null && ops == null)
                {
                    ctx.Log.Error("Assets[" + i + "]: \"Ops\" must be an array");
                    return ExitCode.Refused;
                }
                string opError;
                if (kind == "AnimatorController")
                {
                    opError = EditAnimatorControllerCommand.ValidateOps(ops, "Assets[" + i + "]");
                }
                else if (kind == "AnimationClip")
                {
                    JToken legacy = Json.Get(entries[i], "Legacy");
                    opError = legacy != null && legacy.Type != JTokenType.Boolean
                        ? "Assets[" + i + "] Legacy: needs true or false"
                        : EditAnimationClipCommand.Validate(entries[i], "Assets[" + i + "]");
                }
                else if (kind == "FontAsset")
                {
                    opError = FontAssetEntry.Validate(entries[i], "Assets[" + i + "]");
                }
                else
                {
                    opError = HierarchyEditor.ValidateOps(ops, "Assets[" + i + "]");
                }
                if (opError != null)
                {
                    ctx.Log.Error(opError);
                    return ExitCode.Refused;
                }
                // R7-1: a key that takes an object or an array, given another shape, is refused, not read as absent.
                string shape = Json.ShapeError(entries[i], "Components", JTokenType.Array)
                    ?? Json.ShapeError(entries[i], "Properties", JTokenType.Object)
                    ?? Json.ShapeError(entries[i], "ArrayOps", JTokenType.Array);
                if (shape != null)
                {
                    ctx.Log.Error("Assets[" + i + "]: " + shape);
                    return ExitCode.Refused;
                }
                var components = Json.Arr(entries[i], "Components");
                if (components != null)
                {
                    foreach (JToken c in components)
                    {
                        string bad = c.Type == JTokenType.Object
                            ? Json.UnknownKeys(c, "Type", "Properties") ?? Json.ShapeError(c, "Properties", JTokenType.Object)
                            : null;
                        if (bad != null)
                        {
                            ctx.Log.Error("Assets[" + i + "] Components entry: " + bad);
                            return ExitCode.Refused;
                        }
                    }
                }
            }

            bool rebuild = ctx.Args.Has("rebuild");
            if (rebuild && !AssetScan.IsForceText())
            {
                ctx.Log.Error("-rebuild rewrites YAML, set Project Settings > Editor > Asset Serialization Mode to Force Text first");
                return ExitCode.Refused;
            }
            int created = 0;
            int rebuilt = 0;
            int same = 0;
            int existed = 0;
            for (int i = 0; i < entries.Count; i++)
            {
                JToken entry = entries[i];
                string kind = Json.Str(entry, "Kind");
                string path = DotAssetPaths.Normalize(Json.Str(entry, "Path"));
                ctx.Progress(i, entries.Count, path);
                bool exists = kind == "Folder" ? AssetDatabase.IsValidFolder(path) : AssetDatabase.GetMainAssetTypeAtPath(path) != null;
                bool rebuilds = kind == "Prefab" || kind == "FontAsset";
                bool again = exists && rebuild && rebuilds;
                if (exists && !again)
                {
                    ctx.Log.Warn(path + " already exists, skipped" + (rebuild ? ", -rebuild works for prefabs and font assets only"
                        : rebuilds ? ", -rebuild builds it again from the spec" : string.Empty));
                    existed++;
                    continue;
                }
                if (kind != "Folder" && OnDiskNotImported(path))
                {
                    ctx.Log.Warn(path + NotImportedReason + ", skipped");
                    existed++;
                    continue;
                }
                ctx.BeginTarget();
                createdFolders.Clear();
                string error = null;
                bool ok;
                bool changed = true;
                try
                {
                    switch (kind)
                    {
                        case "Folder":
                            ok = EnsureFolder(path, out error);
                            break;
                        case "ScriptableObject":
                            ok = CreateScriptableObject(ctx, entry, path, out error);
                            break;
                        case "Native":
                            ok = CreateNative(ctx, entry, path, out error);
                            break;
                        case "Material":
                            ok = CreateMaterial(ctx, entry, path, out error);
                            break;
                        case "Prefab":
                            ok = CreatePrefab(ctx, entry, path, again, out changed, out error);
                            break;
                        case "PrefabVariant":
                            ok = CreateVariant(ctx, entry, path, out error);
                            break;
                        case "AnimatorController":
                            ok = CreateController(ctx, entry, path, out error);
                            break;
                        case "AnimationClip":
                            ok = CreateClip(ctx, entry, path, out error);
                            break;
                        case "Scene":
                            ok = CreateScene(ctx, entry, path, out error);
                            break;
                        case "FontAsset":
                            ok = FontAssetEntry.Create(ctx, entry, path, again, out changed, out error);
                            break;
                        default:
                            // Refused before the loop.
                            ok = false;
                            error = "unknown Kind " + kind;
                            break;
                    }
                }
                catch (UnityException e)
                {
                    // AssetDatabase.CreateAsset throws when Unity cannot write the file, e.g. one another program holds
                    // at the path before Unity imported it. That entry fails, the others still run.
                    ok = false;
                    error = "Unity could not create it: " + e.Message;
                }
                catch (SpecValueException e)
                {
                    // A wrong-typed value, read before anything of the entry is saved.
                    ok = false;
                    error = e.Message;
                }
                if (!ok)
                {
                    ctx.FailTarget(path, error ?? ctx.TargetError);
                    RemoveCreatedFolders(ctx);
                    continue;
                }
                if (!changed)
                {
                    same++;
                    ctx.Log.Info(path + ": the values are already there, not saved");
                    continue;
                }
                ctx.WarnIfSavedWithErrors(path);
                if (again)
                {
                    rebuilt++;
                    ctx.Log.Info("rebuilt " + kind + " " + path);
                    continue;
                }
                created++;
                ctx.Log.Info("created " + kind + " " + path);
            }
            ctx.Log.Info("created " + created + (rebuild ? ", rebuilt " + rebuilt + ", unchanged " + same : string.Empty) + ", already existed " + existed + ", failed " + ctx.FailedTargets.Count);
            return ctx.FailedTargets.Count > 0 ? ExitCode.Failed : ExitCode.Success;
        }

        public const string NotImportedReason = " is on disk but Unity has not imported it";

        // Something the AssetDatabase does not know yet sits at path: a write there would replace it.
        public static bool OnDiskNotImported(string path)
        {
            string absolute = DotAssetPaths.Absolute(path);
            return (File.Exists(absolute) || Directory.Exists(absolute))
                && !AssetDatabase.IsValidFolder(path) && AssetDatabase.GetMainAssetTypeAtPath(path) == null;
        }

        static string[] AllowedKeys(string kind)
        {
            var keys = new List<string> { "Kind", "Path" };
            switch (kind)
            {
                case "ScriptableObject":
                case "Native":
                    keys.AddRange(new[] { "Type", "Properties", "ArrayOps" });
                    break;
                case "Material":
                    keys.AddRange(MaterialWriter.Keys);
                    break;
                case "Prefab":
                    keys.AddRange(new[] { "Root", "Components", "RectTransform", "Ops" });
                    break;
                case "PrefabVariant":
                    keys.AddRange(new[] { "Base", "Ops" });
                    break;
                case "AnimatorController":
                    keys.AddRange(new[] { "Ops" });
                    break;
                case "AnimationClip":
                    keys.AddRange(new[] { "FrameRate", "Legacy", "Settings", "Ops" });
                    break;
                case "Scene":
                    keys.AddRange(new[] { "Setup", "Ops", "AddToBuild" });
                    break;
                case "FontAsset":
                    keys.AddRange(new[] { "Font", "Characters", "AtlasSize", "Padding", "PointSize", "Fallbacks" });
                    break;
            }
            return keys.ToArray();
        }

        // Folders made while the current entry runs, removed again when the entry fails.
        static readonly List<string> createdFolders = new List<string>();

        public static void BeginFolderTracking()
        {
            createdFolders.Clear();
        }

        // Removes the folders EnsureFolder made since BeginFolderTracking, when they are still empty.
        public static void RemoveCreatedFolders(RunContext ctx)
        {
            for (int i = createdFolders.Count - 1; i >= 0; i--)
            {
                string folder = createdFolders[i];
                if (AssetDatabase.IsValidFolder(folder) && AssetDatabase.FindAssets(string.Empty, new[] { folder }).Length == 0)
                {
                    AssetDatabase.DeleteAsset(folder);
                    ctx.Log.Info("removed folder " + folder + ", made for a target that failed");
                }
            }
            createdFolders.Clear();
        }

        public static bool EnsureFolder(string path, out string error)
        {
            error = null;
            path = (path ?? string.Empty).TrimEnd('/');
            if (AssetDatabase.IsValidFolder(path))
            {
                return true;
            }
            // Stops at the first folder that exists: Assets, or an embedded package's folder under Packages.
            string parent = (Path.GetDirectoryName(path) ?? string.Empty).Replace('\\', '/');
            if (parent.Length == 0 || path == "Packages")
            {
                error = "'" + path + "' is not inside Assets/ or an existing package folder";
                return false;
            }
            if (!EnsureFolder(parent, out error))
            {
                return false;
            }
            // A folder made on disk that Unity has not imported yet: CreateFolder would make "<name> 1" beside it.
            // It is not the run's, so it is neither journaled nor removed with createdFolders.
            if (Directory.Exists(DotAssetPaths.Absolute(path)))
            {
                // Importing it calls the save hook, which would journal the folder as one the run wrote.
                RunJournal journal = RunJournal.Current;
                RunJournal.Current = null;
                try
                {
                    AssetDatabase.ImportAsset(path);
                }
                finally
                {
                    RunJournal.Current = journal;
                }
                if (AssetDatabase.IsValidFolder(path))
                {
                    return true;
                }
            }
            if (!RunContext.TryKeep(path, out error))
            {
                return false;
            }
            string guid = AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
            if (string.IsNullOrEmpty(guid))
            {
                error = "Unity could not create folder " + path;
                return false;
            }
            // Unity picks a free name when the path is taken. Case is left to the file system.
            string made = AssetDatabase.GUIDToAssetPath(guid);
            if (!string.Equals(made, path, System.StringComparison.OrdinalIgnoreCase))
            {
                AssetDatabase.DeleteAsset(made);
                error = "Unity made '" + made + "' instead of '" + path + "'";
                return false;
            }
            createdFolders.Add(path);
            return true;
        }

        internal static bool ParentFolder(string path, out string error)
        {
            return EnsureFolder(Path.GetDirectoryName(path).Replace('\\', '/'), out error);
        }

        // Saves what creating the asset left marked dirty. When Unity did not write it the new asset is removed again,
        // each entry is all or nothing. Nothing dirty means the file already holds everything.
        internal static bool SaveNew(RunContext ctx, Object created, string path, out string error)
        {
            error = null;
            Object[] unsaved = AssetDatabase.LoadAllAssetsAtPath(path).Where(o => o != null && EditorUtility.IsDirty(o)).ToArray();
            if (unsaved.Length == 0)
            {
                return true;
            }
            ctx.BeforeSave(path, unsaved);
            AssetDatabase.SaveAssetIfDirty(created);
            if (ctx.Saved(out error))
            {
                return true;
            }
            AssetDatabase.DeleteAsset(path);
            return false;
        }

        static bool CreateScriptableObject(RunContext ctx, JToken entry, string path, out string error)
        {
            System.Type type = TypeResolver.Find(Json.Str(entry, "Type"), typeof(ScriptableObject), out error);
            if (type == null)
            {
                return false;
            }
            if (type.IsAbstract)
            {
                error = type.Name + " is abstract";
                return false;
            }
            // Read before the instance exists, so a wrong shape leaves nothing to destroy.
            var properties = Json.Obj(entry, "Properties");
            var arrayOps = Json.Arr(entry, "ArrayOps");
            var instance = ScriptableObject.CreateInstance(type);
            if (instance == null)
            {
                error = "Unity could not create a " + type.Name;
                return false;
            }
            return WriteAndSave(ctx, instance, properties, arrayOps, path, out error);
        }

        static bool CreateNative(RunContext ctx, JToken entry, string path, out string error)
        {
            string extension;
            System.Type type = NativeTypes.Find(Json.Str(entry, "Type"), out extension, out error);
            if (type == null)
            {
                return false;
            }
            var properties = Json.Obj(entry, "Properties");
            var arrayOps = Json.Arr(entry, "ArrayOps");
            // Neither render texture has a usable empty constructor.
            Object instance = type == typeof(RenderTexture) ? new RenderTexture(256, 256, 24)
                : type == typeof(CustomRenderTexture) ? new CustomRenderTexture(256, 256)
                : (Object)Activator.CreateInstance(type);
            // An override controller takes its clip list from its controller, so that is written and committed first.
            if (instance is AnimatorOverrideController && properties != null && properties["m_Controller"] != null)
            {
                var first = new JObject { ["m_Controller"] = properties["m_Controller"] };
                var controllerErrors = new WriteContext();
                if (!PropertyIO.Write(instance, first, null, controllerErrors))
                {
                    Object.DestroyImmediate(instance);
                    error = controllerErrors.Errors[0];
                    return false;
                }
                properties = (JObject)properties.DeepClone();
                properties.Remove("m_Controller");
            }
            return WriteAndSave(ctx, instance, properties, arrayOps, path, out error);
        }

        // Writes the properties before the file exists, so a failed value leaves nothing, then creates it. The instance
        // is destroyed when it did not become an asset.
        static bool WriteAndSave(RunContext ctx, Object instance, JObject properties, JArray arrayOps, string path, out string error)
        {
            var wc = new WriteContext { Fresh = true };
            if ((properties != null || arrayOps != null) && !PropertyIO.Write(instance, properties, arrayOps, wc))
            {
                Object.DestroyImmediate(instance);
                error = wc.Errors[0];
                return false;
            }
            if (!ParentFolder(path, out error) || !ctx.ReadyToSave(out error))
            {
                Object.DestroyImmediate(instance);
                return false;
            }
            if (!RunContext.TryKeep(path, out error))
            {
                Object.DestroyImmediate(instance);
                return false;
            }
            AssetDatabase.CreateAsset(instance, path);
            // Saved now for the same reason as a new material.
            return SaveNew(ctx, instance, path, out error);
        }

        static bool CreateMaterial(RunContext ctx, JToken entry, string path, out string error)
        {
            error = null;
            string shaderName = Json.Str(entry, "Shader");
            Shader shader = null;
            if (shaderName != null)
            {
                shader = shaderName.StartsWith("Assets/") || shaderName.StartsWith("Packages/") ? AssetDatabase.LoadAssetAtPath<Shader>(shaderName) : Shader.Find(shaderName);
            }
            else if (Json.Has(entry, "Parent"))
            {
                var parent = AssetDatabase.LoadAssetAtPath<Material>(Json.Str(entry, "Parent"));
                shader = parent != null ? parent.shader : null;
            }
            else
            {
                shader = DefaultShader();
            }
            if (shader == null)
            {
                error = "no shader '" + (shaderName ?? Json.Str(entry, "Parent") ?? "default") + "'";
                return false;
            }
            var mat = new Material(shader);
            var errors = new List<string>();
            if (!MaterialWriter.Apply(mat, entry, errors, ctx.Log, path))
            {
                Object.DestroyImmediate(mat);
                error = errors[0];
                return false;
            }
            error = ShaderErrors.Of(mat);
            if (error != null)
            {
                Object.DestroyImmediate(mat);
                return false;
            }
            if (!ParentFolder(path, out error) || !ctx.ReadyToSave(out error))
            {
                Object.DestroyImmediate(mat);
                return false;
            }
            if (!RunContext.TryKeep(path, out error))
            {
                Object.DestroyImmediate(mat);
                return false;
            }
            AssetDatabase.CreateAsset(mat, path);
            // Unity 6.6 can leave the new material marked dirty, which later writing runs take as unsaved work.
            return SaveNew(ctx, mat, path, out error);
        }

        // The render pipeline's default material shader, or Standard without one.
        static Shader DefaultShader()
        {
            var pipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
            if (pipeline != null && pipeline.defaultMaterial != null)
            {
                return pipeline.defaultMaterial.shader;
            }
            return Shader.Find("Standard");
        }

        // again: a prefab is at path and is built again from the entry. changed is false when that made no difference.
        static bool CreatePrefab(RunContext ctx, JToken entry, string path, bool again, out bool changed, out string error)
        {
            changed = true;
            error = again ? PrefabRebuild.Refused(ctx, path) : null;
            if (error != null)
            {
                return false;
            }
            if (!path.EndsWith(".prefab"))
            {
                error = "a prefab path ends in .prefab";
                return false;
            }
            string rootName = Json.Str(entry, "Root", Path.GetFileNameWithoutExtension(path));
            bool rect = Json.Bool(entry, "RectTransform", false);
            var scratch = new ScratchScene();
            GameObject root = scratch.Spawn(rootName);
            if (rect)
            {
                root.AddComponent<RectTransform>();
            }
            try
            {
                var editor = new HierarchyEditor(root, path, ctx.Log);
                var ops = new JArray();
                var components = Json.Arr(entry, "Components");
                if (components != null)
                {
                    foreach (JToken c in components)
                    {
                        if (c.Type == JTokenType.Object && !Spec.CheckKeys(ctx, c, path + " Components entry", "Type", "Properties"))
                        {
                            error = ctx.TargetError;
                            return false;
                        }
                        ops.Add(new JObject
                        {
                            ["Op"] = "AddComponent",
                            ["Path"] = HierarchyPath.Escape(rootName),
                            ["Type"] = c.Type == JTokenType.String ? c : Json.Get(c, "Type"),
                            ["Properties"] = c.Type == JTokenType.Object ? Json.Get(c, "Properties") : null,
                        });
                    }
                }
                var extra = Json.Get(entry, "Ops") as JArray;
                if (extra != null)
                {
                    foreach (JToken op in extra)
                    {
                        ops.Add(op);
                    }
                }
                foreach (JObject op in ops.OfType<JObject>())
                {
                    if (op["Properties"] != null && op["Properties"].Type == JTokenType.Null)
                    {
                        op.Remove("Properties");
                    }
                }
                if (!editor.Apply(ops))
                {
                    error = editor.Errors[0];
                    return false;
                }
                return again ? PrefabRebuild.Save(ctx, root, path, out changed, out error) : SavePrefab(ctx, root, path, out error);
            }
            finally
            {
                Object.DestroyImmediate(root);
                scratch.Dispose();
            }
        }

        // Saves a built prefab or variant as a new asset at path, its folder made first.
        static bool SavePrefab(RunContext ctx, GameObject root, string path, out string error)
        {
            if (!ParentFolder(path, out error) || !ctx.ReadyToSave(out error))
            {
                error = UnusableScripts.Explain(error, root);
                return false;
            }
            bool success;
            try
            {
                if (!RunContext.TryKeep(path, out error))
                {
                    return false;
                }
                PrefabUtility.SaveAsPrefabAsset(root, path, out success);
            }
            catch (Exception e)
            {
                // A bad file name or an immutable folder throws, the entry fails and the run goes on.
                error = "Unity could not save " + path + ": " + e.Message;
                return false;
            }
            if (!success)
            {
                error = UnusableScripts.Explain("Unity refused to save " + path, root);
            }
            return success;
        }

        static bool CreateVariant(RunContext ctx, JToken entry, string path, out string error)
        {
            error = null;
            string basePath = Json.Str(entry, "Base");
            var basePrefab = basePath != null ? AssetDatabase.LoadMainAssetAtPath(basePath) as GameObject : null;
            if (basePrefab == null)
            {
                error = "\"Base\" must name a prefab or model, got " + (basePath ?? "nothing");
                return false;
            }
            var scratch = new ScratchScene();
            var instance = (GameObject)(scratch.Scene.IsValid()
                ? PrefabUtility.InstantiatePrefab(basePrefab, scratch.Scene)
                : PrefabUtility.InstantiatePrefab(basePrefab));
            try
            {
                instance.name = Path.GetFileNameWithoutExtension(path);
                var ops = Json.Get(entry, "Ops") as JArray;
                if (ops != null)
                {
                    var editor = new HierarchyEditor(instance, path, ctx.Log);
                    if (!editor.Apply(ops))
                    {
                        error = editor.Errors[0];
                        return false;
                    }
                }
                return SavePrefab(ctx, instance, path, out error);
            }
            finally
            {
                Object.DestroyImmediate(instance);
                scratch.Dispose();
            }
        }

        static bool CreateController(RunContext ctx, JToken entry, string path, out string error)
        {
            error = null;
            if (!ParentFolder(path, out error))
            {
                return false;
            }
            if (!RunContext.TryKeep(path, out error))
            {
                return false;
            }
            AnimatorController controller = AnimatorController.CreateAnimatorControllerAtPath(path);
            if (controller == null)
            {
                error = "Unity could not create " + path;
                return false;
            }
            // Unity leaves the new controller marked dirty. Saved now, EditAnimatorController takes it as clean
            // rather than as unsaved work it must not write over.
            if (!SaveNew(ctx, controller, path, out error))
            {
                return false;
            }
            var ops = Json.Get(entry, "Ops") as JArray;
            if (ops == null || ops.Count == 0)
            {
                return true;
            }
            // Fill it through EditAnimatorController so the op set and its checks are the same.
            string specPath = DotAssetPaths.Combine(DotAssetPaths.Root, "Temp/create_" + System.Guid.NewGuid().ToString("N") + ".json");
            Json.WriteFile(specPath, new JObject { ["Targets"] = new JArray(new JObject { ["AssetPath"] = path, ["Ops"] = ops }) });
            try
            {
                var inner = new RunContext
                {
                    RunName = "EditAnimatorController",
                    Group = CommandGroup.Edit,
                    Assets = new List<string>(),
                    Args = RunArgs.Parse("-spec=\"" + specPath + "\" -apply"),
                    Log = ctx.Log,
                    InEditor = ctx.InEditor,
                };
                ExitCode code = new EditAnimatorControllerCommand().Execute(inner);
                if (code != ExitCode.Success)
                {
                    AssetDatabase.DeleteAsset(path);
                    error = ctx.TargetError ?? "the controller ops failed";
                    return false;
                }
                return true;
            }
            finally
            {
                File.Delete(specPath);
            }
        }

        // Filled through EditAnimationClip's ops before it exists on disk, so a failed op leaves no file.
        static bool CreateClip(RunContext ctx, JToken entry, string path, out string error)
        {
            error = null;
            if (!path.EndsWith(".anim", StringComparison.OrdinalIgnoreCase))
            {
                error = "an animation clip path ends in .anim";
                return false;
            }
            bool legacy = Json.Bool(entry, "Legacy", false);
            var clip = new AnimationClip { name = Path.GetFileNameWithoutExtension(path), legacy = legacy };
            error = EditAnimationClipCommand.Fill(clip, entry);
            if (error == null && ctx.TargetFailed())
            {
                error = ctx.TargetError;
            }
            if (error != null || !ParentFolder(path, out error) || !ctx.ReadyToSave(out error))
            {
                Object.DestroyImmediate(clip);
                return false;
            }
            if (!RunContext.TryKeep(path, out error))
            {
                Object.DestroyImmediate(clip);
                return false;
            }
            AssetDatabase.CreateAsset(clip, path);
            return SaveNew(ctx, clip, path, out error);
        }

        static bool CreateScene(RunContext ctx, JToken entry, string path, out string error)
        {
            error = null;
            if (!path.EndsWith(".unity"))
            {
                error = "a scene path ends in .unity";
                return false;
            }
            // R7-2: Empty or Default in any case, as an enum name is read. Anything else made an empty scene.
            string setupName = Json.Str(entry, "Setup", "Empty");
            bool emptyScene = string.Equals(setupName, "Empty", StringComparison.OrdinalIgnoreCase);
            if (!emptyScene && !string.Equals(setupName, "Default", StringComparison.OrdinalIgnoreCase))
            {
                error = "Setup: " + ValueCodec.Show(Json.Get(entry, "Setup")) + " is not Empty or Default";
                return false;
            }
            NewSceneSetup setup = emptyScene ? NewSceneSetup.EmptyScene : NewSceneSetup.DefaultGameObjects;
            // Read before the save, a wrong type here must not fail an entry whose scene is already written.
            bool addToBuild = Json.Bool(entry, "AddToBuild", false);
            if (!ParentFolder(path, out error))
            {
                return false;
            }
            Scene untitled;
            if (!SceneSession.MayReplaceUntitled(out untitled, out error))
            {
                return false;
            }
            bool replaces = untitled.IsValid();
            // An Untitled scene somebody emptied comes back empty.
            NewSceneSetup before = replaces && untitled.rootCount == 0 ? NewSceneSetup.EmptyScene : NewSceneSetup.DefaultGameObjects;
            NewSceneMode mode = SceneSession.Alone() || replaces ? NewSceneMode.Single : NewSceneMode.Additive;
            Scene previousActive = SceneManager.GetActiveScene();
            Scene scene;
            try
            {
                scene = EditorSceneManager.NewScene(setup, mode);
            }
            catch (Exception e)
            {
                error = "Unity could not create a scene next to the open ones (" + e.Message + "). " + SceneSession.OpenASavedScene;
                return false;
            }
            try
            {
                // New GameObjects land in the active scene, keep them out of the user's.
                SceneManager.SetActiveScene(scene);
                var ops = Json.Get(entry, "Ops") as JArray;
                if (ops != null)
                {
                    var editor = new HierarchyEditor(scene, false, ctx.Log);
                    if (!editor.Apply(ops))
                    {
                        error = editor.Errors[0];
                        return false;
                    }
                }
                if (!ctx.ReadyToSave(out error))
                {
                    return false;
                }
                // Both kept before the save: an entry that fails leaves no scene behind.
                bool addEntry = addToBuild && !EditorBuildSettings.scenes.Any(s => s.path == path);
                if (!RunContext.TryKeep(path, out error)
                    || (addEntry && !RunContext.TryKeep(RunJournal.BuildScenePrefix + DotAssetPaths.Normalize(path), out error)))
                {
                    return false;
                }
                if (!EditorSceneManager.SaveScene(scene, path))
                {
                    error = "Unity refused to save " + path;
                    return false;
                }
                if (addEntry)
                {
                    var scenes = EditorBuildSettings.scenes.ToList();
                    scenes.Add(new EditorBuildSettingsScene(path, true));
                    EditorBuildSettings.scenes = scenes.ToArray();
                }
                return true;
            }
            finally
            {
                if (previousActive.IsValid() && previousActive.isLoaded && previousActive != scene)
                {
                    SceneManager.SetActiveScene(previousActive);
                }
                if (replaces)
                {
                    EditorSceneManager.NewScene(before, NewSceneMode.Single);
                }
                else
                {
                    SceneSession.CloseAfterRun(scene);
                }
            }
        }
    }
}
