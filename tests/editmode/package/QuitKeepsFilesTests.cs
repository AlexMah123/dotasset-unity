using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // --quit: Unity saves every asset with unsaved changes as it closes, over a file another program changed since.
    public sealed class QuitKeepsFilesTests : RunFixture
    {
        static void Unsaved(string path)
        {
            Object main = path == Crate ? AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponent<Rigidbody>() : AssetDatabase.LoadMainAssetAtPath(path);
            if (path == Crate)
            {
                ((Rigidbody)main).mass = 77;
            }
            EditorUtility.SetDirty(main);
        }

        static void Outside(string path)
        {
            string text = Text(path);
            File.WriteAllText(Absolute(path), text + (path.EndsWith(".meta") ? "  \n" : "# theirs\n"));
        }

        [TestCase(Red)]
        [TestCase(Crate)]
        [TestCase(Door)]
        public void AFileChangedOnDiskRefusesTheQuit(string path)
        {
            Unsaved(path);
            // As Unity knows it: saved as Unity closes, as before.
            StringAssert.DoesNotContain(path, TaskQueue.UnsavedWork("quit", true) ?? string.Empty);
            Outside(path);
            string refusal = TaskQueue.UnsavedWork("quit", true);
            Assert.AreEqual("unsaved changes in files that were changed on disk, which closing would write over: " + path
                + ". Quit with --force to keep the files on disk", refusal);
            // Opening another scene saves no asset.
            StringAssert.DoesNotContain(path, TaskQueue.UnsavedWork("open the scene") ?? string.Empty);
        }

        [Test]
        public void ImportSettingsAndADeletedFileCountToo()
        {
            string png = Folder + "/Rock.png";
            File.WriteAllBytes(Absolute(png), new Texture2D(2, 2).EncodeToPNG());
            AssetDatabase.ImportAsset(png);
            EditorUtility.SetDirty(AssetImporter.GetAtPath(png));
            Outside(png + ".meta");
            Unsaved(Red);
            File.Delete(Absolute(Red));
            string refusal = TaskQueue.UnsavedWork("quit", true);
            StringAssert.Contains(png, refusal);
            StringAssert.Contains(Red, refusal);
        }

        // F6: a --serve host has no menu and no Project window. These tests run in one, as far as a message can tell.
        [TestCase(false, "Close the host with --quit, it saves them")]
        [TestCase(true, "Close the host with --quit --force, it keeps the file on disk")]
        public void AHeadlessHostIsToldWhatWorksThere(bool changed, string advice)
        {
            Unsaved(Red);
            if (changed)
            {
                Outside(Red);
            }
            RunResult r = Run("EditMaterial", Spec("{'Targets': [{'AssetPath': '" + Red + "', 'RenderQueue': 2450}]}"));
            string reason;
            HostRefresh.Look(true, out reason);
            foreach (string said in new[] { string.Join("\n", r.Lines.ToArray()), reason })
            {
                StringAssert.Contains(Red + " has unsaved changes in the editor", said);
                StringAssert.Contains(advice, said);
                StringAssert.DoesNotContain("Save Project", said);
                StringAssert.DoesNotContain("Reimport", said);
            }
        }

        [Test]
        public void AnOpenEditorIsToldAboutItsMenu()
        {
            Assert.AreEqual("Save them (File > Save Project), or discard them with Reimport on the asset", OpenWork.SaveHow(Red, false));
            Assert.AreEqual("Save them (File > Save Project)", OpenWork.SaveHow("ProjectSettings/TimeManager.asset", false));
        }

        [Test]
        public void ForceLeavesTheFileOnDiskAsItIs()
        {
            Unsaved(Red);
            Unsaved(Crate);
            Unsaved(Door);
            Outside(Red);
            Outside(Crate);
            HostRefresh.DropUnsavedOverChanged();
            Assert.IsNull(TaskQueue.UnsavedWork("quit", true));
            Assert.IsFalse(HostRefresh.DirtyFiles().Contains(Red), "Unity would still save " + Red);
            Assert.IsFalse(HostRefresh.DirtyFiles().Contains(Crate), "Unity would still save " + Crate);
            StringAssert.EndsWith("# theirs\n", Text(Red));
            // Its file did not change, so its changes are still saved.
            Assert.IsTrue(HostRefresh.DirtyFiles().Contains(Door), "the unsaved work in " + Door + " is gone");
        }
    }
}
