using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // Components Unity shows as Missing Script although the file of their script is there. Json.cs stands for such a
    // script: its class is no MonoBehaviour. A GUID nobody has stands for a script that is gone.
    public sealed class UnusableScriptTests : RunFixture
    {
        const string Broken = "Packages/com.alexmah.dotasset/Editor/Core/Json.cs";
        const string Gone = "d07a55e7d07a55e7d07a55e7d07a55e7";
        const string Lamp = Folder + "/Lamp.prefab";
        const string Room = Folder + "/Room.unity";

        static string Guid(string script)
        {
            return AssetDatabase.AssetPathToGUID(script);
        }

        // Imports the text as a new file. Unity 2022.3 crashes when it reloads an object in memory that lost its script.
        static void Swap(string asset, params string[] fromTo)
        {
            string text = Text(asset);
            for (int i = 0; i < fromTo.Length; i += 2)
            {
                StringAssert.Contains(fromTo[i], text);
                text = text.Replace(fromTo[i], fromTo[i + 1]);
            }
            string meta = Text(asset + ".meta");
            AssetDatabase.DeleteAsset(asset);
            File.WriteAllText(Absolute(asset) + ".meta", meta);
            File.WriteAllText(Absolute(asset), text);
            AssetDatabase.ImportAsset(asset, ImportAssetOptions.ForceUpdate);
        }

        // Lamp has a script that is gone, and one that is there without a usable class, as has its child Bulb. Room holds
        // an instance of Lamp with one more of these, and the object Wall with one.
        static void NewLamp(bool gone = true)
        {
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            var go = new GameObject("Lamp", typeof(RunTestNew), typeof(BoxCollider), typeof(RunTestOld));
            var bulb = new GameObject("Bulb", typeof(RunTestOld));
            bulb.transform.SetParent(go.transform);
            PrefabUtility.SaveAsPrefabAsset(go, Lamp);
            Object.DestroyImmediate(go);
            string spec = Path.Combine(Path.GetTempPath(), "DotAssetRunTestRoom.json");
            File.WriteAllText(spec, (@"{'Assets': [{'Kind': 'Scene', 'Path': '" + Room + @"', 'Ops': [
                {'Op': 'AddGameObject', 'Name': 'Wall', 'Components': ['RunTestOld']},
                {'Op': 'AddPrefabInstance', 'Prefab': '" + Lamp + @"', 'Name': 'Lamp'},
                {'Op': 'AddComponent', 'Path': 'Lamp/Bulb', 'Type': 'RunTestOld'}]}]}").Replace('\'', '"'));
            Ok("CreateAsset", "-spec=\"" + spec.Replace('\\', '/') + "\"");
            File.Delete(spec);
            string old = Guid(ScriptPath<RunTestOld>());
            Swap(Lamp, old, Guid(Broken), Guid(ScriptPath<RunTestNew>()), gone ? Gone : Guid(Broken));
            Swap(Room, old, Guid(Broken));
        }

        static string[] Scripts(JObject export, string path)
        {
            return Node(export, path)["Components"].Where(c => (string)c["Type"] == "(Missing Script)")
                .Select(c => (bool)c["Missing"] ? (string)c["Script"] ?? "-" : "not missing").ToArray();
        }

        static JObject Exported(string run, string args, string asset, out string[] warnings)
        {
            RunResult r = Run(run, args, asset);
            Assert.AreEqual(0, r.ExitCode, string.Join("\n", r.Lines.ToArray()));
            warnings = r.Lines.Where(l => l.StartsWith("W ") && l.Contains(Broken)).ToArray();
            return JObject.Parse(File.ReadAllText(r.Outputs.Last()));
        }

        [Test]
        public void APrefabExportNamesTheScriptThatIsStillThere()
        {
            NewLamp();
            string[] warnings;
            JObject export = Exported("PrefabExport", "", Lamp, out warnings);
            CollectionAssert.AreEqual(new[] { "-", Broken }, Scripts(export, "Lamp"));
            CollectionAssert.AreEqual(new[] { Broken }, Scripts(export, "Lamp/Bulb"));
            Assert.AreEqual(1, warnings.Length, "one warning per script");
            StringAssert.Contains("2 components", warnings[0]);
            StringAssert.Contains("MonoBehaviour", warnings[0]);
        }

        [Test]
        public void ASceneExportNamesItInAnInstanceToo()
        {
            NewLamp();
            string[] warnings;
            JObject export = Exported("SceneExport", "-expand", Room, out warnings);
            CollectionAssert.AreEqual(new[] { Broken }, Scripts(export, "Wall"));
            CollectionAssert.AreEqual(new[] { "-", Broken }, Scripts(export, "Lamp"));
            CollectionAssert.AreEqual(new[] { Broken, Broken }, Scripts(export, "Lamp/Bulb"));
            Assert.AreEqual(1, warnings.Length, "one warning per script");
        }

        [Test]
        public void AScriptThatIsGoneIsMissingAsBefore()
        {
            NewLamp();
            Swap(Lamp, Guid(Broken), Gone);
            RunResult r = Run("PrefabExport", "", Lamp);
            Assert.IsFalse(r.Lines.Any(l => l.StartsWith("W ") && l.Contains("script file")), string.Join("\n", r.Lines.ToArray()));
            CollectionAssert.AreEqual(new[] { "-", "-" }, Scripts(JObject.Parse(File.ReadAllText(r.Outputs.Last())), "Lamp"));
        }

        [Test]
        public void EditPrefabAndResaveAssetSayWhatIsWrongWithTheScript()
        {
            NewLamp(false);
            string edit = Spec(@"{'Targets': [{'AssetPath': '" + Lamp + @"', 'Ops': [{'Op': 'AddGameObject', 'Parent': 'Lamp', 'Name': 'Cable'}]}]}");
            foreach (RunResult r in new[] { Run("EditPrefab", edit + " -apply"), Run("ResaveAsset", "", Lamp) })
            {
                Assert.AreEqual(1, r.ExitCode, string.Join("\n", r.Lines.ToArray()));
                StringAssert.Contains(Broken + " is there", r.Error);
                StringAssert.DoesNotContain("RemoveMissingScripts", r.Error);
            }
        }

        [Test]
        public void ANewVariantSaysWhatIsWrongWithTheScriptOfItsBase()
        {
            NewLamp(false);
            RunResult r = Run("CreateAsset", Spec(@"{'Assets': [{'Kind': 'PrefabVariant', 'Path': '" + Folder + @"/Tall.prefab', 'Base': '" + Lamp + "'}]}"));
            Assert.AreEqual(1, r.ExitCode, string.Join("\n", r.Lines.ToArray()));
            StringAssert.Contains(Broken + " is there", r.Error);
        }

        [Test]
        public void EditSceneSaysWhatIsWrongWithTheScript()
        {
            NewLamp(false);
            RunResult r = Run("EditScene", Spec(@"{'Targets': [{'AssetPath': '" + Room + @"', 'Ops': [
                {'Op': 'Set', 'Path': 'Wall', 'Component': 'RunTestOld', 'Properties': {'hp': 4}}]}]}"));
            Assert.AreEqual(1, r.ExitCode, string.Join("\n", r.Lines.ToArray()));
            StringAssert.Contains(Broken + " is there", r.Error);
        }

        [Test]
        public void TheAuditTellsItFromAScriptThatIsGone()
        {
            NewLamp();
            JObject report = Report("AuditMissingReference", 3, "", Lamp, Room);
            JToken[] found = report["Issues"].Where(i => (string)i["Rule"] == "R2").ToArray();
            JToken[] there = found.Where(i => (string)i["Script"] == Broken).ToArray();
            Assert.AreEqual(2, there.Count(i => (string)i["Asset"] == Lamp), report.ToString());
            Assert.AreEqual(2, there.Count(i => (string)i["Asset"] == Room), report.ToString());
            Assert.IsTrue(there.All(i => ((string)i["Message"]).Contains("is there")), report.ToString());
            Assert.AreEqual(1, found.Count(i => (string)i["Guid"] == Gone), report.ToString());
            Assert.AreEqual(Gone, (string)report["MissingScripts"].Single()["Guid"]);
            Assert.IsNull((string)report["FixSpec"], "RemoveMissingScripts would delete the components whose script is there");
        }

        [TestCase("public class Lamp : MonoBehaviour { }", typeof(RunTestOld), null, null)]
        [TestCase("public class Lamp : MonoBehaviour { }", null, "A.cs(1,1): error", "A.cs(1,1): error")]
        [TestCase("public class Lamps : MonoBehaviour { } // class Lamp", null, null, "it has no class Lamp")]
        [TestCase("static class Lamp { }", typeof(System.Math), null, "is no MonoBehaviour")]
        [TestCase("public class Lamp : MonoBehaviour { }", null, null, "Library/DotAsset")]
        public void EachCauseHasItsOwnAdvice(string source, System.Type found, string error, string says)
        {
            string why = UnusableScripts.Why("Assets/Lamp.cs", source, found, typeof(MonoBehaviour), error);
            if (says == null)
            {
                Assert.IsNull(why);
                return;
            }
            StringAssert.StartsWith("the script file Assets/Lamp.cs is there, but ", why);
            StringAssert.Contains(says, why);
        }

        const string LeftOut = "Packages/com.alexmah.dotasset.tests/Runtime/RunTestLeftOut.cs";
        const string Yard = Folder + "/Yard.unity";

        // An assembly without the class: the only kind of script that is there of which Unity deletes the component too, it
        // leaves one whose .cs is there alone.
        static string Assembly
        {
            get { return AssetDatabase.GetAllAssetPaths().First(p => p.EndsWith(".dll")); }
        }

        // Wall has a script whose file is there, Shed one whose class is no component, Barn one from an assembly, Post one
        // that is gone and Gate both kinds. In a scene each is a root, in a prefab they are children of Yard.
        static void NewYard(string asset)
        {
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            bool prefab = asset.EndsWith(".prefab");
            string parent = prefab ? "'Parent': 'Yard', " : string.Empty;
            string ops = "'Ops': [" + string.Join(", ", new[] { "Wall|'RunTestOld'", "Shed|'RunTestField'", "Barn|'RunTestHidden'", "Post|'RunTestNew'", "Gate|'RunTestNew', 'RunTestOld'" }
                .Select(o => "{'Op': 'AddGameObject', " + parent + "'Name': '" + o.Split('|')[0] + "', 'Components': [" + o.Split('|')[1] + "]}").ToArray()) + "]";
            string spec = Path.Combine(Path.GetTempPath(), "DotAssetRunTestYard.json");
            File.WriteAllText(spec, ("{'Assets': [{'Kind': '" + (prefab ? "Prefab', 'Root': 'Yard" : "Scene") + "', 'Path': '" + asset + "', " + ops + "}]}").Replace('\'', '"'));
            Ok("CreateAsset", "-spec=\"" + spec.Replace('\\', '/') + "\"");
            File.Delete(spec);
            Swap(asset, Guid(ScriptPath<RunTestOld>()), Guid(LeftOut), Guid(ScriptPath<RunTestField>()), Guid(Broken), Guid(ScriptPath<RunTestHidden>()), Guid(Assembly), Guid(ScriptPath<RunTestNew>()), Gone);
        }

        static int Uses(string asset, string guid)
        {
            return System.Text.RegularExpressions.Regex.Matches(Text(asset), guid).Count;
        }

        static string[] Said(RunResult r)
        {
            Assert.AreEqual(0, r.ExitCode, string.Join("\n", r.Lines.ToArray()));
            return r.Lines.Where(l => l.StartsWith("W ") && l.Contains("left as they are")).ToArray();
        }

        [Test]
        public void RemoveMissingScriptsLeavesTheIntactOnesOfAScene()
        {
            NewYard(Yard);
            string before = Text(Yard);
            RunResult dry = Run("RemoveMissingScripts", "", Yard);
            Assert.AreEqual(before, Text(Yard));
            RunResult r = Run("RemoveMissingScripts", "-apply", Yard);
            string lines = string.Join("\n", r.Lines.ToArray());
            Assert.AreEqual(2, Uses(Yard, Guid(LeftOut)), "an intact component was deleted\n" + lines);
            Assert.AreEqual(1, Uses(Yard, Guid(Broken)), lines);
            Assert.AreEqual(1, Uses(Yard, Guid(Assembly)), "the component from the assembly was deleted\n" + lines);
            Assert.AreEqual(1, Uses(Yard, Gone), "only the one of Post goes, Gate is left as it is\n" + lines);
            string[] said = Said(r);
            CollectionAssert.AreEqual(said, Said(dry));
            Assert.AreEqual(4, said.Length, lines);
            foreach (string part in new[] { "Wall", "Shed", "Barn", "Gate" })
            {
                Assert.AreEqual(1, said.Count(w => w.Contains(Yard + ": " + part + " ")), lines);
            }
            Assert.AreEqual(2, said.Count(w => w.Contains(LeftOut + " is there")), lines);
            StringAssert.Contains("would remove 1 missing script(s)", string.Join("\n", dry.Lines.ToArray()));
            StringAssert.Contains("removed 1 missing script(s)", lines);
        }

        // Unity saves no prefab that still has one, so none of it can be cleaned.
        [TestCase(false)]
        [TestCase(true)]
        public void RemoveMissingScriptsLeavesAPrefabWithAnIntactOne(bool onlyFromAnAssembly)
        {
            const string prefab = Folder + "/Yard.prefab";
            NewYard(prefab);
            if (onlyFromAnAssembly)
            {
                Swap(prefab, Guid(Broken), Guid(Assembly), Guid(LeftOut), Guid(Assembly));
            }
            string before = Text(prefab);
            RunResult dry = Run("RemoveMissingScripts", "", prefab);
            RunResult r = Run("RemoveMissingScripts", "-apply", prefab);
            string lines = string.Join("\n", r.Lines.ToArray());
            Assert.AreEqual(before, Text(prefab), "the prefab was changed\n" + lines);
            string[] said = Said(r);
            CollectionAssert.AreEqual(said, Said(dry));
            StringAssert.Contains("Yard/Wall ", string.Join("\n", said));
            StringAssert.Contains((onlyFromAnAssembly ? Assembly : LeftOut) + " is there", string.Join("\n", said));
            StringAssert.Contains("would remove 0 missing script(s)", string.Join("\n", dry.Lines.ToArray()));
            StringAssert.Contains("removed 0 missing script(s)", lines);
        }

        // In an open scene the dry run works on a copy, it has to find the same. Undo has nothing to do with what stays.
        [TestCase(false)]
        [TestCase(true)]
        public void TheOpLeavesTheIntactOnesOfAScene(bool open)
        {
            NewYard(Yard);
            var scene = open ? UnityEditor.SceneManagement.EditorSceneManager.OpenScene(Yard, UnityEditor.SceneManagement.OpenSceneMode.Additive)
                : default(UnityEngine.SceneManagement.Scene);
            try
            {
                string spec = Spec(@"{'Targets': [{'AssetPath': '" + Yard + @"', 'Ops': [{'Op': 'RemoveMissingScripts'}]}]}");
                // Unity logs an error for Shed each time it loads a scene, which fails the target before the op counts.
                Swap(Yard, Guid(Broken), Guid(LeftOut));
                if (open)
                {
                    UnityEditor.SceneManagement.EditorSceneManager.CloseScene(scene, true);
                    scene = UnityEditor.SceneManagement.EditorSceneManager.OpenScene(Yard, UnityEditor.SceneManagement.OpenSceneMode.Additive);
                }
                RunResult dry = Run("EditScene", spec);
                RunResult r = Run("EditScene", spec + " -apply");
                string lines = string.Join("\n", dry.Lines.Concat(r.Lines).ToArray());
                Assert.AreEqual(3, Uses(Yard, Guid(LeftOut)), "an intact component was deleted\n" + lines);
                Assert.AreEqual(1, Uses(Yard, Guid(Assembly)), "the component from the assembly was deleted\n" + lines);
                Assert.AreEqual(1, Uses(Yard, Gone), lines);
                CollectionAssert.AreEqual(Said(r), Said(dry), lines);
                Assert.AreEqual(4, Said(r).Length, lines);
                foreach (RunResult one in new[] { dry, r })
                {
                    Assert.IsTrue(one.Lines.Any(l => l.Contains("removed 1 missing script component(s)")), lines);
                }
            }
            finally
            {
                if (scene.IsValid())
                {
                    UnityEditor.SceneManagement.EditorSceneManager.CloseScene(scene, true);
                }
            }
        }

        [Test]
        public void TheOpFailsForAPrefabWithAnIntactOne()
        {
            const string prefab = Folder + "/Yard.prefab";
            NewYard(prefab);
            Swap(prefab, Guid(Broken), Guid(LeftOut));
            string before = Text(prefab);
            string spec = Spec(@"{'Targets': [{'AssetPath': '" + prefab + @"', 'Ops': [{'Op': 'RemoveMissingScripts'}]}]}");
            foreach (RunResult r in new[] { Run("EditPrefab", spec), Run("EditPrefab", spec + " -apply") })
            {
                Assert.AreEqual(1, r.ExitCode, string.Join("\n", r.Lines.ToArray()));
                StringAssert.Contains(LeftOut + " is there", r.Error);
            }
            Assert.AreEqual(before, Text(prefab));
        }

        // An object the op list just made is not in the file. The file still tells that it may have an intact script.
        [Test]
        public void TheOpLeavesADuplicateItCannotLookUp()
        {
            NewYard(Yard);
            Swap(Yard, Guid(Broken), Guid(LeftOut));
            RunResult r = Run("EditScene", Spec(@"{'Targets': [{'AssetPath': '" + Yard + @"', 'Ops': [
                {'Op': 'Duplicate', 'Path': 'Barn', 'Name': 'Barn2'}, {'Op': 'RemoveMissingScripts', 'Path': 'Barn2'}]}]}") + " -apply");
            string lines = string.Join("\n", r.Lines.ToArray());
            Assert.AreEqual(2, Uses(Yard, Guid(Assembly)), "the component of the duplicate was deleted\n" + lines);
            Assert.AreEqual(1, Said(r).Length, lines);
        }

        // RemoveMissingScripts cleans Post and leaves the rest, so the scene is in the fix spec. A prefab like it stays as it
        // is, so it is not.
        [Test]
        public void TheFixSpecHasASceneWithBothKindsButNoPrefab()
        {
            const string prefab = Folder + "/Yard.prefab";
            NewYard(Yard);
            NewYard(prefab);
            JObject report = Report("AuditMissingReference", 3, "", Yard, prefab);
            JObject spec = JObject.Parse(File.ReadAllText(Absolute((string)report["FixSpec"])));
            CollectionAssert.AreEqual(new[] { Yard }, spec["Files"].Select(f => (string)f).ToArray());
        }

        // The reference names an asset, but no script.
        [Test]
        public void AReferenceToSomethingElseIsNoScript()
        {
            NewLamp();
            Swap(Lamp, Guid(Broken), Guid(Red));
            RunResult r = Run("PrefabExport", "", Lamp);
            string lines = string.Join("\n", r.Lines.ToArray());
            CollectionAssert.AreEqual(new[] { "-", "-" }, Scripts(JObject.Parse(File.ReadAllText(r.Outputs.Last())), "Lamp"));
            StringAssert.Contains(Red + ", which is no script", lines);
        }
    }
}
