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

        // A scene can only be asked for its components, so what it stores without a GameObject is never listed, also next
        // to a component that did lose its script.
        [Test]
        public void TheAuditListsOnlyComponentsOfAScene()
        {
            string scene = Folder + "/Ghosts.unity";
            Ok("CreateAsset", Spec(@"{'Assets': [{'Kind': 'Scene', 'Path': '" + scene + @"', 'Ops': [
                {'Op': 'AddGameObject', 'Name': 'Bad', 'Components': ['RunTestOld']}]}]}"));
            string text = Text(scene).Replace(ScriptLine<RunTestOld>(), Empty);
            int second = text.IndexOf("--- ", text.IndexOf("--- ") + 4);
            Fresh(scene, text.Insert(second, "--- !u!114 &987654321\nMonoBehaviour:\n  m_ObjectHideFlags: 0\n  m_CorrespondingSourceObject: {fileID: 0}\n"
                + "  m_PrefabInstance: {fileID: 0}\n  m_PrefabAsset: {fileID: 0}\n  m_GameObject: {fileID: 0}\n  m_Enabled: 1\n  m_EditorHideFlags: 0\n  " + Empty
                + "\n  m_Name: Own\n  m_EditorClassIdentifier: UnityEditor.dll::UnityEditor.ScriptableWizard\n"));
            JObject report = Report("AuditMissingReference", 3, "", scene);
            JToken issue = R2(report, scene).Single();
            Assert.AreNotEqual("987654321", (string)issue["LocalId"], report.ToString());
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
            string saved = Text(Profile);
            StringAssert.Contains(Empty, saved, "ScriptableWizard is saved in another way now, take another built-in class");
            Report("AuditMissingReference", 0, "", Profile);
            Ok("RemoveMissingScripts", "-apply", Profile);
            Assert.AreEqual(saved, Text(Profile));
        }

        [Test]
        public void RemoveMissingScriptsCleansAnAssetAndUndoBringsItBack()
        {
            NewProfile();
            byte[] before = File.ReadAllBytes(Absolute(Profile));
            JObject report = Report("AuditMissingReference", 3, "", Profile);
#if UNITY_6000_0_OR_NEWER
            Assert.AreEqual("RemoveMissingScripts", (string)report["FixRun"]);
            RunResult dry = Ok("RemoveMissingScripts", FixSpec(report));
            Assert.IsTrue(Planned(dry, "Path", Profile) && Planned(dry, "Detail", "2 object(s) with a missing script"), string.Join("\n", dry.Lines.ToArray()));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(Absolute(Profile)), "the dry run wrote");
            Ok("RemoveMissingScripts", FixSpec(report) + " -apply");
            string after = Text(Profile);
            StringAssert.DoesNotContain("m_Name: Deleted", after);
            StringAssert.DoesNotContain("m_Name: Emptied", after);
            StringAssert.Contains("m_Name: Kept", after);
            StringAssert.Contains("any: {fileID: 0}", after);
            Report("AuditMissingReference", 0, "", Profile);
            Ok("UndoRun", "-run=last -apply");
            CollectionAssert.AreEqual(before, File.ReadAllBytes(Absolute(Profile)), "the undo did not bring the bytes back");
#else
            Assert.IsNull((string)report["FixRun"], "2022.3 cannot remove them");
            RunResult r = Ok("RemoveMissingScripts", "-apply", Profile);
            StringAssert.Contains("needs Unity 6", string.Join("\n", r.Lines.ToArray()));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(Absolute(Profile)));
#endif
        }

        [Test]
        public void RemoveMissingScriptsLeavesAnAssetWhoseMainObjectLostItsScript()
        {
            NewProfile(() => Change("Profile", "guid: " + AssetDatabase.AssetPathToGUID(ScriptPath<RunTestHolder>()), "guid: " + Ghost));
            byte[] before = File.ReadAllBytes(Absolute(Profile));
            JObject report = Report("AuditMissingReference", 3, "", Profile);
            Assert.AreEqual(3, R2(report, Profile).Length, report.ToString());
            Assert.IsNull((string)report["FixRun"], report.ToString());
            string lines = string.Join("\n", Ok("RemoveMissingScripts", "-apply", Profile).Lines.ToArray());
            StringAssert.Contains("RemapScript", lines);
            StringAssert.Contains("main object", lines);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(Absolute(Profile)));
        }

        // The script is there without a class Unity can use, so the data is not lost yet.
        [Test]
        public void RemoveMissingScriptsLeavesAnAssetWhoseScriptIsStillThere()
        {
            // Unity logs that the class is no component.
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            const string script = "Packages/com.alexmah.dotasset/Editor/Core/Json.cs";
            NewProfile(() => Change("Kept", "guid: " + ScriptGuid(), "guid: " + AssetDatabase.AssetPathToGUID(script)));
            byte[] before = File.ReadAllBytes(Absolute(Profile));
            string lines = string.Join("\n", Ok("RemoveMissingScripts", "-apply", Profile).Lines.ToArray());
            StringAssert.Contains("the script of Kept is still there (" + script + ")", lines);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(Absolute(Profile)));
        }

#if UNITY_6000_0_OR_NEWER
        [Test]
        public void RemoveMissingScriptsFailsAnAssetUnityCouldNotWrite()
        {
            NewProfile();
            byte[] before = File.ReadAllBytes(Absolute(Profile));
            RunResult r;
            using (new FileStream(Absolute(Profile), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                r = Run("RemoveMissingScripts", "-apply", Profile);
            }
            string lines = string.Join("\n", r.Lines.ToArray());
            Assert.AreEqual(1, r.ExitCode, lines);
            CollectionAssert.Contains(r.FailedTargets, Profile, lines);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(Absolute(Profile)), "the asset changed after all");
            // Nothing of the removal may wait in memory for the next save.
            Assert.AreEqual(2, AssetDatabase.GetScriptableObjectsWithMissingScriptCount(Profile), lines);
            Assert.IsFalse(AssetDatabase.LoadAllAssetsAtPath(Profile).Any(o => o != null && EditorUtility.IsDirty(o)), lines);
            Ok("RemoveMissingScripts", "-apply", Profile);
        }
#endif
    }
}
