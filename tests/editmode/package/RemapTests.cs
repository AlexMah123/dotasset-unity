using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // The patterns RemapScript and RenameSerializeReferenceType rewrite with, on fixture text.
    public sealed class RemapTests
    {
        const string Old = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        const string New = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

        static string Remap(string text, string fromFileId, long newFileId)
        {
            return RemapScriptCommand.Pattern(fromFileId, Old).Replace(text, RemapScriptCommand.Replacement(newFileId, New));
        }

        [Test]
        public void RepointsScriptReferencesOnly()
        {
            string text = "  m_Script: {fileID: 11500000, guid: " + Old + ", type: 3}\n"
                + "  m_Material: {fileID: 11500000, guid: " + Old + ", type: 3}\n"
                + "  m_Script: {fileID: 11500000, guid: " + Old + ", type: 2}\n"
                + "  m_Script: {fileID: 11500001, guid: " + Old + ", type: 3}\n";
            string result = Remap(text, "11500000", 11500000);
            Assert.AreEqual(text.Replace("m_Script: {fileID: 11500000, guid: " + Old + ", type: 3}", "m_Script: {fileID: 11500000, guid: " + New + ", type: 3}"), result);
            Assert.AreNotEqual(text, result);
        }

        [Test]
        public void RepointsAClassInsideADllByItsFileId()
        {
            string text = "  m_Script: {fileID: -765806418, guid: " + Old + ", type: 3}\n  m_Script: {fileID: 11500000, guid: " + Old + ", type: 3}\n";
            string result = Remap(text, "-765806418", 11500000);
            Assert.AreEqual("  m_Script: {fileID: 11500000, guid: " + New + ", type: 3}\n  m_Script: {fileID: 11500000, guid: " + Old + ", type: 3}\n", result);
        }

        [Test]
        public void ManagedEntryMatchesClassAndNamespaceExactly()
        {
            Renames(null, "Game", "Old", 1, "      type: {class: Old, ns: Game, asm: Assembly-CSharp}\n",
                "      type: {class: New, ns: Game, asm: Game.Runtime}\n");
            Keeps(null, "Game", "Old", "      type: {class: OldThing, ns: Game, asm: Assembly-CSharp}\n");
            Keeps(null, "Game", "Old", "      type: {class: Old, ns: Game.Sub, asm: Assembly-CSharp}\n");
            Keeps(null, "Game", "Old", "      type: {class: Old, ns: , asm: Assembly-CSharp}\n");
        }

        [Test]
        public void ManagedEntryKeepsToTheAssemblyWhenOneIsGiven()
        {
            Renames("Game.Runtime", "", "Old", 1, "      type: {class: Old, ns: , asm: Game.Runtime}\n",
                "      type: {class: New, ns: Game, asm: Game.Runtime}\n");
            Keeps("Game.Runtime", "", "Old", "      type: {class: Old, ns: , asm: Assembly-CSharp}\n");
        }

        [Test]
        public void ManagedEntryInsideAStringStays()
        {
            Keeps("Asm", "Game", "Old", "  note: 'type: {class: Old, ns: Game, asm: Asm}'\n");
        }

        // Every fixture is tried with both line endings.
        static void Renames(string asm, string ns, string cls, int entries, string text, string expected)
        {
            foreach (string end in new[] { "\n", "\r\n" })
            {
                int hits;
                Assert.AreEqual(expected.Replace("\n", end),
                    RenameSerializeReferenceTypeCommand.Rewrite(text.Replace("\n", end), asm, ns, cls, "Game.Runtime", "Game", "New", out hits));
                Assert.AreEqual(entries, hits);
            }
        }

        static void Keeps(string asm, string ns, string cls, string text)
        {
            Renames(asm, ns, cls, 0, text, text);
        }

        // One entry of a prefab instance's m_Modifications, as Unity writes it.
        static string Override(string path, string value)
        {
            return "    - target: {fileID: 11, guid: " + Old + ", type: 3}\n      propertyPath: " + path + "\n      value: " + value
                + "\n      objectReference: {fileID: 0}\n";
        }

        [Test]
        public void TheTypePatternMatchesAnOverrideValue()
        {
            const string path = "'managedReferences[245122345528983555]'";
            const string to = "Game.Runtime Game.New";
            Renames("Asm", "Game", "Old", 1, Override(path, "Asm Game.Old"), Override(path, to));
            Renames("Asm", "Game", "Old", 1, Override("managedReferences[7]", "Asm Game.Old"), Override("managedReferences[7]", to));
            Renames("Asm", "Game", "Old", 1, Override(path, "'Asm Game.Old'"), Override(path, "'" + to + "'"));
            Renames("Asm", "Game", "Old", 1, Override(path, "Asm\n        Game.Old"), Override(path, to));
            Renames("Asm", "", "Old", 1, Override(path, "Asm Old"), Override(path, to));
            Renames(null, "Game", "Outer/Inner", 1, Override(path, "Asm Game.Outer/Inner"), Override(path, to));
            // Two entries, the second found right after the first.
            Renames("Asm", "Game", "Old", 2, Override(path, "Asm Game.Old") + Override("m_Name", "Old") + Override(path, "Asm Game.Old"),
                Override(path, to) + Override("m_Name", "Old") + Override(path, to));
        }

        [Test]
        public void AnOverrideOfAnythingElseStays()
        {
            const string path = "'managedReferences[7]'";
            const string value = "Asm Game.Old";
            // Text fields that hold what a type value looks like, one of them inside a managed reference.
            Keeps("Asm", "Game", "Old", Override("note", value));
            Keeps("Asm", "Game", "Old", Override("managedReferences[7].name", value));
            Keeps("Asm", "Game", "Old", Override("'managedReferences[7].names.Array.data[0]'", value));
            Keeps("Asm", "Game", "Old", Override("my.managedReferences[7]", value));
            // The value of the next entry is not this one's.
            Keeps("Asm", "Game", "Old", Override(path, string.Empty) + Override("note", value));
            Keeps("Asm", "Game", "Old", "    - target: {fileID: 11}\n      propertyPath: " + path + "\n    - target: {fileID: 11}\n      value: " + value
                + "\n      objectReference: {fileID: 0}\n");
            // Other types, the name of each contains the old one.
            Keeps("Asm", "Game", "Old", Override(path, "Asm Game.OldBase"));
            Keeps("Asm", "Game", "Old", Override(path, "Asm Game.TheOld"));
            Keeps("Asm", "Game", "Old", Override(path, "Asm Game.Old/Inner"));
            Keeps("Asm", "Game", "Old", Override(path, "Asm Game.Outer/Old"));
            Keeps("Asm", "Game", "Old", Override(path, "Asm My.Game.Old"));
            Keeps("Asm", "Game", "Old", Override(path, "Asm Old"));
            Keeps("Asm", "Game", "Old", Override(path, "Asm.Editor Game.Old"));
            Keeps("Asm", "", "Old", Override(path, value));
        }

        [Test]
        public void TheTypePatternMatchesAGenericArgument()
        {
            const string path = "'managedReferences[7]'";
            foreach (string[] c in new[]
            {
                new[] { "Box`1[[Game.Old, Asm]]", "Box`1[[Game.New, Game.Runtime]]" },
                new[] { "Box`1[[Game.Old[], Asm]]", "Box`1[[Game.New[], Game.Runtime]]" },
                new[] { "Pair`2[[Game.Old, Asm],[Game.Old, Asm]]", "Pair`2[[Game.New, Game.Runtime],[Game.New, Game.Runtime]]" },
                new[] { "Pair`2[[Game.OldBase, Asm],[Game.Old, Asm]]", "Pair`2[[Game.OldBase, Asm],[Game.New, Game.Runtime]]" },
                new[] { "Box`1[[Game.Box`1[[Game.Old, Asm]], Asm]]", "Box`1[[Game.Box`1[[Game.New, Game.Runtime]], Asm]]" },
                new[] { "Box`1[[System.Collections.Generic.List`1[[Game.Old, Asm]], mscorlib]]", "Box`1[[System.Collections.Generic.List`1[[Game.New, Game.Runtime]], mscorlib]]" },
            })
            {
                Renames("Asm", "Game", "Old", 1, "      type: {class: '" + c[0] + "', ns: Game, asm: Asm}\n", "      type: {class: '" + c[1] + "', ns: Game, asm: Asm}\n");
                Renames("Asm", "Game", "Old", 1, Override(path, "'Asm Game." + c[0] + "'"), Override(path, "'Asm Game." + c[1] + "'"));
                // Unity wraps a long value after a comma.
                Renames(null, "Game", "Old", 1, Override(path, "'Asm Game." + c[0].Replace(", ", ",\n        ") + "'"),
                    Override(path, "'Asm Game." + c[1].Replace(", ", ",\n        ") + "'"));
                Keeps("Asm", "Game", "Old", Override("note", "'Asm Game." + c[0] + "'"));
            }
            Renames("Asm", "Game", "Outer/Inner", 1, "      type: {class: 'Box`1[[Game.Outer/Inner, Asm]]', ns: Game, asm: Asm}\n",
                "      type: {class: 'Box`1[[Game.New, Game.Runtime]]', ns: Game, asm: Asm}\n");
            foreach (string other in new[] { "Game.OldBase, Asm", "Game.Old/Inner, Asm", "My.Game.Old, Asm", "Old, Asm", "Game.Old, Asm.Editor", "Game.Old`1[[System.Int32, mscorlib]], Asm" })
            {
                Keeps("Asm", "Game", "Old", "      type: {class: 'Box`1[[" + other + "]]', ns: Game, asm: Asm}\n");
            }
        }

        [Test]
        public void ParsesTypeNames()
        {
            string asm, ns, cls;
            Assert.IsTrue(ManagedTypes.Parse("Game.Runtime My.Game.Outer/Inner", out asm, out ns, out cls));
            Assert.AreEqual(new[] { "Game.Runtime", "My.Game", "Outer/Inner" }, new[] { asm, ns, cls });
            Assert.IsTrue(ManagedTypes.Parse("Plain", out asm, out ns, out cls));
            Assert.AreEqual(new[] { null, "", "Plain" }, new[] { asm, ns, cls });
            Assert.IsFalse(ManagedTypes.Parse("Game Bad,Name", out asm, out ns, out cls));
            Assert.IsFalse(ManagedTypes.Parse("", out asm, out ns, out cls));
        }
    }

    // RemapReference on a material variant and on clips.
    public sealed class RemapReferenceRunTests : RunFixture
    {
        const string Blue = Folder + "/Blue.mat";

        static string RedToBlue()
        {
            AssetDatabase.CopyAsset(Red, Blue);
            return "-from=" + Red + " -to=" + Blue + " -scandir=" + Folder;
        }

        [TestCase("")]
        [TestCase(" -apply")]
        public void AMaterialVariantKeepsItsParentAndTheWarningSaysSo(string apply)
        {
            const string variant = Folder + "/RedVariant.mat";
            var material = new Material(AssetDatabase.LoadAssetAtPath<Material>(Red));
            material.parent = AssetDatabase.LoadAssetAtPath<Material>(Red);
            AssetDatabase.CreateAsset(material, variant);
            RunResult r = Ok("RemapReference", RedToBlue() + apply);
            string lines = string.Join("\n", r.Lines.ToArray());
            string warning = r.Lines.SingleOrDefault(l => l.Contains(variant));
            Assert.IsNotNull(warning, lines);
            StringAssert.Contains(variant + " is a material variant of " + Red, warning);
            StringAssert.Contains("EditMaterial with \"Parent\"", warning);
            StringAssert.DoesNotContain("import settings", lines);
            Assert.AreEqual(Red, AssetDatabase.GetAssetPath(AssetDatabase.LoadAssetAtPath<Material>(variant).parent));
        }

        static void OnlyTheGuidChanges(string path)
        {
            string args = RedToBlue();
            AssetDatabase.ForceReserializeAssets(new[] { path });
            string before = Text(path);
            StringAssert.DoesNotContain("genericBindings: []", before);
            Ok("RemapReference", args + " -apply");
            Assert.AreEqual(before.Replace(AssetDatabase.AssetPathToGUID(Red), AssetDatabase.AssetPathToGUID(Blue)), Text(path));
        }

        [Test]
        public void AClipKeepsItsBindingTable()
        {
            OnlyTheGuidChanges(NewClip());
        }

        // The material sits in an event, no object curve changes.
        [Test]
        public void AClipWithOnlyAnEventToRepointKeepsItsBindingTable()
        {
            const string path = Folder + "/Event.anim";
            var clip = new AnimationClip();
            foreach (string axis in new[] { "x", "y", "z" })
            {
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Body", typeof(Transform), "localEulerAnglesRaw." + axis),
                    AnimationCurve.EaseInOut(0, 0, 1, 90));
            }
            AnimationUtility.SetAnimationEvents(clip, new[]
            {
                new AnimationEvent { time = 0.5f, functionName = "Paint", objectReferenceParameter = AssetDatabase.LoadAssetAtPath<Material>(Red) },
            });
            AssetDatabase.CreateAsset(clip, path);
            OnlyTheGuidChanges(path);
        }
    }
}
