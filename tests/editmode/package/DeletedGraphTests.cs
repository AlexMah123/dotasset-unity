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
    // L-10: a Shader Graph window whose file is gone asks in a modal dialog on its next Update, and the editor takes no
    // task until somebody clicks. m_AssetMaybeDeleted is what makes it ask.
    public sealed class DeletedGraphTests : RunFixture
    {
        const string Graph = Folder + "/Glow.shadergraph";
        const string Warning = " is open in a Shader Graph window and its file was deleted";
        const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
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
            // URP leaves an imported graph marked dirty.
            foreach (Object o in AssetDatabase.LoadAllAssetsAtPath(Graph))
            {
                EditorUtility.ClearDirty(o);
            }
            window = (EditorWindow)ScriptableObject.CreateInstance(Window);
            Window.GetField("m_Selected", Fields).SetValue(window, AssetDatabase.AssetPathToGUID(Graph));
        }

        [TearDown]
        public void CloseGraph()
        {
            LogAssert.ignoreFailingMessages = true;
            if (window != null)
            {
                Object.DestroyImmediate(window);
            }
        }

        bool Asks
        {
            get { return (bool)Window.GetField("m_AssetMaybeDeleted", Fields).GetValue(window); }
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
            DeletedGraphs.Watch();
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
