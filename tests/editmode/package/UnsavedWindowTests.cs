using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace DotAsset.Tests
{
    // An editor window with unsaved changes makes Unity ask in a modal dialog when it closes, where nobody may be.
    public sealed class UnsavedWindowTests
    {
        const string Named = "Quest Editor (DotAsset.Tests.UnsavedWindowTests+QuestWindow)";
        QuestWindow window;

        class QuestWindow : EditorWindow
        {
            public Action OnDiscard;

            public void Edit()
            {
                hasUnsavedChanges = true;
            }

            public override void DiscardChanges()
            {
                if (OnDiscard != null)
                {
                    OnDiscard();
                    return;
                }
                base.DiscardChanges();
            }
        }

        [SetUp]
        public void OpenWindow()
        {
            window = ScriptableObject.CreateInstance<QuestWindow>();
            window.titleContent = new GUIContent("Quest Editor");
        }

        [TearDown]
        public void DestroyWindow()
        {
            if (window != null)
            {
                Object.DestroyImmediate(window);
            }
        }

        [Test]
        public void QuitNamesTheWindow()
        {
            StringAssert.DoesNotContain("Quest Editor", TaskQueue.UnsavedWork("quit", true) ?? string.Empty);
            window.Edit();
            string refusal = TaskQueue.UnsavedWork("quit", true);
            StringAssert.Contains(Named, refusal ?? "nothing is unsaved");
            StringAssert.Contains("quit with --force", refusal);
        }

        // What --quit --force does first. Unity asks for every window whose flag is still set.
        [TestCase("discards")]
        [TestCase("throws")]
        [TestCase("keeps")]
        [TestCase("closes")]
        public void ForceLeavesNoWindowToAskFor(string how)
        {
            LogAssert.ignoreFailingMessages = true;
            window.Edit();
            if (how == "throws")
            {
                window.OnDiscard = () => { throw new InvalidOperationException("no graph loaded"); };
            }
            else if (how == "keeps")
            {
                window.OnDiscard = () => { };
            }
            else if (how == "closes")
            {
                window.OnDiscard = () => Object.DestroyImmediate(window);
            }
            UnsavedWindows.Discard();
            CollectionAssert.IsEmpty(UnsavedWindows.Names());
        }

        // The Input Actions window has a flag of its own and asks through EditorApplication.wantsToQuit.
        [Test]
        public void AnInputActionsWindowRefusesTheQuitAndForceClosesIt()
        {
            Type type = Type.GetType("UnityEngine.InputSystem.Editor.InputActionsEditorWindow, Unity.InputSystem");
            FieldInfo dirty = type == null ? null : type.GetField("m_IsDirty", BindingFlags.Instance | BindingFlags.NonPublic);
            if (dirty == null)
            {
                Assert.Ignore("this project has no Input Actions window");
            }
            var actions = (EditorWindow)ScriptableObject.CreateInstance(type);
            try
            {
                StringAssert.DoesNotContain(type.FullName, TaskQueue.UnsavedWork("quit", true) ?? string.Empty);
                dirty.SetValue(actions, true);
                StringAssert.Contains(type.FullName, TaskQueue.UnsavedWork("quit", true) ?? "nothing is unsaved");
                UnsavedWindows.Discard();
                Assert.IsFalse((bool)dirty.GetValue(actions), "the window would still ask");
                CollectionAssert.IsEmpty(UnsavedWindows.Names());
            }
            finally
            {
                dirty.SetValue(actions, false);
                Object.DestroyImmediate(actions);
            }
        }

        // The window of Input System 1.16 and older keeps the flag in the object that holds its asset.
        [Test]
        public void TheOlderInputActionsWindowDoesTheSame()
        {
            Type type = Type.GetType("UnityEngine.InputSystem.Editor.InputActionEditorWindow, Unity.InputSystem");
            FieldInfo holder = type == null ? null : type.GetField("m_ActionAssetManager", BindingFlags.Instance | BindingFlags.NonPublic);
            if (holder == null)
            {
                Assert.Ignore("this project has no Input Actions window of that kind");
            }
            FieldInfo dirty = holder.FieldType.GetField("m_IsDirty", BindingFlags.Instance | BindingFlags.NonPublic);
            object manager = System.Runtime.Serialization.FormatterServices.GetUninitializedObject(holder.FieldType);
            var actions = (EditorWindow)ScriptableObject.CreateInstance(type);
            try
            {
                StringAssert.DoesNotContain(type.FullName, TaskQueue.UnsavedWork("quit", true) ?? string.Empty, "a window without an asset");
                holder.SetValue(actions, manager);
                StringAssert.DoesNotContain(type.FullName, TaskQueue.UnsavedWork("quit", true) ?? string.Empty);
                dirty.SetValue(manager, true);
                StringAssert.Contains(type.FullName, TaskQueue.UnsavedWork("quit", true) ?? "nothing is unsaved");
                UnsavedWindows.Discard();
                Assert.IsFalse((bool)dirty.GetValue(manager), "the window would still ask");
                CollectionAssert.IsEmpty(UnsavedWindows.Names());
            }
            finally
            {
                dirty.SetValue(manager, false);
                holder.SetValue(actions, manager);
                Object.DestroyImmediate(actions);
            }
        }

        // Another scene leaves the windows as they are.
        [Test]
        public void OpeningASceneDoesNotAskForTheWindow()
        {
            window.Edit();
            StringAssert.DoesNotContain("Quest Editor", TaskQueue.UnsavedWork("open the scene") ?? string.Empty);
        }

        [Test]
        public void TheRunSaysWhenTheRefreshResetTheWindow()
        {
            window.Edit();
            StringAssert.Contains(Named + " had unsaved changes", LinesAfterRefresh(() => window.DiscardChanges()));
        }

        // A graph left open with changes neither stops the refresh nor adds a warning to every run.
        [Test]
        public void AWindowThatKeepsItsChangesIsNoWarning()
        {
            window.Edit();
            string lines = LinesAfterRefresh(() => { });
            StringAssert.DoesNotContain("Quest Editor", lines);
            StringAssert.DoesNotContain("were not imported", lines);
        }

        // Takes a task the way the queue does: the refresh on the first tick, the run on the next. before is what another
        // program did by then.
        internal static string LinesAfterRefresh(Action refreshed, Action before = null)
        {
            if (before != null)
            {
                before();
            }
            LogAssert.ignoreFailingMessages = true;
            string root = DotAssetPaths.Combine(DotAssetPaths.ProjectRoot, TaskQueueProtocol.QueueRelative);
            foreach (string folder in new[] { TaskQueueProtocol.Pending, TaskQueueProtocol.Processing, TaskQueueProtocol.Done })
            {
                Directory.CreateDirectory(root + "/" + folder);
            }
            string id = Guid.NewGuid().ToString("N");
            string pending = root + "/" + TaskQueueProtocol.Pending + "/" + id + ".json";
            string done = root + "/" + TaskQueueProtocol.Done + "/" + id + ".json";
            File.WriteAllText(pending, new JObject { ["Id"] = id, ["RunName"] = "CommandCatalogExport", ["Refresh"] = "always" }.ToString());
            try
            {
                TaskQueue.Take(pending, true);
                Assert.IsTrue(File.Exists(pending), "the task ran without a refresh");
                refreshed();
                TaskQueue.Take(pending, true);
                Assert.IsTrue(File.Exists(done), "the task was not taken");
                return string.Join("\n", JObject.Parse(File.ReadAllText(done))["Lines"].Select(l => (string)l).ToArray());
            }
            finally
            {
                File.Delete(pending);
                File.Delete(done);
            }
        }
    }
}
