using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // After the import of a material without its version stamp, URP saves the whole project as soon as a frame was
    // rendered, the user's unsaved changes too. In a test run URP only asks for that save and never makes it.
    public sealed class UrpSaveTests : RunFixture
    {
        const string Made = Folder + "/Made.mat";
        const BindingFlags Statics = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        FieldInfo flag;
        List<string> waiting;
        PropertyInfo version;
        object versionBefore;

        [SetUp]
        public void FindUrp()
        {
            Type type = Type.GetType("UnityEditor.Rendering.Universal.MaterialPostprocessor, Unity.RenderPipelines.Universal.Editor");
            if (type == null)
            {
                Assert.Ignore("this project has no URP");
            }
            flag = type.GetField("s_NeedsSavingAssets", Statics);
            waiting = (List<string>)type.GetField("s_ImportedAssetThatNeedSaving", Statics).GetValue(null);
            version = type.Assembly.GetType("UnityEditor.Rendering.Universal.UniversalProjectSettings").GetProperty("materialVersionForUpgrade", Statics);
            versionBefore = version.GetValue(null);
            version.SetValue(null, ((Array)type.GetField("k_Upgraders", Statics).GetValue(null)).Length);
            Asked = false;
            waiting.Clear();
        }

        [TearDown]
        public void PutBack()
        {
            if (flag != null)
            {
                version.SetValue(null, versionBefore);
                Asked = false;
                waiting.Clear();
            }
        }

        bool Asked
        {
            get { return (bool)flag.GetValue(null); }
            set { flag.SetValue(null, value); }
        }

        void Create()
        {
            Ok("CreateAsset", Spec("{'Assets': [{'Kind': 'Material', 'Path': '" + Made + "', 'Shader': 'Universal Render Pipeline/Lit'}]}"));
        }

        // As another program or an older URP writes it.
        static void RemoveStamp()
        {
            string text = Regex.Replace(Text(Made), @"--- !u!114 &.*?(?=--- !u!|\z)", string.Empty, RegexOptions.Singleline);
            StringAssert.DoesNotContain("MonoBehaviour", text);
            File.WriteAllText(Absolute(Made), text);
        }

        static void EditDoor()
        {
            EditorUtility.SetDirty(AssetDatabase.LoadMainAssetAtPath(Door));
        }

        [Test]
        public void ACreatedMaterialLeavesNoSaveBehind()
        {
            EditDoor();
            Create();
            StringAssert.Contains("MonoBehaviour", Text(Made), "URP's version stamp is not in the file");
            Assert.IsFalse(Asked, "URP would save the whole project");
            CollectionAssert.IsEmpty(waiting);
            Assert.IsTrue(HostRefresh.DirtyFiles().Contains(Door), "the unsaved work in " + Door + " is gone");
        }

        [Test]
        public void ACreateTheDryRunRefusedLeavesNoSaveBehind()
        {
            RunResult r = Run("EditMaterialProbe", "-path=" + Made);
            StringAssert.Contains("the dry run tried to create " + Made, string.Join("\n", r.Lines.ToArray()));
            Assert.IsFalse(File.Exists(Absolute(Made)));
            Assert.IsFalse(Asked, "URP would save the whole project");
            CollectionAssert.IsEmpty(waiting);
        }

        [Test]
        public void ASaveAskedForBeforeTheRunStays()
        {
            Asked = true;
            Create();
            Assert.IsTrue(Asked);
            CollectionAssert.Contains(waiting, Made);
        }

        // The save also notes that the project's materials are upgraded.
        [Test]
        public void ASaveThatEndsAnUpgradeStays()
        {
            version.SetValue(null, (int)version.GetValue(null) - 1);
            Create();
            Assert.IsTrue(Asked);
            CollectionAssert.Contains(waiting, Made);
        }

        [Test]
        public void AMaterialTheRunDidNotSaveKeepsTheSave()
        {
            Create();
            RemoveStamp();
            Asked = false;
            waiting.Clear();
            RunResult r = Ok("EditMaterialProbe", "-apply -path=" + Made);
            Assert.IsTrue(Asked, "the stamp was not saved, URP still has to");
            CollectionAssert.Contains(waiting, Made);
            Assert.IsFalse(r.Lines.Any(l => l.Contains("did not save it")), "the mark is URP's, not the run's");
        }

        [Test]
        public void AChangeOfTheRunIsDroppedAlsoWhileUrpWaits()
        {
            Create();
            Asked = true;
            waiting.Add(Made);
            int queue = AssetDatabase.LoadAssetAtPath<Material>(Made).renderQueue;
            Run("EditLeftoverProbe", "-apply -fail", Made);
            CollectionAssert.DoesNotContain(HostRefresh.DirtyFiles(), Made);
            Assert.AreEqual(queue, AssetDatabase.LoadAssetAtPath<Material>(Made).renderQueue);
        }

        [Test]
        public void TheWarningNamesTheWorkUrpWillSave()
        {
            Create();
            RemoveStamp();
            Asked = false;
            waiting.Clear();
            AssetDatabase.ImportAsset(Made, ImportAssetOptions.ForceUpdate);
            Assert.IsNull(UrpSave.AfterRun(true), "it was asked for before the run");
            Assert.IsNull(UrpSave.AfterRun(false), "nothing else is unsaved");
            EditDoor();
            string warning = UrpSave.AfterRun(false);
            StringAssert.Contains(Door, warning ?? "no warning");
            StringAssert.DoesNotContain(Made, warning);
            Assert.IsTrue(Asked);
        }

        [Test]
        public void TheWarningNamesFiveFiles()
        {
            Assert.AreEqual("a, b", UrpSave.Names(new[] { "a", "b" }));
            Assert.AreEqual("a, b, c, d, e and 2 more", UrpSave.Names(new[] { "a", "b", "c", "d", "e", "f", "g" }));
        }
    }
}
