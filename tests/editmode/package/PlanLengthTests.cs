using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // -maxarray and -maxstring set how much of a value a dry run's plan shows, never what is written.
    public sealed class PlanLengthTests : RunFixture
    {
        const string Item = Folder + "/Sword.asset";
        static readonly string Long = new string('a', 300);

        [SetUp]
        public void NewItem()
        {
            AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<ItemDefinition>(), Item);
        }

        string Tags()
        {
            string tags = string.Join(", ", Enumerable.Range(0, 30).Select(i => "'t" + i + "'").ToArray());
            return Spec("{'Targets': [{'AssetPath': '" + Item + "', 'Properties': {'tags': [" + tags + "], 'displayName': '" + Long + "'}}]}");
        }

        static JToken After(RunResult r, string property)
        {
            return r.Plan.First(p => (string)p["Property"] == property)["After"];
        }

        static string Note(RunResult r)
        {
            return (string)r.ToJson()["PlanNote"];
        }

        [Test]
        public void ThePlanShowsAsMuchAsAsked()
        {
            string spec = Tags();
            RunResult r = Ok("EditAsset", spec);
            Assert.AreEqual(21, ((JArray)After(r, "tags")).Count);
            Assert.AreEqual(30, (int)((JArray)After(r, "tags")).Last["$truncated"]);
            StringAssert.Contains("truncated", (string)After(r, "displayName"));
            StringAssert.Contains("-maxarray", Note(r));
            StringAssert.Contains(Note(r), r.Lines.Last(l => l.Contains("-maxarray")));

            r = Ok("EditAsset", spec + " -maxarray=30 -maxstring=300");
            Assert.AreEqual(30, ((JArray)After(r, "tags")).Count);
            Assert.AreEqual(Long, (string)After(r, "displayName"));
            Assert.IsNull(Note(r), "nothing was cut");

            r = Ok("EditAsset", spec + " -maxarray=2 -maxstring=4");
            Assert.AreEqual(3, ((JArray)After(r, "tags")).Count);
            StringAssert.StartsWith("aaaa...[truncated", (string)After(r, "displayName"));
        }

        [Test]
        public void WhatIsWrittenIsNotCut()
        {
            Ok("EditAsset", Tags() + " -apply -maxarray=2 -maxstring=4");
            var item = AssetDatabase.LoadAssetAtPath<ItemDefinition>(Item);
            Assert.AreEqual(30, item.tags.Length);
            Assert.AreEqual("t29", item.tags[29]);
            Assert.AreEqual(Long, item.displayName);
        }

        [TestCase("EditPrefab", "{'Targets': [{'AssetPath': '" + Crate + "', 'Ops': [{'Op': 'Set', 'Path': 'Crate/Mesh', 'Component': 'MeshRenderer',"
            + " 'Properties': {'m_Materials': ['" + Red + "', '" + Red + "', '" + Red + "']}}]}]}", "m_Materials")]
        [TestCase("EditAnimatorController", "{'Targets': [{'AssetPath': '" + Door + "', 'Ops': [{'Op': 'SetState', 'State': 'Opened',"
            + " 'Properties': {'m_Tag': 'abcdefgh'}}]}]}", "m_Tag")]
        [TestCase("EditImporter", "{'Targets': [{'AssetPath': '" + Folder + "/Fence.png', 'Properties': {'m_UserData': 'abcdefgh'}}]}", "m_UserData")]
        [TestCase("EditProjectSettings", "{'Targets': [{'AssetPath': 'ProjectSettings/ProjectSettings.asset', 'Properties': {'companyName': 'abcdefgh'}}]}",
            "companyName")]
        public void EveryRunThatShowsValuesTakesThem(string run, string spec, string property)
        {
            WritePng(Folder + "/Fence.png");
            RunResult r = Ok(run, Spec(spec) + " -maxarray=1 -maxstring=2");
            StringAssert.Contains("truncated", After(r, property).ToString());
            StringAssert.Contains("-maxstring", Note(r));
        }

        [TestCase("DuplicateAsset")]
        [TestCase("ResaveAsset")]
        public void MigrateRunsAcceptThem(string run)
        {
            string args = run == "ResaveAsset" ? "-maxarray=5 -maxstring=5"
                : Spec("{'Copies': [{'From': '" + Red + "', 'To': '" + Folder + "/B.mat'}]}") + " -maxarray=5 -maxstring=5";
            RunResult r = run == "ResaveAsset" ? Ok(run, args, Red) : Ok(run, args);
            Assert.IsNull(Note(r));
        }
    }
}
