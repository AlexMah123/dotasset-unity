using System;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DotAsset
{
    // A Shader Graph window whose file was deleted asks on its next Update what to do with the graph, in a modal dialog
    // that holds the editor until somebody clicks. After a refresh made for a run, or a run that deleted the file, nobody
    // may be there. So the question is taken back, which is what the dialog's Cancel does: the window keeps its graph,
    // and the run warns. A refresh the user makes still asks.
    // The window is internal to Shader Graph, its fields are the same in 2022.3 to 6000.3. Without that package, or
    // with other fields, all of this does nothing.
    [InitializeOnLoad]
    internal static class DeletedGraphs
    {
        const string WatchKey = "DotAsset.WatchGraphs";
        const string KeptKey = "DotAsset.DeletedGraphs";
        const double QuietSeconds = 2;
        static readonly Type Window = Type.GetType("UnityEditor.ShaderGraph.Drawing.MaterialGraphEditWindow, Unity.ShaderGraph.Editor");
        static readonly FieldInfo Asks = Field("m_AssetMaybeDeleted", typeof(bool));
        static readonly FieldInfo Graph = Field("m_Selected", typeof(string));
        static double quietSince;

        static DeletedGraphs()
        {
            // With changed scripts in the same refresh, Unity tells the windows only after the scripts were reloaded.
            if (SessionState.GetBool(WatchKey, false))
            {
                Watch();
            }
        }

        static FieldInfo Field(string name, Type type)
        {
            FieldInfo field = Window == null ? null : Window.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            return field != null && field.FieldType == type ? field : null;
        }

        // From a refresh or a writing run until the editor has settled, over a script reload too.
        public static void Watch()
        {
            if (Asks == null || Graph == null)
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

        // Right after a refresh or a delete, before any window's Update.
        public static void TakeBack()
        {
            if (Asks == null || Graph == null)
            {
                return;
            }
            foreach (Object window in Resources.FindObjectsOfTypeAll(Window))
            {
                string path = (bool)Asks.GetValue(window) ? AssetDatabase.GUIDToAssetPath((string)Graph.GetValue(window)) : null;
                // With its file back the window only compares the two.
                if (path == null || File.Exists(DotAssetPaths.Absolute(path)))
                {
                    continue;
                }
                Asks.SetValue(window, false);
                SessionState.SetString(KeptKey, SessionState.GetString(KeptKey, string.Empty) + path + "\n");
            }
        }

        // What the next run warns about, once. Null when no window lost its file.
        public static string Warning()
        {
            TakeBack();
            string[] kept = SessionState.GetString(KeptKey, string.Empty).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray();
            SessionState.EraseString(KeptKey);
            return kept.Length == 0 ? null : string.Join(", ", kept) + " is open in a Shader Graph window and its file was deleted. "
                + "The window keeps the graph, use Save As in it or close it";
        }
    }
}
