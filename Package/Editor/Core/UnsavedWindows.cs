using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace DotAsset
{
    // Editor windows with unsaved changes, a Shader Graph for one. EditorApplication.Exit asks about every window that
    // has hasUnsavedChanges set, in a modal dialog that holds the editor until somebody clicks (2022.3 to 6000.7).
    internal static class UnsavedWindows
    {
        const string BeforeRefreshKey = "DotAsset.WindowsBeforeRefresh";
        static readonly PropertyInfo Flag = typeof(EditorWindow).GetProperty("hasUnsavedChanges");
        // The Input System's Input Actions window keeps a flag of its own, and asks through EditorApplication.wantsToQuit
        // while it is set. The older window, in 1.16 and before, has it in the object that holds its asset. Null without
        // that package or window.
        static readonly FieldInfo InputActionsFlag = OwnField(InputWindow("InputActionsEditorWindow"), "m_IsDirty");
        static readonly FieldInfo OlderHolder = OwnField(InputWindow("InputActionEditorWindow"), "m_ActionAssetManager");
        static readonly FieldInfo OlderFlag = OwnField(OlderHolder == null ? null : OlderHolder.FieldType, "m_IsDirty");

        static Type InputWindow(string name)
        {
            return Type.GetType("UnityEngine.InputSystem.Editor." + name + ", Unity.InputSystem");
        }

        static FieldInfo OwnField(Type type, string name)
        {
            return type == null ? null : type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        }

        static IEnumerable<EditorWindow> All
        {
            get { return Resources.FindObjectsOfTypeAll<EditorWindow>().Where(w => w.hasUnsavedChanges || InputActionsUnsaved(w)); }
        }

        static bool InputActionsUnsaved(EditorWindow window)
        {
            object holder;
            FieldInfo flag = FlagOf(window, out holder);
            return flag != null && true.Equals(flag.GetValue(holder));
        }

        // The own flag of an Input Actions window and the object it is in, null for every other window.
        static FieldInfo FlagOf(EditorWindow window, out object holder)
        {
            bool older = OlderHolder != null && OlderHolder.DeclaringType.IsInstanceOfType(window);
            holder = older ? OlderHolder.GetValue(window) : window;
            FieldInfo flag = older ? OlderFlag : InputActionsFlag;
            return flag != null && flag.DeclaringType.IsInstanceOfType(holder) ? flag : null;
        }

        public static List<string> Names()
        {
            return All.Select(NameOf).OrderBy(n => n, StringComparer.Ordinal).ToList();
        }

        static string NameOf(EditorWindow window)
        {
            string title = window.titleContent == null ? null : window.titleContent.text;
            return (string.IsNullOrEmpty(title) ? "a window" : title) + " (" + window.GetType().FullName + ")";
        }

        // The Input Actions file at or under one of the roots that such a window holds with unsaved changes, null when there
        // is none. The window asks in a modal dialog when its file is deleted.
        public static string InputActionsUnder(IEnumerable<string> roots, out string windowName)
        {
            foreach (EditorWindow window in All)
            {
                object holder;
                FieldInfo guid = FlagOf(window, out holder) == null ? null : OwnField(holder.GetType(), "m_AssetGUID");
                string path = guid == null ? null : AssetDatabase.GUIDToAssetPath(guid.GetValue(holder) as string);
                if (!string.IsNullOrEmpty(path) && AssetScan.Under(path, roots))
                {
                    windowName = NameOf(window);
                    return path;
                }
            }
            windowName = null;
            return null;
        }

        // Unity asks by the flag alone, so it is cleared even when a window's own DiscardChanges throws or leaves it
        // set. The window is not closed instead: Shader Graph shows a dialog of its own then.
        public static void Discard()
        {
            foreach (EditorWindow window in All.ToList())
            {
                string name = NameOf(window);
                try
                {
                    window.DiscardChanges();
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[DotAsset] " + name + " could not discard its changes: " + e.Message);
                }
                // Discarding may have closed the window.
                if (window != null && window.hasUnsavedChanges)
                {
                    Flag.GetSetMethod(true).Invoke(window, new object[] { false });
                }
                if (window != null && InputActionsUnsaved(window))
                {
                    object holder;
                    FlagOf(window, out holder).SetValue(holder, false);
                }
            }
        }

        // A refresh may reload the scripts, and a window that does not keep its changes over that loses them. It is
        // not left out for such a window, or one graph left open with changes would stop every refresh.
        public static void BeforeRefresh()
        {
            SessionState.SetString(BeforeRefreshKey, string.Join("\n", Names()));
        }

        // What the run after the refresh warns about, once. Null when every window still has its changes.
        public static string LostInRefresh()
        {
            string[] before = SessionState.GetString(BeforeRefreshKey, string.Empty).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            SessionState.EraseString(BeforeRefreshKey);
            string[] lost = before.Length == 0 ? before : before.Except(Names()).ToArray();
            return lost.Length == 0 ? null : string.Join(", ", lost)
                + " had unsaved changes before files written to disk were imported for this run, and has none now. Check that window";
        }
    }
}
