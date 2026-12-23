using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // The plan of a dry run is what an agent reads before -apply: it has to list every change.
    public sealed class PlanTests : RunFixture
    {
        static string Lines(RunResult r)
        {
            return string.Join("\n", r.Lines.ToArray()) + "\nplan: " + new JArray(r.Plan.ToArray());
        }

        RunResult Dry(string run, string asset, string ops)
        {
            return Ok(run, Spec("{'Targets': [{'AssetPath': '" + asset + "', 'Ops': [" + ops + "]}]}"));
        }

        static string[] OpDetails(RunResult r)
        {
            return r.Plan.Where(p => (string)p["Action"] == "op").Select(p => (string)p["Detail"]).ToArray();
        }

        [TestCase("EditPrefab", Crate, "{'Op': 'AddGameObject', 'Parent': 'Crate', 'Name': 'Lid', 'Components': ['BoxCollider']}", "Crate/Lid")]
        [TestCase("EditPrefab", Crate, "{'Op': 'Delete', 'Path': 'Crate/Mesh'}", "Crate/Mesh")]
        [TestCase("EditPrefab", Crate, "{'Op': 'Rename', 'Path': 'Crate/Mesh', 'NewName': 'Skin'}", "Crate/Skin")]
        [TestCase("EditPrefab", Crate, "{'Op': 'Reparent', 'Path': 'Crate/Mesh', 'Parent': 'Crate'}", "Crate/Mesh")]
        [TestCase("EditPrefab", Crate, "{'Op': 'SetGameObject', 'Path': 'Crate/Mesh', 'Active': false}", "Crate/Mesh")]
        [TestCase("EditPrefab", Crate, "{'Op': 'AddComponent', 'Path': 'Crate/Mesh', 'Type': 'BoxCollider'}", "Crate/Mesh")]
        [TestCase("EditPrefab", Crate, "{'Op': 'RemoveComponent', 'Path': 'Crate', 'Type': 'BoxCollider'}", "BoxCollider from Crate")]
        [TestCase("EditPrefab", Crate, "{'Op': 'RemoveMissingScripts', 'Path': 'Crate/Mesh'}", "Crate/Mesh")]
        [TestCase("EditScene", Scene, "{'Op': 'AddPrefabInstance', 'Prefab': 'Assets/DotAssetRunTest/Crate.prefab', 'Name': 'Spare'}", "Spare")]
        [TestCase("EditScene", Scene, "{'Op': 'RevertOverrides', 'Path': 'Crate'}", "Crate")]
        [TestCase("EditScene", Scene, "{'Op': 'UnpackPrefab', 'Path': 'Crate'}", "Crate")]
        public void ADryRunPlansTheOp(string run, string asset, string op, string named)
        {
            RunResult r = Dry(run, asset, op);
            string[] details = OpDetails(r);
            Assert.AreEqual(1, details.Length, Lines(r));
            StringAssert.Contains(named, details[0], Lines(r));
            Assert.AreEqual(asset, (string)r.Plan.First(p => (string)p["Action"] == "op")["Path"], Lines(r));
        }

        [Test]
        public void OpsAndValuesArePlannedInTheOrderTheyRun()
        {
            RunResult r = Dry("EditPrefab", Crate, @"{'Op': 'AddComponent', 'Path': 'Crate/Mesh', 'Type': 'Rigidbody', 'Properties': {'m_Mass': 3}},
                {'Op': 'Set', 'Path': 'Crate', 'Component': 'Rigidbody', 'Properties': {'m_Mass': 7}},
                {'Op': 'Delete', 'Path': 'Crate/Mesh'}");
            string[] kinds = r.Plan.Select(p => (string)p["Action"] ?? (string)p["Property"]).ToArray();
            Assert.AreEqual(new[] { "op", "m_Mass", "m_Mass", "op" }, kinds, Lines(r));
            // Four changes in one prefab, not two files.
            Assert.AreEqual(4, (int)r.PlanTotals["Changes"], Lines(r));
            Assert.AreEqual(0, (int)r.PlanTotals["Files"], Lines(r));
        }

        [Test]
        public void EditMaterialPlansItsValues()
        {
            // Unlit/Color, because URP Lit overwrites its hidden _Color with _BaseColor whenever Unity validates the material.
            string tint = Folder + "/Tint.mat";
            Ok("CreateAsset", Spec(@"{'Assets': [{'Kind': 'Material', 'Path': '" + tint + @"', 'Shader': 'Unlit/Color', 'Properties': {'_Color': [1, 0, 0, 1]}}]}"));
            string spec = Spec(@"{'Targets': [{'AssetPath': '" + tint + @"', 'Properties': {'_Color': [0, 1, 0, 1]},
                'RenderQueue': 2450, 'EnableKeywords': ['_DOTASSET_TEST']}]}");
            RunResult r = Ok("EditMaterial", spec);
            Assert.AreEqual("write", (string)r.Plan.First()["Action"], Lines(r));
            JObject color = r.Plan.FirstOrDefault(p => (string)p["Property"] == "_Color");
            Assert.IsNotNull(color, Lines(r));
            Assert.AreEqual(tint, (string)color["Target"], Lines(r));
            Assert.AreEqual("Tint", (string)color["Object"], Lines(r));
            Assert.AreEqual(new[] { 1.0, 0.0, 0.0, 1.0 }, color["Before"].Select(v => (double)v).ToArray(), Lines(r));
            Assert.AreEqual(new[] { 0.0, 1.0, 0.0, 1.0 }, color["After"].Select(v => (double)v).ToArray(), Lines(r));
            Assert.AreEqual(2450, (int)r.Plan.First(p => (string)p["Property"] == "RenderQueue")["After"], Lines(r));
            Assert.IsTrue(Planned(r, "Property", "Keywords"), Lines(r));

            Ok("EditMaterial", spec + " -apply");
            RunResult again = Ok("EditMaterial", spec);
            Assert.IsEmpty(again.Plan, "nothing differs\n" + Lines(again));
        }

        // Every kind of change EditAnimationClip makes is named: added, removed and replaced curves, events, settings.
        [Test]
        public void EditAnimationClipPlansEveryKindOfChange()
        {
            string wave = NewClip();
            RunResult r = Ok("EditAnimationClip", Spec(@"{'Targets': [{'AssetPath': '" + wave + @"', 'FrameRate': 24, 'Settings': {'LoopTime': false}, 'Ops': [
                {'Op': 'RemoveCurve', 'Path': 'Body/Arm', 'Type': 'Transform', 'Property': 'm_LocalPosition.x'},
                {'Op': 'SetCurve', 'Path': 'Body', 'Type': 'Transform', 'Property': 'm_LocalScale.y', 'Keys': [{'Time': 0, 'Value': 1}]},
                {'Op': 'SetObjectCurve', 'Path': 'Body', 'Type': 'MeshRenderer', 'Property': 'm_Materials.Array.data[0]', 'Keys': [{'Time': 0, 'Value': null}]},
                {'Op': 'RemoveEvent', 'Time': 0.25, 'Function': 'Step'}]}]}"));
            string[] planned = r.Plan.Select(p => (string)p["Property"]).ToArray();
            foreach (string property in new[]
            {
                "FrameRate", "Settings.LoopTime", "Curves[Body/Arm|Transform|m_LocalPosition.x]", "Curves[Body|Transform|m_LocalScale.y]",
                "ObjectCurves[Body|MeshRenderer|m_Materials.Array.data[0]]", "Events",
            })
            {
                CollectionAssert.Contains(planned, property, Lines(r));
            }
        }

        [Test]
        public void DuplicateAssetPlansAChain()
        {
            string b = Folder + "/B.mat";
            string c = Folder + "/C.mat";
            string spec = Spec("{'Copies': [{'From': '" + Red + "', 'To': '" + b + "'}, {'From': '" + b + "', 'To': '" + c + "'}]}");
            RunResult r = Ok("DuplicateAsset", spec);
            Assert.AreEqual(2, r.Plan.Count, Lines(r));
            Ok("DuplicateAsset", spec + " -apply");
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<Material>(c));
        }

        [Test]
        public void DuplicateAssetRefusesASharedDestination()
        {
            string b = Folder + "/B.mat";
            string spec = Spec("{'Copies': [{'From': '" + Red + "', 'To': '" + b + "'}, {'From': '" + Red + "', 'To': '" + b + "'}]}");
            RunResult dry = Run("DuplicateAsset", spec);
            Assert.AreEqual(1, dry.ExitCode, Lines(dry));
            Assert.AreEqual(1, dry.Plan.Count, Lines(dry));
            Assert.AreEqual(1, Run("DuplicateAsset", spec + " -apply").ExitCode);
        }

        // A folder copy brings its files along, a later copy may take one of them and may not take its place.
        [Test]
        public void DuplicateAssetPlansWhatAFolderCopyBrings()
        {
            string sub = Folder + "/Sub";
            AssetDatabase.CreateFolder(Folder, "Sub");
            AssetDatabase.CopyAsset(Red, sub + "/Held.mat");
            string copy = "{'Copies': [{'From': '" + sub + "', 'To': '" + Folder + "/Copy'}, ";
            Ok("DuplicateAsset", Spec(copy + "{'From': '" + Folder + "/Copy/Held.mat', 'To': '" + Folder + "/Out.mat'}]}"));
            RunResult r = Run("DuplicateAsset", Spec(copy + "{'From': '" + Red + "', 'To': '" + Folder + "/Copy/Held.mat'}]}"));
            Assert.AreEqual(1, r.ExitCode, Lines(r));
        }

        // The guard for the class: whatever -apply changes, the dry run named.
        static readonly string[] Guarded =
        {
            "EditAnimationClip", "EditAnimatorController", "EditAsset", "EditImporter", "EditMaterial", "EditPrefab", "EditProjectSettings", "EditScene",
            "DeleteAsset", "DuplicateAsset", "MoveAsset", "RebindAnimation", "RemapReference", "RemapScript", "RemoveMissingScripts",
            "RenameField", "RenameSerializeReferenceType", "RenameShaderProperty", "ResaveAsset", "UndoRun",
        };

        [Test]
        public void EveryEditAndMigrateRunIsGuarded()
        {
            var runs = CommandRegistry.All.Values
                .Where(c => c.GetType().Assembly == typeof(DotAssetCommand).Assembly)
                .Select(c => c.GetType().Name.Substring(0, c.GetType().Name.Length - "Command".Length))
                .Where(n => Groups.Resolve(n) == CommandGroup.Edit || Groups.Resolve(n) == CommandGroup.Migrate);
            CollectionAssert.AreEquivalent(Guarded, runs.ToArray());
        }

        string Targets(string asset, string rest)
        {
            return Spec("{'Targets': [{'AssetPath': '" + asset + "', " + rest + "}]}");
        }

        // The arguments of a run that changes something, after setting up what it needs.
        string Fixture(string run, List<string> assets)
        {
            string blue = Folder + "/Blue.mat";
            switch (run)
            {
                case "EditAnimationClip":
                    return Targets(NewClip(), "'Ops': [{'Op': 'RemoveEvent', 'Time': 0.25, 'Function': 'Step'}]");
                case "EditAnimatorController":
                    return Targets(Door, "'Ops': [{'Op': 'AddState', 'Path': 'Ajar'}]");
                case "EditAsset":
                    return Targets(Red, "'Properties': {'m_CustomRenderQueue': 2460}");
                case "EditImporter":
                    WritePng(Folder + "/Rock.png");
                    return Targets(Folder + "/Rock.png", "'Texture': {'TextureType': 'NormalMap'}");
                case "EditProjectSettings":
                    return Targets("ProjectSettings/DynamicsManager.asset", "'Properties': {'m_Gravity': [0, -20, 0]}");
                case "EditMaterial":
                    return Targets(Red, "'EnableInstancing': true");
                case "EditPrefab":
                    return Targets(Crate, "'Ops': [{'Op': 'RemoveComponent', 'Path': 'Crate', 'Type': 'BoxCollider'}]");
                case "EditScene":
                    return Targets(Scene, "'Ops': [{'Op': 'Delete', 'Path': 'Crate'}]");
                case "DeleteAsset":
                    AssetDatabase.CopyAsset(Red, blue);
                    assets.Add(blue);
                    return "-scandir=" + Folder + " -permanent";
                case "DuplicateAsset":
                    return "-from=" + Red + " -to=" + blue;
                case "MoveAsset":
                    return "-from=" + Red + " -to=" + blue;
                case "RebindAnimation":
                    NewClip();
                    return "-from=Body/Arm -to=Body/ArmL -scandir=" + Folder;
                case "RemapReference":
                    AssetDatabase.CopyAsset(Red, blue);
                    return "-from=" + Red + " -to=" + blue + " -scandir=" + Folder;
                case "RemapScript":
                    Scripted<RunTestOld>("Unit");
                    return "-from=" + ScriptPath<RunTestOld>() + " -to=" + ScriptPath<RunTestNew>() + " -scandir=" + Folder;
                case "RemoveMissingScripts":
                    string ghost = Scripted<RunTestOld>("Ghost");
                    Rewrite(ghost, AssetDatabase.AssetPathToGUID(ScriptPath<RunTestOld>()), "d07a55e7d07a55e7d07a55e7d07a55e7");
                    assets.Add(ghost);
                    return "";
                case "RenameField":
                    Rewrite(Scripted<RunTestField>("Field"), "  health: ", "  hp: ");
                    return "-script=" + ScriptPath<RunTestField>() + " -from=hp -to=health -scandir=" + Folder;
                case "RenameSerializeReferenceType":
                    var holder = ScriptableObject.CreateInstance<RunTestRefHolder>();
                    holder.item = new RunTestRefItem { x = 7 };
                    AssetDatabase.CreateAsset(holder, Folder + "/Ref.asset");
                    Rewrite(Folder + "/Ref.asset", "class: RunTestRefItem", "class: RunTestRefGone");
                    return "-from=\"DotAsset.Tests DotAsset.Tests.RunTestRefGone\" -to=DotAsset.Tests.RunTestRefItem -scandir=" + Folder;
                case "RenameShaderProperty":
                    Ok("CreateAsset", Spec("{'Assets': [{'Kind': 'Material', 'Path': '" + blue + "', 'Properties': {'_Color': [1, 0, 0, 1]}}]}"));
                    assets.Add(blue);
                    return "-from=_Color -to=_DotAssetTint";
                case "ResaveAsset":
                    // A key Unity does not know, a resave drops it.
                    Rewrite(Crate, "  m_Name: Crate\n", "  m_Name: Crate\n  m_DotAssetGone: 1\n");
                    assets.Add(Crate);
                    return "";
                case "UndoRun":
                    RunResult made = Ok("DuplicateAsset", "-from=" + Red + " -to=" + blue + " -apply");
                    string journal = made.Outputs.Select(o => o.Replace('\\', '/')).First(o => o.EndsWith("/journal.json"));
                    return "-run=" + Path.GetFileName(Path.GetDirectoryName(journal));
                default:
                    throw new ArgumentException(run);
            }
        }

        static string Scripted<T>(string name) where T : Component
        {
            string path = Folder + "/" + name + ".prefab";
            var go = new GameObject(name);
            go.AddComponent<T>();
            PrefabUtility.SaveAsPrefabAsset(go, path);
            UnityEngine.Object.DestroyImmediate(go);
            return path;
        }

        // Every file of the fixture folder and of ProjectSettings/ by asset path, a .meta on its own.
        static Dictionary<string, string> Snapshot()
        {
            return new[] { Folder, "ProjectSettings" }.SelectMany(top => Directory.GetFiles(Absolute(top), "*", SearchOption.AllDirectories)
                .Select(f => new { File = f, Name = top + f.Substring(Absolute(top).Length).Replace('\\', '/') }))
                .ToDictionary(f => f.Name, f => Convert.ToBase64String(File.ReadAllBytes(f.File)));
        }

        static bool Names(JObject entry, string file)
        {
            foreach (string key in new[] { "Target", "Path", "Detail" })
            {
                string named = (string)entry[key];
                if (named == null)
                {
                    continue;
                }
                int label = named.IndexOf(" :: ", StringComparison.Ordinal);
                if (label >= 0)
                {
                    named = named.Substring(0, label);
                }
                if (file == named || file.StartsWith(named + "/", StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        [TestCaseSource("Guarded")]
        public void WhatApplyChangesTheDryRunNamed(string run)
        {
            var assets = new List<string>();
            string args = Fixture(run, assets);
            RunResult dry = Ok(run, args, assets.ToArray());
            Dictionary<string, string> before = Snapshot();
            RunResult apply = Ok(run, args + " -apply", assets.ToArray());
            Dictionary<string, string> after = Snapshot();
            if (run == "EditProjectSettings")
            {
                // The fixture folder is deleted after the test, the settings are the project's.
                string journal = apply.Outputs.Select(o => o.Replace('\\', '/')).First(o => o.EndsWith("/journal.json"));
                Ok("UndoRun", "-run=" + Path.GetFileName(Path.GetDirectoryName(journal)) + " -apply");
            }
            string[] changed = before.Keys.Union(after.Keys)
                .Where(f => !before.ContainsKey(f) || !after.ContainsKey(f) || before[f] != after[f])
                .Select(f => f.EndsWith(".meta") ? f.Substring(0, f.Length - 5) : f)
                .Distinct().ToArray();
            Assert.IsNotEmpty(changed, "the fixture changes nothing\n" + Lines(apply));
            foreach (string file in changed)
            {
                Assert.IsTrue(dry.Plan.Any(p => Names(p, file)), "the plan does not name " + file + "\n" + Lines(dry));
            }
        }
    }
}
