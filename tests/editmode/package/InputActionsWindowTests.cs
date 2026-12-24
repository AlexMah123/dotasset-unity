using System;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DotAsset.Tests
{
    // The Input Actions window asks in a modal dialog when its file is deleted while it holds unsaved changes. In batch
    // mode the dialog answers itself, and the changes are gone.
    public sealed class InputActionsWindowTests : RunFixture
    {
        const string Actions = Folder + "/Input/Hero.inputactions";
        const string Moved = Folder + "/Moved.inputactions";
        const BindingFlags Own = BindingFlags.Instance | BindingFlags.NonPublic;
        EditorWindow window;
        object holder;

        // older: the window of Input System 1.16 and before, which keeps its state in another object.
        void OpenWithChanges(bool older)
        {
            Type type = Type.GetType("UnityEngine.InputSystem.Editor." + (older ? "InputActionEditorWindow" : "InputActionsEditorWindow") + ", Unity.InputSystem");
            FieldInfo manager = type == null ? null : type.GetField("m_ActionAssetManager", Own);
            if (type == null || (older && manager == null))
            {
                Assert.Ignore("this project has no Input Actions window of that kind");
            }
            AssetDatabase.CreateFolder(Folder, "Input");
            File.WriteAllText(Absolute(Actions), "{\"name\": \"Hero\", \"maps\": [], \"controlSchemes\": []}");
            AssetDatabase.ImportAsset(Actions);
            window = (EditorWindow)ScriptableObject.CreateInstance(type);
            holder = window;
            if (older)
            {
                holder = System.Runtime.Serialization.FormatterServices.GetUninitializedObject(manager.FieldType);
                manager.SetValue(window, holder);
            }
            holder.GetType().GetField("m_AssetGUID", Own).SetValue(holder, AssetDatabase.AssetPathToGUID(Actions));
            Changed(true);
        }

        void Changed(bool value)
        {
            holder.GetType().GetField("m_IsDirty", Own).SetValue(holder, value);
        }

        [TearDown]
        public void CloseWindow()
        {
            if (window != null)
            {
                Changed(false);
                Object.DestroyImmediate(window);
            }
        }

        [Test]
        public void AFileWithChangesInTheWindowIsRefused([Values(false, true)] bool older, [Values("DeleteAsset", "MoveAsset", "folder")] string run)
        {
            OpenWithChanges(older);
            string args = run == "MoveAsset" ? "-from=" + Actions + " -to=" + Moved : "-force";
            string[] assets = run == "MoveAsset" ? new string[0] : new[] { run == "folder" ? Folder + "/Input" : Actions };
            string name = run == "MoveAsset" ? run : "DeleteAsset";
            foreach (string apply in new[] { string.Empty, " -apply" })
            {
                RunResult r = Run(name, args + apply, assets);
                string lines = string.Join("\n", r.Lines.ToArray());
                Assert.AreEqual(1, r.ExitCode, lines);
                StringAssert.Contains(Actions + " has unsaved changes in the window", lines);
                StringAssert.Contains(window.GetType().FullName, lines);
                Assert.IsTrue(File.Exists(Absolute(Actions)));
            }
        }

        // Without unsaved changes, or with those of another file, the window stops nothing.
        [Test]
        public void TheWindowAloneStopsNothing([Values(false, true)] bool older)
        {
            OpenWithChanges(older);
            WritePng(Folder + "/Other.png");
            Ok("DeleteAsset", "-force", Folder + "/Other.png");
            Changed(false);
            Ok("MoveAsset", "-from=" + Actions + " -to=" + Moved);
        }
    }
}
