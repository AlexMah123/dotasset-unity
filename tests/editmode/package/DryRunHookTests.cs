using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace DotAsset.Tests
{
    // The save, create, move and delete hooks refuse a write a command makes during a dry run without checking for it.
    public sealed class DryRunHookTests : RunFixture
    {
        Scene open;

        [TearDown]
        public void CloseScene()
        {
            if (open.IsValid())
            {
                EditorSceneManager.CloseScene(open, true);
            }
            open = default(Scene);
        }

        // Runs write inside a dry run and returns its log.
        static RunLog DryRun(System.Action write)
        {
            LogAssert.ignoreFailingMessages = true;
            var log = new RunLog("DryRunHookTests", false);
            RunJournal.BeginDryRun(log);
            try
            {
                write();
            }
            finally
            {
                RunJournal.EndDryRun();
            }
            return log;
        }

        static void Refused(RunLog log, string action)
        {
            string lines = string.Join("\n", log.Lines.ToArray());
            StringAssert.Contains("the dry run tried to " + action + " ", lines);
        }

        static void Unchanged(string asset, byte[] before)
        {
            Assert.IsTrue(File.Exists(Absolute(asset)), asset + " is gone");
            CollectionAssert.AreEqual(before, File.ReadAllBytes(Absolute(asset)), asset + " changed");
        }

        [Test]
        public void ACreatedAssetIsGoneAfterTheDryRun()
        {
            string created = Folder + "/DryCreated.mat";
            var red = AssetDatabase.LoadAssetAtPath<Material>(Red);
            RunLog log = DryRun(() => AssetDatabase.CreateAsset(new Material(red), created));
            Refused(log, "create");
            Assert.IsFalse(File.Exists(Absolute(created)), "the created asset is still there");
            Assert.IsFalse(File.Exists(Absolute(created) + ".meta"), "its .meta is still there");
        }

        [Test]
        public void AMoveIsRefused()
        {
            string moved = Folder + "/DryMoved.mat";
            byte[] before = File.ReadAllBytes(Absolute(Red));
            string error = null;
            RunLog log = DryRun(() => error = AssetDatabase.MoveAsset(Red, moved));
            Assert.IsNotEmpty(error, "MoveAsset went through");
            Refused(log, "move");
            Unchanged(Red, before);
            Assert.IsFalse(File.Exists(Absolute(moved)), "the file is at the new path");
        }

        [Test]
        public void ADeleteIsRefused()
        {
            byte[] before = File.ReadAllBytes(Absolute(Red));
            bool deleted = true;
            RunLog log = DryRun(() => deleted = AssetDatabase.DeleteAsset(Red));
            Assert.IsFalse(deleted, "DeleteAsset went through");
            Refused(log, "delete");
            Unchanged(Red, before);
        }

        [Test]
        public void ASceneSaveIsRefused()
        {
            open = EditorSceneManager.OpenScene(Scene, OpenSceneMode.Additive);
            SceneManager.MoveGameObjectToScene(new GameObject("Unsaved"), open);
            EditorSceneManager.MarkSceneDirty(open);
            byte[] before = File.ReadAllBytes(Absolute(Scene));
            RunLog log = DryRun(() => EditorSceneManager.SaveScene(open));
            Refused(log, "save");
            Unchanged(Scene, before);
        }
    }
}
