using System;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace DotAsset.Tests
{
    // L-10: a Shader Graph window whose file is gone or was changed asks in a modal dialog on its next Update, and the
    // editor takes no task until somebody clicks. m_AssetMaybeDeleted and m_AssetMaybeChangedOnDisk make it ask.
    public sealed class OpenGraphTests : RunFixture
    {
        const string Graph = Folder + "/Glow.shadergraph";
        const string Older = " has unsaved changes in a Shader Graph window and its file was changed on disk";
        const string Warning = " is open in a Shader Graph window and its file was deleted";
        const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        static readonly Type Window = Type.GetType("UnityEditor.ShaderGraph.Drawing.MaterialGraphEditWindow, Unity.ShaderGraph.Editor");
        EditorWindow window;

        [SetUp]
        public void OpenGraph()
        {
            if (Window == null)
            {
                Assert.Ignore("this project has no Shader Graph");
            }
            LogAssert.ignoreFailingMessages = true;
            string source = AssetDatabase.FindAssets("t:Shader", new[] { "Packages" }).Select(AssetDatabase.GUIDToAssetPath)
                .First(p => p.EndsWith(".shadergraph", StringComparison.Ordinal));
            File.Copy(Absolute(source), Absolute(Graph));
            AssetDatabase.ImportAsset(Graph);
            window = (EditorWindow)ScriptableObject.CreateInstance(Window);
            Window.GetField("m_Selected", Fields).SetValue(window, AssetDatabase.AssetPathToGUID(Graph));
        }

        [TearDown]
        public void CloseGraph()
        {
            LogAssert.ignoreFailingMessages = true;
            if (window != null)
            {
                // With changes in it, a window that is closed opens a copy of itself, which stays for the tests after.
                Window.GetProperty("graphObject", Fields).SetValue(window, null);
                Object.DestroyImmediate(window);
                Assert.IsEmpty(Resources.FindObjectsOfTypeAll(Window), "a window is left open");
            }
        }

        bool Asks
        {
            get { return (bool)Window.GetField("m_AssetMaybeDeleted", Fields).GetValue(window); }
        }

        bool AsksToReload
        {
            get { return (bool)Window.GetField("m_AssetMaybeChangedOnDisk", Fields).GetValue(window); }
        }

        // The graph in the window, null when none is loaded.
        object Loaded
        {
            get
            {
                object holder = Window.GetProperty("graphObject", Fields).GetValue(window);
                return (Object)holder == null ? null : holder.GetType().GetProperty("graph", Fields).GetValue(holder);
            }
        }

        // The path is the graph's menu name in Unity, a value that is easy to change in the window and in the file.
        string MenuPath
        {
            get { return (string)Loaded.GetType().GetProperty("path", Fields).GetValue(Loaded); }
            set { Loaded.GetType().GetProperty("path", Fields).SetValue(Loaded, value); }
        }

        void Call(string method, params object[] arguments)
        {
            Window.GetMethod(method, Fields, null, arguments.Select(a => a.GetType()).ToArray(), null).Invoke(window, arguments);
        }

        // Loads the graph as a window on the screen does, saved so that window and file are the same.
        void Load()
        {
            Window.GetField("m_Selected", Fields).SetValue(window, null);
            Call("Initialize", AssetDatabase.AssetPathToGUID(Graph));
            Call("SaveAsset");
            Assert.IsNotNull(Loaded, "no graph loaded");
            Window.GetField("m_AssetMaybeChangedOnDisk", Fields).SetValue(window, false);
        }

        static void ChangeOnDisk()
        {
            string text = Text(Graph);
            string changed = System.Text.RegularExpressions.Regex.Replace(text, "\"m_Path\": \"[^\"]*\"", "\"m_Path\": \"Theirs\"");
            Assert.AreNotEqual(text, changed);
            File.WriteAllText(Absolute(Graph), changed);
        }

        [Test]
        public void AGraphChangedOnDiskIsReadAgainWithoutAQuestion()
        {
            Load();
            bool asks = true;
            string lines = UnsavedWindowTests.LinesAfterRefresh(() => asks = AsksToReload, ChangeOnDisk);
            Assert.IsFalse(asks, "the window would ask before the run");
            StringAssert.DoesNotContain(Graph, lines);
            Call("Update");
            Assert.AreEqual("Theirs", MenuPath);
        }

        [Test]
        public void AGraphWithUnsavedChangesIsKeptAndTheRunWarns()
        {
            Load();
            MenuPath = "Mine";
            bool asks = true;
            string lines = UnsavedWindowTests.LinesAfterRefresh(() => asks = AsksToReload, ChangeOnDisk);
            Assert.IsFalse(asks, "the window would ask before the run");
            StringAssert.Contains(Graph + Older, lines);
            Assert.AreEqual("Mine", MenuPath);
            StringAssert.DoesNotContain(Older, string.Join("\n", Ok("CommandCatalogExport", "").Lines.ToArray()), "warned twice");
        }

        // Deleted and written again with other content, a window told of the delete compares the two.
        [Test]
        public void AGraphThatCameBackDifferentIsReadAgain()
        {
            Load();
            byte[] graph = File.ReadAllBytes(Absolute(Graph));
            AssetDatabase.DeleteAsset(Graph);
            Assert.IsTrue(Asks, "Shader Graph told the window");
            File.WriteAllBytes(Absolute(Graph), graph);
            ChangeOnDisk();
            Ok("CommandCatalogExport", "");
            Assert.IsFalse(Asks || AsksToReload, "the window would ask after the run");
        }

        // Unity asks nothing then, and clears the flag itself.
        [Test]
        public void AGraphImportedAgainAsItWasIsLeftAlone()
        {
            Load();
            object loaded = Loaded;
            AssetDatabase.ImportAsset(Graph, ImportAssetOptions.ForceUpdate);
            Assert.IsTrue(AsksToReload, "Shader Graph told the window");
            StringAssert.DoesNotContain(Graph, string.Join("\n", Ok("CommandCatalogExport", "").Lines.ToArray()));
            Assert.IsTrue(AsksToReload);
            Assert.AreSame(loaded, Loaded);
        }

        [Test]
        public void ARefreshForARunLeavesNoQuestion()
        {
            bool asks = true;
            string lines = UnsavedWindowTests.LinesAfterRefresh(() => asks = Asks, () =>
            {
                File.Delete(Absolute(Graph));
                File.Delete(Absolute(Graph) + ".meta");
            });
            Assert.IsFalse(asks, "the window would ask before the run");
            StringAssert.Contains(Graph + Warning, lines);
            StringAssert.DoesNotContain(Warning, string.Join("\n", Ok("CommandCatalogExport", "").Lines.ToArray()), "warned twice");
        }

        [Test]
        public void ARunThatDeletesTheGraphLeavesNoQuestion()
        {
            RunResult r = Ok("DeleteAsset", "-apply -permanent -force", Graph);
            Assert.IsFalse(File.Exists(Absolute(Graph)));
            Assert.IsFalse(Asks, "the window would ask after the run");
            StringAssert.Contains(Graph + Warning, string.Join("\n", r.Lines.ToArray()));
        }

        // Unity may tell the window later, after a script reload. The look comes before the Update of every window then.
        [Test]
        public void AQuestionThatComesLateIsTakenBackBeforeAWindowAsks()
        {
            OpenGraphs.Watch();
            AssetDatabase.DeleteAsset(Graph);
            Assert.IsTrue(Asks, "Shader Graph told the window");
            EditorApplication.CallbackFunction other = () => { };
            EditorApplication.update += other;
            try
            {
                EditorApplication.update.GetInvocationList()[0].DynamicInvoke();
            }
            finally
            {
                EditorApplication.update -= other;
            }
            Assert.IsFalse(Asks);
            StringAssert.Contains(Graph + Warning, string.Join("\n", Ok("CommandCatalogExport", "").Lines.ToArray()));
        }

        // A graph that is there again has nothing to ask, the window looks at its file then.
        [Test]
        public void AGraphWhoseFileIsBackIsNoWarning()
        {
            byte[] graph = File.ReadAllBytes(Absolute(Graph));
            AssetDatabase.DeleteAsset(Graph);
            Assert.IsTrue(Asks, "Shader Graph told the window");
            File.WriteAllBytes(Absolute(Graph), graph);
            StringAssert.DoesNotContain(Warning, string.Join("\n", Ok("CommandCatalogExport", "").Lines.ToArray()));
            Assert.IsTrue(Asks);
        }
    }
}
