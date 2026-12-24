using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // A TextMeshPro text takes the default font of TMP Settings in its Awake. On an inactive object that does not run,
    // and the file named no font. Runs on the real TextMeshPro where a project has it with its settings, else on the
    // stand-ins in Runtime/.
    public sealed class DefaultFontTests : RunFixture
    {
        const string Label = Folder + "/Label.prefab";
        const string Other = Folder + "/Other.asset";
        const string Text3D = "TMPro.TextMeshPro";

        static ScriptableObject NewFont(string path)
        {
            string error;
            var font = ScriptableObject.CreateInstance(TypeResolver.Find("TMPro.TMP_FontAsset", typeof(ScriptableObject), out error));
            AssetDatabase.CreateAsset(font, path);
            return font;
        }

        // The project's own default font, or one made here.
        static Object Default()
        {
            var settings = Resources.Load("TMP Settings");
#if !DOTASSET_REAL_TMP
            if (settings == null)
            {
                AssetDatabase.CreateFolder(Folder, "Resources");
                var made = ScriptableObject.CreateInstance<TMPro.TMP_Settings>();
                made.Font = (TMPro.TMP_FontAsset)NewFont(Folder + "/Default.asset");
                AssetDatabase.CreateAsset(made, Folder + "/Resources/TMP Settings.asset");
                settings = Resources.Load("TMP Settings");
            }
#endif
            if (settings == null)
            {
                Assert.Ignore("TextMeshPro is here without its settings");
            }
            Object font = new SerializedObject(settings).FindProperty("m_defaultFontAsset").objectReferenceValue;
            Assert.IsNotNull(font);
            return font;
        }

        static Object FontIn(GameObject root, string path)
        {
            string error;
            Component text = root.transform.Find(path).GetComponent(TypeResolver.Find(Text3D, typeof(Component), out error));
            return new SerializedObject(text).FindProperty("m_fontAsset").objectReferenceValue;
        }

        static Object FontIn(string prefab, string path)
        {
            return FontIn(AssetDatabase.LoadAssetAtPath<GameObject>(prefab), path);
        }

        static string Add(bool active, string properties)
        {
            return "{'Op': 'AddGameObject', 'Parent': 'Label', 'Name': 'Text', 'Active': " + (active ? "true" : "false") + ", 'Components': [{'Type': '" + Text3D + "', 'Properties': {'m_text': 'Hi'" + properties + "}}]}";
        }

        void Create(bool active, string properties = "")
        {
            Ok("CreateAsset", Spec("{'Assets': [{'Kind': 'Prefab', 'Path': '" + Label + "', 'Root': 'Label', 'Ops': ["
                + Add(active, properties) + "]}]}"));
        }

        [Test]
        public void ANewPrefabNamesTheDefaultFont([Values(true, false)] bool active)
        {
            Object font = Default();
            Create(active);
            Assert.AreEqual(font, FontIn(Label, "Text"));
        }

        [Test]
        public void EditPrefabNamesTheDefaultFont([Values(true, false)] bool active)
        {
            Object font = Default();
            Ok("EditPrefab", Spec("{'Targets': [{'AssetPath': '" + Crate + "', 'Ops': [{'Op': 'AddGameObject', 'Parent': 'Crate', 'Name': 'Text', 'Active': " + (active ? "true" : "false") + "},"
                + "{'Op': 'AddComponent', 'Path': 'Crate/Text', 'Type': '" + Text3D + "'}]}]}") + " -apply");
            Assert.AreEqual(font, FontIn(Crate, "Text"));
        }

        [Test]
        public void EditSceneNamesTheDefaultFont([Values(true, false)] bool active)
        {
            string guid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(Default()));
            StringAssert.DoesNotContain(guid, Text(Scene));
            Ok("EditScene", Spec("{'Targets': [{'AssetPath': '" + Scene + "', 'Ops': [{'Op': 'AddGameObject', 'Name': 'Text', 'Active': " + (active ? "true" : "false") + "},"
                + "{'Op': 'AddComponent', 'Path': 'Text', 'Type': '" + Text3D + "'}]}]}") + " -apply");
            StringAssert.Contains("m_fontAsset: {fileID: 11400000, guid: " + guid, Text(Scene));
        }

        [Test]
        public void AFontTheSpecNamesStays([Values(true, false)] bool active)
        {
            Default();
            Object other = NewFont(Other);
            Create(active, ", 'm_fontAsset': '" + Other + "'");
            Assert.AreEqual(other, FontIn(Label, "Text"));
        }

        // On an active object TextMeshPro fills it in again.
        [Test]
        public void AFontTheSpecSetsToNullStaysEmpty()
        {
            Default();
            Create(false, ", 'm_fontAsset': null");
            Assert.IsNull(FontIn(Label, "Text"));
        }

#if !DOTASSET_REAL_TMP
        [Test]
        public void WithoutTextMeshProsSettingsTheFontStaysEmpty()
        {
            if (Resources.Load("TMP Settings") != null)
            {
                Assert.Ignore("the project has TMP Settings");
            }
            Create(false);
            Assert.IsNull(FontIn(Label, "Text"));
        }
#endif
    }
}
