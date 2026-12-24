using System;
using System.IO;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace DotAsset.Tests
{
    // --open-scene on a scene file another program wrote, which Unity has not imported yet.
    public sealed class OpenSceneRequestTests : RunFixture
    {
        [TearDown]
        public void LeaveTheScene()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }

        static JObject Ask(string scene)
        {
            LogAssert.ignoreFailingMessages = true;
            string request = DotAssetPaths.Combine(Path.GetTempPath(), "openscene." + Guid.NewGuid().ToString("N"));
            File.WriteAllText(request + ".json", new JObject { ["Scenes"] = new JArray(scene), ["Force"] = true }.ToString());
            try
            {
                TaskQueue.OpenScenes(request + ".json");
                return JObject.Parse(File.ReadAllText(request + ".result.json"));
            }
            finally
            {
                File.Delete(request + ".json");
                File.Delete(request + ".result.json");
            }
        }

        [TestCase("New.unity")]
        [TestCase("NewFolder/New.unity")]
        public void ASceneOnlyOnDiskIsImportedAndOpened(string name)
        {
            string scene = Folder + "/" + name;
            Directory.CreateDirectory(Path.GetDirectoryName(Absolute(scene)));
            File.Copy(Absolute(Scene), Absolute(scene));
            JObject answer = Ask(scene);
            Assert.IsTrue((bool)answer["Opened"], (string)answer["Error"]);
            Assert.AreEqual(scene, SceneManager.GetActiveScene().path);
        }

        [Test]
        public void WhatIsNoSceneIsRefusedAsBefore()
        {
            string text = Folder + "/Note.txt";
            File.WriteAllText(Absolute(text), "a");
            string outside = DotAssetPaths.Combine(Path.GetTempPath(), "DotAsset" + Guid.NewGuid().ToString("N") + ".unity");
            File.Copy(Absolute(Scene), outside);
            try
            {
                foreach (string path in new[] { Folder + "/Missing.unity", text, outside, Red, "Library/New.unity" })
                {
                    JObject answer = Ask(path);
                    Assert.IsFalse((bool)answer["Opened"], path);
                    Assert.AreEqual("no scene at " + path, (string)answer["Error"]);
                }
                Assert.IsFalse(File.Exists(Absolute(text) + ".meta"), "a file that is no scene was imported");
            }
            finally
            {
                File.Delete(outside);
            }
        }
    }
}
