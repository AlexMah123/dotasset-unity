using System;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DotAsset
{
    // A Shader Graph window whose file was deleted or changed asks on its next Update what to do with the graph, in a
    // modal dialog that holds the editor until somebody clicks. After a refresh made for a run, or a run that did it,
    // nobody may be there. So the question is taken back and answered in the way that loses nothing:
    //   deleted                       Cancel, the window keeps its graph and the run warns
    //   changed, the window did not   Reload, the window reads the file again
    //   changed, the window did too   Don't Reload, the window keeps its graph and the run warns
    // A refresh the user makes still asks.
    // The window is internal to Shader Graph, its members are the same in 2022.3 to 6000.7. Without that package, or
    // without one of the members, nothing is done and Unity asks.
    [InitializeOnLoad]
    internal static class OpenGraphs
    {
        const string WatchKey = "DotAsset.WatchGraphs";
        const string KeptKey = "DotAsset.KeptGraphs";
        const double QuietSeconds = 2;
        static readonly Type Window = Type.GetType("UnityEditor.ShaderGraph.Drawing.MaterialGraphEditWindow, Unity.ShaderGraph.Editor");
        const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        static readonly FieldInfo MaybeDeleted = Field("m_AssetMaybeDeleted", typeof(bool));
        static readonly FieldInfo Guid = Field("m_Selected", typeof(string));
        // What it takes to answer for a changed file.
        static readonly FieldInfo MaybeChanged = Field("m_AssetMaybeChangedOnDisk", typeof(bool));
        static readonly MethodInfo FileChanged = Check("FileOnDiskHasChanged");
        static readonly MethodInfo WindowChanged = Check("GraphHasChangedSinceLastSerialization");
        static readonly PropertyInfo View = Property(Window, "graphEditorView");
        static readonly PropertyInfo Holder = Property(Window, "graphObject");
        static readonly PropertyInfo Graph = Property(Holder == null ? null : Holder.PropertyType, "graph");
        static readonly bool CanCompare = MaybeChanged != null && FileChanged != null && WindowChanged != null && View != null && Graph != null;
        static double quietSince;

        static OpenGraphs()
        {
            // With changed scripts in the same refresh, Unity tells the windows only after the scripts were reloaded.
            if (SessionState.GetBool(WatchKey, false))
            {
                Watch();
            }
        }

        static FieldInfo Field(string name, Type type)
        {
            FieldInfo field = Window == null ? null : Window.GetField(name, Members);
            return field != null && field.FieldType == type ? field : null;
        }

        static MethodInfo Check(string name)
        {
            MethodInfo method = Window == null ? null : Window.GetMethod(name, Members, null, Type.EmptyTypes, null);
            return method != null && method.ReturnType == typeof(bool) ? method : null;
        }

        static PropertyInfo Property(Type type, string name)
        {
            PropertyInfo property = type == null ? null : type.GetProperty(name, Members);
            return property != null && property.CanRead && property.CanWrite ? property : null;
        }

        // From a refresh or a writing run until the editor has settled, over a script reload too.
        public static void Watch()
        {
            if (MaybeDeleted == null || Guid == null)
            {
                return;
            }
            SessionState.SetBool(WatchKey, true);
            quietSince = EditorApplication.timeSinceStartup;
            // In front: the Update calls of the windows are in the same list.
            EditorApplication.update -= Tick;
            EditorApplication.update = (EditorApplication.CallbackFunction)Tick + EditorApplication.update;
        }

        static void Tick()
        {
            TakeBack();
            double now = EditorApplication.timeSinceStartup;
            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                quietSince = now;
            }
            else if (now - quietSince > QuietSeconds)
            {
                EditorApplication.update -= Tick;
                SessionState.EraseBool(WatchKey);
            }
        }

        // Right after a refresh or a run, before any window's Update.
        public static void TakeBack()
        {
            if (MaybeDeleted == null || Guid == null)
            {
                return;
            }
            foreach (Object window in Resources.FindObjectsOfTypeAll(Window))
            {
                bool deleted = (bool)MaybeDeleted.GetValue(window);
                if (!deleted && !(CanCompare && (bool)MaybeChanged.GetValue(window)))
                {
                    continue;
                }
                string path = AssetDatabase.GUIDToAssetPath((string)Guid.GetValue(window));
                if (!File.Exists(DotAssetPaths.Absolute(path)))
                {
                    Answered(window);
                    Keep(path + " is open in a Shader Graph window and its file was deleted. "
                        + "The window keeps the graph, use Save As in it or close it");
                }
                // A file that is back after a delete is compared too.
                else if (CanCompare)
                {
                    Compare(window, path);
                }
            }
        }

        static void Compare(Object window, string path)
        {
            try
            {
                // Unity asks nothing when no graph is loaded, or the file is as the window last read or saved it.
                var holder = Holder.GetValue(window) as Object;
                if (holder == null || Graph.GetValue(holder) == null || !(bool)FileChanged.Invoke(window, null))
                {
                    return;
                }
                if ((bool)WindowChanged.Invoke(window, null))
                {
                    Keep(path + " has unsaved changes in a Shader Graph window and its file was changed on disk. The window keeps "
                        + "the older graph with its changes, saving it would write over the file. Use Save As in it, or close it without saving");
                }
                else
                {
                    // The window reads the file on its next Update, as after Reload. It shows nothing until then: a view
                    // of a graph that is gone could throw.
                    View.SetValue(window, null);
                    Holder.SetValue(window, null);
                }
                Answered(window);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[DotAsset] could not compare the Shader Graph window of " + path + " with its file: " + (e.InnerException ?? e).Message);
            }
        }

        static void Answered(Object window)
        {
            MaybeDeleted.SetValue(window, false);
            if (MaybeChanged != null)
            {
                MaybeChanged.SetValue(window, false);
            }
        }

        static void Keep(string warning)
        {
            SessionState.SetString(KeptKey, SessionState.GetString(KeptKey, string.Empty) + warning + "\n");
        }

        // What the next run warns about, once. Null when every window has the graph of its file.
        public static string Warning()
        {
            TakeBack();
            string[] kept = SessionState.GetString(KeptKey, string.Empty).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray();
            SessionState.EraseString(KeptKey);
            return kept.Length == 0 ? null : string.Join(". ", kept);
        }
    }
}
