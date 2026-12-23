using System;
using System.Reflection;
using UnityEditor;
using UnityEditor.Search;

namespace DotAsset
{
    // From 6.3 on Unity indexes the project for its search window at startup, in a headless host too. A script reload
    // that comes while the index merges changes can hang Unity for good, seen on 6000.3.27f1: the reload cancels the
    // merge and waits for its lock, the merge holds the lock and waits for the cancel. Nobody searches in a host, so it
    // does not start the index. The next editor that does compares the files with the index and catches up.
    internal static class HostSearchIndex
    {
        // Unity's own note that this session started the index, so that a domain reload does not start it again.
        public const string StartedKey = "IndexingOnEditorStartup_Started";

        // Call it before the first editor update, in which Unity starts the index. Does nothing before 6.3.
        public static void DoNotStart()
        {
            Type init = typeof(SearchService).Assembly.GetType("UnityEditor.Search.SearchInit");
            MethodInfo start = init == null ? null : init.GetMethod("IndexationOnStartup",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
            if (start == null)
            {
                return;
            }
            SessionState.SetBool(StartedKey, true);
            EditorApplication.delayCall -= (EditorApplication.CallbackFunction)Delegate.CreateDelegate(typeof(EditorApplication.CallbackFunction), start);
        }
    }
}
