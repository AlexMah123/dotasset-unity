using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace DotAsset.Tests
{
    // In an open editor Unity stops with a dialog, "Moving file failed", when another program holds a file it saves or
    // moves, and the run hangs until someone answers. The runs take the paths of an open editor here, and Unity must
    // not get to the write: it logs its own error when it does.
    public sealed class HeldWriteTests : RunFixture
    {
        const FileShare KeepsDelete = FileShare.ReadWrite;
        const FileShare SharesAll = FileShare.ReadWrite | FileShare.Delete;
        const string Sub = Folder + "/Sub";
        const string Inner = Sub + "/Inner.mat";
        const string Moved = Folder + "/Moved.mat";

        sealed class Write
        {
            public string Run;
            public Func<HeldWriteTests, string> Args;
            public string Asset;
            public string Held;
            public FileShare Share = KeepsDelete;
        }

        static string Targets(string asset, string body)
        {
            return "{'Targets': [{'AssetPath': '" + asset + "', " + body + "}]}";
        }

        const string AddRoot = "'Ops': [{'Op': 'AddGameObject', 'Name': 'New'}]";

        static readonly Dictionary<string, Write> Writes = new Dictionary<string, Write>
        {
            { "a prefab", new Write { Run = "EditPrefab", Held = Crate, Args = t => t.Spec(Targets(Crate, "'Ops': [{'Op': 'AddGameObject', 'Name': 'New', 'Parent': 'Crate'}]")) } },
            { "an open scene", new Write { Run = "EditScene", Held = Scene, Args = t => t.Spec(Targets(Scene, AddRoot)) } },
            { "a closed scene", new Write { Run = "EditScene", Held = Scene, Args = t => t.Spec(Targets(Scene, AddRoot)) } },
            { "a material", new Write { Run = "EditMaterial", Held = Red, Args = t => t.Spec(Targets(Red, "'RenderQueue': 2450")) } },
            { "a material, the reader shares all", new Write { Run = "EditMaterial", Held = Red, Share = SharesAll, Args = t => t.Spec(Targets(Red, "'RenderQueue': 2450")) } },
            { "an asset", new Write { Run = "EditAsset", Held = Red, Args = t => t.Spec(Targets(Red, "'Properties': {'m_CustomRenderQueue': 2450}")) } },
            { "a resave", new Write { Run = "ResaveAsset", Held = Red, Asset = Red, Args = t => string.Empty } },
            { "a move, the .meta", new Write { Run = "MoveAsset", Held = Red + ".meta", Args = t => "-from=" + Red + " -to=" + Moved } },
            { "a move, a file in the folder", new Write { Run = "MoveAsset", Held = Inner, Args = t => "-from=" + Sub + " -to=" + Folder + "/Other" } },
            { "a move, a .meta in the folder", new Write { Run = "MoveAsset", Held = Inner + ".meta", Args = t => "-from=" + Sub + " -to=" + Folder + "/Other" } },
            { "a move, a file in the folder, the reader shares all", new Write { Run = "MoveAsset", Held = Inner, Share = SharesAll, Args = t => "-from=" + Sub + " -to=" + Folder + "/Other" } },
        };

        static IEnumerable<string> Names
        {
            get { return Writes.Keys; }
        }

        [SetUp]
        public void ActAsTheEditor()
        {
            AssetDatabase.CreateFolder(Folder, "Sub");
            AssetDatabase.CopyAsset(Red, Inner);
            SceneSession.HeadlessInTest = false;
            // Nobody lets go of the file here.
            DotAssetPaths.Tries = 2;
        }

        [TearDown]
        public void Leave()
        {
            DotAssetPaths.Tries = 40;
            SceneSession.HeadlessInTest = null;
            RunJournal.Current = null;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }

        static string Lines(RunResult r)
        {
            return string.Join("\n", r.Lines.ToArray());
        }

        static FileStream Hold(string path, FileShare share)
        {
            AssetDatabase.ReleaseCachedFileHandles();
            return new FileStream(Absolute(path), FileMode.Open, FileAccess.Read, share);
        }

        [Test]
        public void AHeldFileFailsBeforeUnityWrites([ValueSource("Names")] string name)
        {
            Write w = Writes[name];
            if (name == "an open scene")
            {
                EditorSceneManager.OpenScene(Scene, OpenSceneMode.Single);
            }
            string args = w.Args(this) + " -apply";
            string[] assets = w.Asset == null ? new string[0] : new[] { w.Asset };
            byte[] before = File.ReadAllBytes(Absolute(w.Held));
            RunResult r;
            using (Hold(w.Held, w.Share))
            {
                r = Run(w.Run, args, assets);
            }
            Assert.AreEqual(1, r.ExitCode, Lines(r));
            StringAssert.Contains(w.Held + ", another program holds it", Lines(r));
            Assert.IsFalse(Lines(r).Contains("[Unity]"), "Unity tried the write: " + Lines(r));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(Absolute(w.Held)));
            Assert.IsFalse(SceneManager.GetActiveScene().isDirty);

            // Let go, the same run works.
            Ok(w.Run, args, assets);
        }

        // Unity moves and deletes a file next to a reader that shares deletes, the run must not refuse what works.
        [Test]
        public void AReaderThatSharesDeletesStopsNoMoveOrDelete([Values("", ".meta")] string which)
        {
            using (Hold(Red + which, SharesAll))
            {
                Ok("MoveAsset", "-from=" + Red + " -to=" + Moved + " -apply");
            }
            using (Hold(Inner + which, SharesAll))
            {
                Ok("DeleteAsset", "-permanent -apply -scandir=" + Folder, Inner);
            }
        }

        // Unity keeps files open it read as they are on disk, nobody else holds this one.
        [Test]
        public void AFileUnityKeepsOpenItselfIsWritten()
        {
            File.AppendAllText(Absolute(Red), "--- !u!114 &4242\nMonoBehaviour:\n  m_ObjectHideFlags: 0\n  m_GameObject: {fileID: 0}\n  m_Enabled: 1\n"
                + "  m_Script: {fileID: 11500000, guid: 0123456789abcdef0123456789abcdef, type: 3}\n  m_Name: Gone\n");
            AssetDatabase.ImportAsset(Red, ImportAssetOptions.ForceUpdate);
            AssetDatabase.LoadAllAssetsAtPath(Red);
            Assert.Throws<IOException>(() => new FileStream(Absolute(Red), FileMode.Open, FileAccess.Read, FileShare.None).Dispose(), "Unity did not keep the file open");
            Ok("EditMaterial", Spec(Targets(Red, "'RenderQueue': 2450")) + " -apply");
            Assert.AreEqual(2450, AssetDatabase.LoadAssetAtPath<Material>(Red).renderQueue);
        }

        // An own run may call the AssetDatabase without a Keep, the save hook asks then.
        [Test]
        public void AMoveWithoutAKeepIsRefusedByTheHook()
        {
            RunJournal.Current = new RunJournal("OwnRun");
            LogAssert.Expect(LogType.Exception, new System.Text.RegularExpressions.Regex("could not move " + Red + ".meta, another program holds it"));
            string error;
            using (Hold(Red + ".meta", KeepsDelete))
            {
                error = AssetDatabase.MoveAsset(Red, Moved);
            }
            Assert.IsNotEmpty(error);
            Assert.IsTrue(File.Exists(Absolute(Red)));
        }

        [Test]
        public void AFileIsAskedAgainOnlyAfterAChange()
        {
            RunJournal.Current = new RunJournal("OwnRun");
            RunJournal.Keep(Red);
            using (Hold(Red, KeepsDelete))
            {
                Assert.DoesNotThrow(() => RunJournal.Keep(Red));
            }
            File.AppendAllText(Absolute(Red), "\n");
            using (Hold(Red, KeepsDelete))
            {
                Assert.Catch<IOException>(() => RunJournal.Keep(Red));
            }
        }

        // Unity logs that it could not write the .meta and goes on. The run said that it succeeded.
        [Test]
        public void AResaveThatCannotWriteTheMetaFails([Values("", "-metaonly ")] string kind)
        {
            SceneSession.HeadlessInTest = null;
            // A .meta without the importer's settings, the resave fills them in.
            File.WriteAllText(Absolute(Red) + ".meta", "fileFormatVersion: 2\nguid: " + AssetDatabase.AssetPathToGUID(Red) + "\n");
            AssetDatabase.ImportAsset(Red);
            string before = File.ReadAllText(Absolute(Red) + ".meta");
            RunResult r;
            using (Hold(Red + ".meta", KeepsDelete))
            {
                r = Run("ResaveAsset", kind + "-apply", Red);
            }
            Assert.AreEqual(before, File.ReadAllText(Absolute(Red) + ".meta"));
            Assert.AreEqual(1, r.ExitCode, Lines(r));
            CollectionAssert.AreEqual(new[] { Red }, r.FailedTargets, Lines(r));
            Ok("ResaveAsset", kind + "-apply", Red);
            Assert.AreNotEqual(before, File.ReadAllText(Absolute(Red) + ".meta"), "the resave had nothing to write, the case is gone");
        }

        // A headless Unity shows no dialog: it tries the write itself and its error is the reason, as before.
        [Test]
        public void HeadlessUnityStillTriesItself()
        {
            SceneSession.HeadlessInTest = null;
            RunResult r;
            using (Hold(Red, KeepsDelete))
            {
                r = Run("EditMaterial", Spec(Targets(Red, "'RenderQueue': 2450")) + " -apply");
            }
            Assert.AreEqual(1, r.ExitCode, Lines(r));
            StringAssert.Contains("Reason: Unity did not write the file: [Unity]", Lines(r));
        }
    }
}
