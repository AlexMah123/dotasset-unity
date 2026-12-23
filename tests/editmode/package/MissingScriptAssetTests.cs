using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // Objects with a missing script whose reference is empty (m_Script: {fileID: 0}), and .asset files with such
    // sub-objects: rule R2 of AuditMissingReference and RemoveMissingScripts.
    public sealed class MissingScriptAssetTests : RunFixture
    {
        const string Profile = Folder + "/Profile.asset";
        const string Ghost = "d07a55e7d07a55e7d07a55e7d07a55e7";
        const string Lost = "Some.Tests:Some.Name:LostThing";
        const string Empty = "m_Script: {fileID: 0}";

        static string ScriptLine<T>()
        {
            return "m_Script: {fileID: 11500000, guid: " + AssetDatabase.AssetPathToGUID(ScriptPath<T>()) + ", type: 3}";
        }

        // A main object that references Emptied, with the sub-objects Kept, Deleted (a GUID nobody has) and Emptied (no script reference).
        // change edits the text further before Unity sees it.
        static void NewProfile(System.Action change = null)
        {
            var main = ScriptableObject.CreateInstance<RunTestHolder>();
            AssetDatabase.CreateAsset(main, Profile);
            foreach (string name in new[] { "Kept", "Deleted", "Emptied" })
            {
                var sub = ScriptableObject.CreateInstance<RunTestRefHolder>();
                sub.name = name;
                AssetDatabase.AddObjectToAsset(sub, main);
                main.any = sub;
            }
            EditorUtility.SetDirty(main);
            AssetDatabase.SaveAssetIfDirty(main);
            Change("Deleted", "guid: " + ScriptGuid(), "guid: " + Ghost);
            Change("Emptied", "{fileID: 11500000, guid: " + ScriptGuid() + ", type: 3}", "{fileID: 0}");
            if (change != null)
            {
                change();
            }
            Fresh(Profile, Text(Profile));
        }

        // Imports the text as a new file. Unity 2022.3 crashes when it reloads an object in memory that lost its script.
        static void Fresh(string asset, string text)
        {
            AssetDatabase.DeleteAsset(asset);
            File.WriteAllText(Absolute(asset), text);
            AssetDatabase.ImportAsset(asset, ImportAssetOptions.ForceUpdate);
        }

        static string ScriptGuid()
        {
            var probe = ScriptableObject.CreateInstance<RunTestRefHolder>();
            string guid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(MonoScript.FromScriptableObject(probe)));
            Object.DestroyImmediate(probe);
            return guid;
        }

        // Rewrites one object of the profile, on disk only.
        static void Change(string name, string from, string to)
        {
            string[] docs = Text(Profile).Split(new[] { "--- " }, System.StringSplitOptions.None);
            int at = System.Array.FindIndex(docs, d => d.Contains("m_Name: " + name + "\n"));
            StringAssert.Contains(from, docs[at]);
            docs[at] = System.Text.RegularExpressions.Regex.Replace(docs[at].Replace(from, to), "m_EditorClassIdentifier:.*", "m_EditorClassIdentifier: " + Lost);
            File.WriteAllText(Absolute(Profile), string.Join("--- ", docs));
        }

        static JToken[] R2(JObject report, string asset)
        {
            return report["Issues"].Where(i => (string)i["Rule"] == "R2" && (string)i["Asset"] == asset).ToArray();
        }

        [Test]
        public void TheAuditFindsAnObjectWithAnEmptyScriptInAnAsset()
        {
            NewProfile();
            JToken[] found = R2(Report("AuditMissingReference", 3, "", Profile), Profile);
            Assert.AreEqual(2, found.Length, string.Join("\n", found.Select(f => f.ToString())));
            JToken emptied = found.Single(f => f["Guid"] == null);
            StringAssert.Contains("Emptied", (string)emptied["Message"]);
            StringAssert.Contains(Lost, (string)emptied["Message"]);
            Assert.AreEqual(Lost, (string)emptied["Class"]);
        }

        [Test]
        public void TheAuditFindsAComponentWithAnEmptyScriptInAPrefabAndAScene()
        {
            string prefab = Folder + "/Ghost.prefab";
            string scene = Folder + "/Ghosts.unity";
            var go = new GameObject("Ghost", typeof(BoxCollider), typeof(RunTestOld));
            PrefabUtility.SaveAsPrefabAsset(go, prefab);
            Object.DestroyImmediate(go);
            StringAssert.Contains(ScriptLine<RunTestOld>(), Text(prefab));
            Fresh(prefab, Text(prefab).Replace(ScriptLine<RunTestOld>(), Empty));
            Ok("CreateAsset", Spec(@"{'Assets': [{'Kind': 'Scene', 'Path': '" + scene + @"', 'Ops': [
                {'Op': 'AddGameObject', 'Name': 'Good', 'Components': ['RunTestNew']},
                {'Op': 'AddGameObject', 'Name': 'Bad', 'Components': ['RunTestOld']}]}]}"));
            StringAssert.Contains(ScriptLine<RunTestOld>(), Text(scene));
            Fresh(scene, Text(scene).Replace(ScriptLine<RunTestOld>(), Empty));
            JObject report = Report("AuditMissingReference", 3, "", prefab, scene);
            Assert.AreEqual(1, R2(report, prefab).Length, report.ToString());
            Assert.AreEqual(1, R2(report, scene).Length, report.ToString());
            Ok("RemoveMissingScripts", FixSpec(report) + " -apply");
            Report("AuditMissingReference", 0, "", prefab, scene);
        }

        // Unity saves its own editor classes with an empty script reference too, and loads them.
        [Test]
        public void TheAuditLeavesUnitysOwnClassesAlone()
        {
            var main = ScriptableObject.CreateInstance<RunTestRefHolder>();
            AssetDatabase.CreateAsset(main, Profile);
            var own = ScriptableObject.CreateInstance<ScriptableWizard>();
            own.name = "Own";
            own.hideFlags = HideFlags.None;
            AssetDatabase.AddObjectToAsset(own, main);
            AssetDatabase.SaveAssetIfDirty(main);
            AssetDatabase.ImportAsset(Profile, ImportAssetOptions.ForceUpdate);
            StringAssert.Contains(Empty, Text(Profile), "ScriptableWizard is saved in another way now, take another built-in class");
            Report("AuditMissingReference", 0, "", Profile);
        }
    }
}
