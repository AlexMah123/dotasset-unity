using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DotAsset.Tests
{
    // Journals an older version wrote, which UndoRun of this one has to restore byte for byte.
    // tests/frozen/journal/<version>/<case> holds journal/ as the run left it, and the folder Kept before and after the
    // run. These files never change. To add the ones of a new version, run this class on the oldest Unity version and
    // copy Library/DotAssetTests/frozen/journal/<version> beside them.
    // Nothing in them depends on the machine: every asset brings its .meta, no case has a folder that exists after the
    // run (its hash holds file times), and .gitattributes keeps git from changing line endings.
    public sealed class FrozenJournalTests : RunFixture
    {
        const string Kept = Folder + "/Kept";
        const string Box = Kept + "/Box.prefab";
        const string Note = Kept + "/Note.txt";
        const string Listed = Kept + "/Listed.unity";

        EditorBuildSettingsScene[] buildScenes;

        [SetUp]
        public void KeepBuildSettings()
        {
            buildScenes = EditorBuildSettings.scenes;
        }

        [TearDown]
        public void RestoreBuildSettings()
        {
            RunJournal.Current = null;
            EditorBuildSettings.scenes = buildScenes;
        }

        static string FrozenJournals
        {
            get { return Path.Combine(Frozen.Folder, "journal"); }
        }

        static IEnumerable<string> Cases()
        {
            return Directory.GetDirectories(FrozenJournals).SelectMany(Directory.GetDirectories)
                .Select(d => Path.GetFileName(Path.GetDirectoryName(d)) + "/" + Path.GetFileName(d)).OrderBy(c => c, StringComparer.Ordinal);
        }

        [Test]
        public void UndoRunRestoresEveryFrozenJournal()
        {
            string[] cases = Cases().ToArray();
            Assert.GreaterOrEqual(cases.Length, 6, "cases in tests/frozen/journal");
            foreach (string name in cases)
            {
                Restore(Path.Combine(FrozenJournals, name), name);
            }
        }

        // Also shows that a journal of this version restores, so a red test above is about the old one.
        [Test]
        public void UndoRunRestoresTheJournalsOfThisVersion()
        {
            string to = Path.Combine(Frozen.FoundFolder, "journal", DotAssetVersion.Version);
            Make(to, "edit", () =>
            {
                // The run takes away a reference to a deleted asset. The journal notes its GUID in the file broken.
                var root = new GameObject("Box", typeof(BoxCollider), typeof(MeshRenderer));
                string lost = Kept + "/Lost.mat";
                AssetDatabase.CopyAsset(Red, lost);
                root.GetComponent<MeshRenderer>().sharedMaterial = AssetDatabase.LoadAssetAtPath<Material>(lost);
                PrefabUtility.SaveAsPrefabAsset(root, Box);
                Object.DestroyImmediate(root);
                AssetDatabase.DeleteAsset(lost);
            }, () => Ok("EditPrefab", Spec("{'Targets': [{'AssetPath': '" + Box + "', 'Ops': [{'Op': 'Set', 'Path': 'Box', 'Component': 'MeshRenderer', "
                + "'Properties': {'m_Materials': [null]}}]}]}") + " -apply"));
            Make(to, "create", () => { }, () => Ok("CreateAsset", Spec("{'Assets': [{'Kind': 'Material', 'Path': '" + Kept + "/New.mat', 'Properties': {}}]}")));
            Make(to, "delete", () =>
            {
                AssetDatabase.CreateFolder(Kept, "Old");
                AssetDatabase.CopyAsset(Red, Kept + "/Old/Red.mat");
                AssetDatabase.CopyAsset(Red, Kept + "/Single.mat");
            }, () => Ok("DeleteAsset", "-apply", Kept + "/Old", Kept + "/Single.mat"));
            Make(to, "importer", WriteNote, () => Ok("EditImporter", Spec("{'Targets': [{'AssetPath': '" + Note + "', 'Properties': {'m_UserData': 'after'}}]}") + " -apply"));
            Make(to, "build-list", () => { }, () => Ok("CreateAsset", Spec("{'Assets': [{'Kind': 'Scene', 'Path': '" + Listed + "', 'AddToBuild': true}]}")));
            Make(to, "interrupted", WriteNote, () =>
            {
                // A run that died after its write.
                RunJournal.Current = new RunJournal("EditText");
                RunJournal.Keep(Note);
                File.WriteAllText(Absolute(Note), "half");
                RunJournal.Current = null;
            });
            foreach (string made in Directory.GetDirectories(to))
            {
                Restore(made, "this version/" + Path.GetFileName(made));
            }
        }

        static void WriteNote()
        {
            File.WriteAllText(Absolute(Note), "before\r\nthe run\n");
            AssetDatabase.ImportAsset(Note);
        }

        // Runs run on what prepare made, and keeps the journal and both states of the folder.
        static void Make(string to, string name, Action prepare, Action run)
        {
            Empty();
            prepare();
            string at = Path.Combine(to, name);
            Copy(Absolute(Kept), Path.Combine(at, "before"));
            var known = new HashSet<string>(Directory.Exists(RunJournal.Root) ? Directory.GetDirectories(RunJournal.Root) : new string[0]);
            run();
            string journal = Directory.GetDirectories(RunJournal.Root).Single(d => !known.Contains(d));
            Copy(Absolute(Kept), Path.Combine(at, "after"));
            Copy(journal, Path.Combine(at, "journal"));
            // It comes back from the copy, as on another machine.
            Directory.Delete(journal, true);
        }

        static void Restore(string from, string name)
        {
            Empty();
            Copy(Path.Combine(from, "after"), Absolute(Kept));
            AssetDatabase.Refresh();
            if (File.Exists(Absolute(Listed)))
            {
                EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(Listed, true) };
            }

            string journal = Path.Combine(from, "journal");
            string log = Path.Combine(journal, "journal.log");
            string id = (string)JObject.Parse(File.Exists(log) ? File.ReadAllLines(log)[0] : File.ReadAllText(Path.Combine(journal, RunJournal.FileName)))["Id"];
            string dir = DotAssetPaths.Combine(RunJournal.Root, id);
            Copy(journal, dir);
            try
            {
                if (File.Exists(log))
                {
                    CollectionAssert.Contains(RunJournal.RecoverInterrupted(), id, name);
                }
                RunResult dry = Run("UndoRun", "-run=" + id);
                Assert.AreEqual(0, dry.ExitCode, name + "\n" + string.Join("\n", dry.Lines.ToArray()));
                Assert.IsNotEmpty(dry.Plan, name);
                RunResult r = Run("UndoRun", "-run=" + id + " -apply");
                Assert.AreEqual(0, r.ExitCode, name + "\n" + string.Join("\n", r.Lines.ToArray()));
                Same(Path.Combine(from, "before"), Absolute(Kept), name);
                Assert.IsEmpty(EditorBuildSettings.scenes, name + ": the scene list");
            }
            finally
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, true);
                }
            }
        }

        static void Empty()
        {
            AssetDatabase.DeleteAsset(Kept);
            AssetDatabase.CreateFolder(Folder, "Kept");
            EditorBuildSettings.scenes = new EditorBuildSettingsScene[0];
        }

        static string[] Files(string root)
        {
            return !Directory.Exists(root) ? new string[0] : Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                .Select(f => f.Substring(root.Length + 1).Replace('\\', '/')).OrderBy(f => f, StringComparer.Ordinal).ToArray();
        }

        // git keeps no empty folder, so a missing one is an empty one.
        static void Copy(string from, string to)
        {
            foreach (string file in Files(from))
            {
                string path = Path.Combine(to, file);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.Copy(Path.Combine(from, file), path, true);
            }
        }

        static void Same(string expected, string actual, string name)
        {
            CollectionAssert.AreEqual(Files(expected), Files(actual), name + ": the files after the undo");
            foreach (string file in Files(expected))
            {
                CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(expected, file)), File.ReadAllBytes(Path.Combine(actual, file)), name + ": " + file);
            }
        }
    }
}
