using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace DotAsset
{
    // URP adds a version stamp to every material imported without one, and then calls AssetDatabase.SaveAssets as soon
    // as a frame was rendered, in a --serve host too. That also writes the unsaved changes the user has in other
    // assets. After a run that saved its materials with their stamps that save has nothing left to do, so it is called off.
    // The members are internal to URP, the same in 2022.3 to 6000.7. Without URP all of this does nothing.
    internal static class UrpSave
    {
        const string Namespace = "UnityEditor.Rendering.Universal.";
        const int MostNames = 5;
        const BindingFlags Statics = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        static readonly Type Materials = Type.GetType(Namespace + "MaterialPostprocessor, Unity.RenderPipelines.Universal.Editor");
        static readonly FieldInfo Asked = Field("s_NeedsSavingAssets", typeof(bool));
        static readonly FieldInfo Waiting = Field("s_ImportedAssetThatNeedSaving", typeof(List<string>));
        static readonly FieldInfo Upgraders = Field("k_Upgraders", typeof(Array));
        static readonly PropertyInfo SavedVersion = Version();

        static FieldInfo Field(string name, Type type)
        {
            FieldInfo field = Materials == null ? null : Materials.GetField(name, Statics);
            return field != null && type.IsAssignableFrom(field.FieldType) ? field : null;
        }

        static PropertyInfo Version()
        {
            Type settings = Materials == null ? null : Materials.Assembly.GetType(Namespace + "UniversalProjectSettings");
            PropertyInfo version = settings == null ? null : settings.GetProperty("materialVersionForUpgrade", Statics);
            return version != null && version.PropertyType == typeof(int) ? version : null;
        }

        // Whether URP is about to save the project. False also when this URP keeps that somewhere else.
        public static bool Pending
        {
            get { return Asked != null && (bool)Asked.GetValue(null); }
        }

        // The materials URP itself marked as changed on their import, to save them with a version stamp.
        public static List<string> Marked
        {
            get { return Pending && Waiting != null ? new List<string>((List<string>)Waiting.GetValue(null)) : new List<string>(); }
        }

        // Calls off the save the run caused, or returns a warning when URP still has to make it and it would write other
        // unsaved changes. A save asked for before the run is not the run's to judge.
        public static string AfterRun(bool pendingBefore)
        {
            if (pendingBefore || !Pending)
            {
                return null;
            }
            List<string> dirty = HostRefresh.DirtyFiles();
            var waiting = Waiting == null ? new List<string>() : (List<string>)Waiting.GetValue(null);
            // A material the run deleted again, or a dry run refused, is not dirty either.
            if (Waiting != null && !waiting.Any(dirty.Contains) && VersionIsSaved())
            {
                Asked.SetValue(null, false);
                waiting.Clear();
                return null;
            }
            List<string> others = dirty.Except(waiting).ToList();
            // URP only saves while a render pipeline is active.
            return GraphicsSettings.currentRenderPipeline == null || others.Count == 0 ? null : "URP will save the whole project to finish the materials this run imported, and with it the unsaved changes in "
                + Names(others);
        }

        // The save ends an upgrade of the project's materials by writing the new version, that must not be lost.
        static bool VersionIsSaved()
        {
            return Upgraders != null && SavedVersion != null
                && (int)SavedVersion.GetValue(null) == ((Array)Upgraders.GetValue(null)).Length;
        }

        internal static string Names(IList<string> paths)
        {
            return string.Join(", ", paths.Take(MostNames)) + (paths.Count > MostNames ? " and " + (paths.Count - MostNames) + " more" : string.Empty);
        }
    }
}
