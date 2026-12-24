using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // Unity 6 renamed serialized fields of built-in components and leaves an old one there at times, empty and without effect.
    public sealed class RenamedPropertyTests : RunFixture
    {
        const string Hum = Folder + "/Hum.wav";
        const string Horn = Folder + "/Horn.prefab";

        static void NewClipAsset()
        {
            using (var wav = new BinaryWriter(File.Create(Absolute(Hum))))
            {
                wav.Write(Encoding.ASCII.GetBytes("RIFF"));
                wav.Write(36 + 1600);
                wav.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                wav.Write(16);
                wav.Write((short)1);
                wav.Write((short)1);
                wav.Write(8000);
                wav.Write(16000);
                wav.Write((short)2);
                wav.Write((short)16);
                wav.Write(Encoding.ASCII.GetBytes("data"));
                wav.Write(1600);
                wav.Write(new byte[1600]);
            }
            AssetDatabase.ImportAsset(Hum);
        }

        static AudioClip Played()
        {
            return AssetDatabase.LoadAssetAtPath<GameObject>(Horn).GetComponent<AudioSource>().clip;
        }

        // A spec written for 2022.3 runs on Unity 6 too.
        [Test]
        public void TheOldNameOfAnAudioSourcesClipWorks()
        {
            NewClipAsset();
            Ok("CreateAsset", Spec("{'Assets': [{'Kind': 'Prefab', 'Path': '" + Horn + "', 'Root': 'Horn', 'Components': [{'Type': 'AudioSource', 'Properties': {'m_audioClip': '" + Hum + "'}}]}]}"));
            Assert.AreEqual("Hum", Played() == null ? "nothing" : Played().name);
            string clear = Spec("{'Targets': [{'AssetPath': '" + Horn + "', 'Ops': [{'Op': 'Set', 'Path': 'Horn', 'Component': 'AudioSource', 'Properties': {'m_audioClip': null}}]}]}");
            RunResult dry = Ok("EditPrefab", clear);
            Assert.AreEqual(1, dry.Plan.Count(p => p["Property"] != null), string.Join("\n", dry.Lines.ToArray()));
            Ok("EditPrefab", clear + " -apply");
            Assert.IsNull(Played());
        }

        [TestCase("m_LinearDrag", "m_LinearDamping")]
        [TestCase("linearDrag", "m_LinearDamping")]
        [TestCase("m_AngularDrag", "m_AngularDamping")]
        public void TheOldNameOfADampingWorks(string old, string now)
        {
            Ok("CreateAsset", Spec("{'Assets': [{'Kind': 'Prefab', 'Path': '" + Horn + "', 'Root': 'Horn', 'Components': [{'Type': 'Rigidbody2D', 'Properties': {'" + old + "': 3}}]}]}"));
            using (var so = new SerializedObject(AssetDatabase.LoadAssetAtPath<GameObject>(Horn).GetComponent<Rigidbody2D>()))
            {
                SerializedProperty p = so.FindProperty(now) ?? so.FindProperty("m_" + char.ToUpperInvariant(old.Replace("m_", string.Empty)[0]) + old.Replace("m_", string.Empty).Substring(1));
                Assert.AreEqual(3f, p.floatValue);
            }
        }

        // An export lists both names, the old one empty. Written back it changes nothing.
        [Test]
        public void AnExportedAudioSourceFedBackKeepsItsClip()
        {
            NewClipAsset();
            Ok("CreateAsset", Spec("{'Assets': [{'Kind': 'Prefab', 'Path': '" + Horn + "', 'Root': 'Horn', 'Components': [{'Type': 'AudioSource'}]}]}"));
            GameObject root = PrefabUtility.LoadPrefabContents(Horn);
            root.GetComponent<AudioSource>().clip = AssetDatabase.LoadAssetAtPath<AudioClip>(Hum);
            PrefabUtility.SaveAsPrefabAsset(root, Horn);
            PrefabUtility.UnloadPrefabContents(root);
            string properties = Component(Export("PrefabExport", Horn, "-full"), "Horn", "AudioSource")["Properties"].ToString();
            Ok("EditPrefab", Spec("{'Targets': [{'AssetPath': '" + Horn + "', 'Ops': [{'Op': 'Set', 'Path': 'Horn', 'Component': 'AudioSource', 'Properties': " + properties + "}]}]}") + " -apply");
            Assert.AreEqual("Hum", Played() == null ? "nothing" : Played().name);
        }
    }
}
