using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;

namespace DotAsset.Tests
{
    // The links in UXML and USS files: MoveAsset refuses to break one, UndoRun imports again the files that lost one.
    public sealed class TextLinksTests : RunFixture
    {
        const string Ui = Folder + "/Ui";
        const string Icon = Ui + "/Icon.png";
        const string Sheet = Ui + "/Base.uss";
        const string Page = Ui + "/Page.uxml";
        const string Moved = Folder + "/New/Icons/Icon.png";

        static string Lines(RunResult r)
        {
            return r.RunName + " exit " + r.ExitCode + "\n" + string.Join("\n", r.Lines.ToArray());
        }

        static void Write(string path, string text)
        {
            File.WriteAllText(Absolute(path), text);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        }

        static string Rule(string link)
        {
            return ".a {\n  background-image: " + link + ";\n}\n";
        }

        static string Uxml(string body)
        {
            return "<ui:UXML xmlns:ui=\"UnityEngine.UIElements\">\n" + body + "\n</ui:UXML>\n";
        }

        static void NewIcon()
        {
            AssetDatabase.CreateFolder(Folder, "Ui");
            WritePng(Icon);
        }

        static bool Uses(string user, string target)
        {
            return AssetDatabase.GetDependencies(user, false).Contains(target);
        }

        static string Move(string from, string to)
        {
            return "{'From': '" + from + "', 'To': '" + to + "'}";
        }

        string Moves(params string[] moves)
        {
            return Spec("{'Moves': [" + string.Join(", ", moves) + "]}");
        }

        // The run fails for a link, dry and not, and leaves everything as it is.
        void Refused(string args, string from, params string[] reasons)
        {
            foreach (string apply in new[] { string.Empty, " -apply", " -apply -atomic=false" })
            {
                RunResult r = Run("MoveAsset", args + apply);
                string lines = Lines(r);
                Assert.AreEqual(1, r.ExitCode, lines);
                foreach (string reason in reasons)
                {
                    StringAssert.Contains(reason, lines);
                }
                Assert.IsTrue(File.Exists(Absolute(from)), "moved\n" + lines);
                Assert.IsFalse(AssetDatabase.IsValidFolder(Folder + "/New"), "a folder was made\n" + lines);
                StringAssert.DoesNotContain("creat", lines);
            }
        }

        static void MovesFine(string args)
        {
            StringAssert.DoesNotContain("by path", Lines(Ok("MoveAsset", args)));
            StringAssert.DoesNotContain(" W ", Lines(Ok("MoveAsset", args + " -apply")));
        }

        [TestCase("uss", "url(\"/" + Icon + "\")", false)]
        [TestCase("uss", "url('Icon.png')", true)]
        [TestCase("tss", "url(Icon.png)", true)]
        [TestCase("uss", "url(\"project://database/" + Icon + "\")", false)]
        [TestCase("uxml", "<ui:VisualElement style=\"background-image: url(&quot;/" + Icon + "&quot;);\" />", false)]
        public void AMoveThatBreaksALinkIsRefused(string extension, string link, bool relative)
        {
            NewIcon();
            string user = Ui + "/User." + extension;
            Write(user, extension == "uxml" ? Uxml(link) : Rule(link));
            Assert.IsTrue(Uses(user, Icon), "the link does not work before the move");
            Refused("-from=" + Icon + " -to=" + Moved, Icon, user + " links to it by path, line 2. MoveAsset cannot rewrite UXML and USS yet: change the link by hand"
                + (relative ? ", or move both" : string.Empty));
            Assert.IsTrue(Uses(user, Icon));
        }

        [Test]
        public void AFolderWithALinkedFileIsRefused()
        {
            NewIcon();
            Write(Folder + "/Outside.uss", Rule("url(\"Ui/Icon.png\")") + Rule("url(\"/" + Icon + "\")"));
            Refused("-from=" + Ui + " -to=" + Folder + "/New/Ui", Icon, Folder + "/Outside.uss links to " + Icon + " by path, line 2 (and 1 more)");
        }

        [Test]
        public void ASheetWithARelativeLinkIsRefusedAndRenames()
        {
            NewIcon();
            Write(Sheet, Rule("url(\"Icon.png\")"));
            Refused("-from=" + Sheet + " -to=" + Folder + "/New/Base.uss", Sheet, "its relative link to " + Icon + " would break, line 2");
            MovesFine("-from=" + Sheet + " -to=" + Ui + "/Renamed.uss");
            Assert.IsTrue(Uses(Ui + "/Renamed.uss", Icon));
        }

        [Test]
        public void ASheetWithAFullPathMoves()
        {
            NewIcon();
            Write(Sheet, Rule("url(\"/" + Icon + "\")"));
            string to = Folder + "/New/Base.uss";
            MovesFine("-from=" + Sheet + " -to=" + to);
            AssetDatabase.ImportAsset(to, ImportAssetOptions.ForceUpdate);
            Assert.IsTrue(Uses(to, Icon));
        }

        // Unity goes by the GUID when the link has fileID and type too, wherever the file is and whatever its name.
        [TestCase(true, false, "/New/Icons/Icon.png")]
        [TestCase(true, false, "/Ui/Other.png")]
        [TestCase(false, false, "/New/Icons/Icon.png")]
        [TestCase(false, false, "/Ui/Other.png")]
        [TestCase(true, true, "/New/Icons/Other.png")]
        [TestCase(false, true, "/New/Icons/Other.png")]
        public void ALinkWithTheGuidFollowsTheMove(bool full, bool sprite, string to)
        {
            NewIcon();
            to = Folder + to;
            if (sprite)
            {
                var importer = (TextureImporter)AssetImporter.GetAtPath(Icon);
                importer.textureType = TextureImporterType.Sprite;
                importer.spriteImportMode = SpriteImportMode.Single;
                importer.SaveAndReimport();
            }
            UnityEngine.Object icon = sprite ? AssetDatabase.LoadAssetAtPath<UnityEngine.Sprite>(Icon) : AssetDatabase.LoadMainAssetAtPath(Icon);
            string guid;
            long id;
            Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(icon, out guid, out id));
            string link = (full ? "project://database/" + Icon : "Icon.png") + "?fileID=" + id + "&guid=" + guid + "&type=3#Icon";
            Write(Sheet, Rule("url(\"" + link + "\")"));
            Write(Page, Uxml("<ui:VisualElement style=\"background-image: url(&quot;" + link.Replace("&", "&amp;") + "&quot;);\" />"));
            MovesFine("-from=" + Icon + " -to=" + to);
            foreach (string user in new[] { Sheet, Page })
            {
                Assert.IsTrue(Uses(user, to), user + " after the move");
                AssetDatabase.ImportAsset(user, ImportAssetOptions.ForceUpdate);
                Assert.IsTrue(Uses(user, to), user + " imported again");
                // The object Unity stored, not only the dependency.
                var stored = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath(user).First(o => o is UnityEngine.UIElements.StyleSheet));
                Assert.AreEqual(to, AssetDatabase.GetAssetPath(stored.FindProperty("assets").GetArrayElementAtIndex(0).objectReferenceValue), user);
            }
        }

        [Test]
        public void AFolderThatHoldsItsLinksMoves()
        {
            AssetDatabase.CreateFolder(Folder, "Ui");
            AssetDatabase.CreateFolder(Ui, "Icons");
            WritePng(Ui + "/Icons/Icon.png");
            Write(Ui + "/Vars.uss", Rule("url(\"Icons/Icon.png\")"));
            Write(Sheet, "@import \"Vars.uss\";\n" + Rule("url('./Icons/Icon.png')"));
            Write(Ui + "/Part.uxml", Uxml(string.Empty));
            Write(Page, Uxml("<ui:Style src=\"Base.uss\" />\n<ui:Template name=\"Part\" src=\"../Ui/Part.uxml\" />".Replace("../Ui/", string.Empty)
                + "\n<ui:VisualElement style=\"background-image: url(&apos;Icons/Icon.png&apos;);\" />"));
            string to = Folder + "/New/Screens";
            MovesFine("-from=" + Ui + " -to=" + to);
            foreach (string file in new[] { "Vars.uss", "Base.uss", "Page.uxml" })
            {
                Assert.IsTrue(Uses(to + "/" + file, to + "/Icons/Icon.png"), file);
            }
            Assert.IsTrue(Uses(to + "/Page.uxml", to + "/Base.uss"));
            Assert.IsTrue(Uses(to + "/Page.uxml", to + "/Part.uxml"));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ASheetAndItsIconMoveInTwoPairs(bool iconFirst)
        {
            NewIcon();
            Write(Sheet, Rule("url(\"Icon.png\")"));
            string icon = Move(Icon, Folder + "/New/Icon.png"), sheet = Move(Sheet, Folder + "/New/Base.uss");
            MovesFine(iconFirst ? Moves(icon, sheet) : Moves(sheet, icon));
            Assert.IsTrue(Uses(Folder + "/New/Base.uss", Folder + "/New/Icon.png"));
        }

        [Test]
        public void TwoPairsThatPartTheLinkAreRefused()
        {
            NewIcon();
            Write(Sheet, Rule("url(\"Icon.png\")"));
            Refused(Moves(Move(Icon, Moved), Move(Sheet, Folder + "/New/Base.uss")), Icon,
                Sheet + " links to it by path, line 2", "its relative link to " + Icon + " would break, line 2");
        }

        [Test]
        public void AChainThatEndsWhereItBeganMoves()
        {
            NewIcon();
            Write(Sheet, Rule("url(\"Icon.png\")"));
            MovesFine(Moves(Move(Icon, Moved), Move(Moved, Icon)));
            Assert.IsTrue(Uses(Sheet, Icon));
        }

        // With -atomic=false the partner's failure takes the other half of the pair along, or a warning says what broke.
        [TestCase(true)]
        [TestCase(false)]
        public void APartnerThatFailsIsNotCountedOn(bool failsFirst)
        {
            NewIcon();
            Write(Sheet, Rule("url(\"Icon.png\")"));
            AssetDatabase.CreateFolder(Folder, "Taken");
            WritePng(Folder + "/Taken/Icon.png");
            string icon = Move(Icon, Folder + "/Taken/Icon.png"), sheet = Move(Sheet, Folder + "/Taken/Base.uss");
            RunResult r = Run("MoveAsset", (failsFirst ? Moves(icon, sheet) : Moves(sheet, icon)) + " -apply -atomic=false");
            string lines = Lines(r);
            Assert.AreEqual(1, r.ExitCode, lines);
            Assert.AreEqual(failsFirst, File.Exists(Absolute(Sheet)), lines);
            StringAssert.Contains(failsFirst ? "its relative link to " + Icon + " would break" : Folder + "/Taken/Base.uss lost its link to " + Icon + ", line 2", lines);
        }

        [TestCase("uss", ".a { color: red; }")]
        [TestCase("uss", "/* url(\"Icon.png\") */ .a { color: red; }")]
        [TestCase("uxml", "<!-- <ui:Style src=\"Icon.png\" /> -->")]
        [TestCase("uxml", "<ui:Label text=\"/" + Icon + "\" />")]
        [TestCase("uss", ".a { background-image: url(\"Gone/Icon.png\"); }")]
        [TestCase("uss", ".a { background-image: resource(\"Icon.png\"); }")]
        [TestCase("uss", ".a { background-image: url(\"http://example.com/" + Icon + "\"); }")]
        [TestCase("uss", ".a { background-image: url(\"data:image/png;base64,Icon.png\"); }")]
        [TestCase("tss", "@import url(\"unity-theme://default\");")]
        public void AFileNoLinkNamesMoves(string extension, string text)
        {
            NewIcon();
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            Write(Ui + "/User." + extension, extension == "uxml" ? Uxml(text) : text);
            MovesFine("-from=" + Icon + " -to=" + Moved);
            MovesFine("-from=" + Ui + "/User." + extension + " -to=" + Folder + "/New/User." + extension);
        }

        static string Journal(RunResult r)
        {
            return r.Outputs.Last(o => o.EndsWith("journal.json"));
        }

        [TestCase("Icon.png")]
        [TestCase("/" + Icon)]
        public void UndoReimportsUsers(string link)
        {
            NewIcon();
            Write(Sheet, Rule("url(\"" + link + "\")"));
            Write(Page, Uxml("<ui:VisualElement style=\"background-image: url(&quot;" + link + "&quot;);\" />"));
            string other = Ui + "/Other.uss";
            Write(other, Rule("none"));
            var users = new[] { Sheet, Page };
            byte[][] before = users.Select(u => File.ReadAllBytes(Absolute(u))).ToArray();
            // The move MoveAsset made before it checked links, its journal can still be undone.
            string moved = Folder + "/Icon.png";
            var journal = new RunJournal("MoveAsset");
            RunJournal.Current = journal;
            try
            {
                RunJournal.Keep(Icon);
                RunJournal.Keep(moved);
                Assert.IsEmpty(AssetDatabase.MoveAsset(Icon, moved));
            }
            finally
            {
                RunJournal.Current = null;
            }
            journal.Close();
            AssetDatabase.Refresh();
            foreach (string user in users)
            {
                Assert.IsFalse(Uses(user, Icon), user);
            }

            RunResult undo = Ok("UndoRun", "-apply -run=" + journal.Id);

            string lines = Lines(undo);
            foreach (string user in users)
            {
                Assert.IsTrue(Uses(user, Icon), user + " is still without the icon\n" + lines);
            }
            StringAssert.DoesNotContain(other, lines);
            CollectionAssert.AreEqual(before, users.Select(u => File.ReadAllBytes(Absolute(u))).ToArray());
            CollectionAssert.AreEquivalent(new[] { Icon, moved }, RunJournal.EntriesOf(RunJournal.Load(Journal(undo))).Select(e => e.Path).ToArray());
        }

        [Test]
        public void ARollbackReimportsUsers()
        {
            NewIcon();
            Write(Sheet, Rule("url(\"Icon.png\")"));
            RunResult r = Run("MoveAsset", Moves(Move(Icon, Moved), Move(Moved, Icon), Move(Folder + "/Gone.png", Folder + "/Any.png")) + " -apply");
            Assert.AreEqual(1, r.ExitCode, Lines(r));
            Assert.IsTrue(Uses(Sheet, Icon), Lines(r));
        }

        [TestCase("Icon.png", false)]
        [TestCase("/" + Icon, true)]
        public void UndoOfADeleteBringsTheLinksBack(string link, bool importedWhileGone)
        {
            NewIcon();
            Write(Sheet, Rule("url(\"" + link + "\")"));
            Write(Page, Uxml("<ui:VisualElement style=\"background-image: url(&quot;" + link + "&quot;);\" />"));
            string other = Ui + "/Other.uss";
            Write(other, Rule("none"));
            var users = new[] { Sheet, Page };
            byte[][] before = users.Select(u => File.ReadAllBytes(Absolute(u))).ToArray();
            RunResult r = Ok("DeleteAsset", "-force -apply", Icon);
            foreach (string user in users.Where(u => importedWhileGone))
            {
                AssetDatabase.ImportAsset(user, ImportAssetOptions.ForceUpdate);
                Assert.IsFalse(Uses(user, Icon), user);
            }
            string run = "-apply -run=" + Path.GetFileName(Path.GetDirectoryName(Journal(r)));
            RunResult undo = Ok("UndoRun", run);
            string lines = Lines(undo);
            foreach (string user in users)
            {
                Assert.IsTrue(Uses(user, Icon), user + " is still without the icon\n" + lines);
            }
            StringAssert.DoesNotContain(other, lines);
            CollectionAssert.AreEqual(before, users.Select(u => File.ReadAllBytes(Absolute(u))).ToArray());
            JObject journal = RunJournal.Load(Journal(undo));
            CollectionAssert.AreEquivalent(new[] { Icon }, RunJournal.EntriesOf(journal).Select(e => e.Path).ToArray());
        }

        // The project path each form names, from Assets/Ui/File.<extension>, or "" for none.
        [TestCase("uss", "url(\"/Assets/A/I.png\")", "Assets/A/I.png")]
        [TestCase("uss", "url('../A/I.png')", "Assets/A/I.png")]
        [TestCase("uss", "url( ./I.png )", "Assets/Ui/I.png")]
        [TestCase("uss", "URL(I.png)", "Assets/Ui/I.png")]
        [TestCase("uss", "url(\"../../../Assets/I.png\")", "Assets/I.png")]
        [TestCase("uss", "url(\"My%20Icon (1).png\")", "Assets/Ui/My Icon (1).png")]
        [TestCase("uss", "url(\"I.png#Part\")", "Assets/Ui/I.png")]
        [TestCase("uss", "url(\"project://database/Assets/I.png\")", "Assets/I.png")]
        [TestCase("uss", "url(\"project:///Assets/I.png\")", "Assets/I.png")]
        [TestCase("uss", "url(\"project:/Assets/I.png\")", "Assets/I.png")]
        [TestCase("uss", "url(\"/Packages/com.example.ui/I.png\")", "Packages/com.example.ui/I.png")]
        [TestCase("uss", "url(\"project://database/Assets/I.png?fileID=1&guid=ab&type=3#I\")", "ab Assets/I.png")]
        [TestCase("uss", "url(\"?fileID=1&guid=ab&type=3\")", "ab ")]
        [TestCase("uss", "url(\"project://database/Assets/I.png?guid=ab\")", "Assets/I.png")]
        [TestCase("uss", "@import \"B.uss\";", "Assets/Ui/B.uss")]
        [TestCase("uss", "@import url(\"B.uss\");", "Assets/Ui/B.uss")]
        [TestCase("tss", "@import url(\"unity-theme://default\");", "")]
        [TestCase("uss", "resource(\"I.png\")", "")]
        [TestCase("uss", "url(\"https://example.com/Assets/I.png\")", "")]
        [TestCase("uss", "url(data:image/png;base64,AAAA)", "")]
        [TestCase("uss", "url(\"\")", "")]
        [TestCase("uss", "/* it's url(\"I.png\") */", "")]
        [TestCase("uss", "url(\"a/*b.png\") url(\"c*/d.png\")", "Assets/Ui/a/*b.png|Assets/Ui/c*/d.png")]
        [TestCase("uxml", "<a style=\"x: url(&quot;I.png&quot;)\" />", "Assets/Ui/I.png")]
        [TestCase("uxml", "<a style=\"x: url(&#39;I.png&#x27;)\" />", "Assets/Ui/I.png")]
        [TestCase("uxml", "<a style='x: url(\"I.png\"); y: url(J.png)' />", "Assets/Ui/I.png|Assets/Ui/J.png")]
        [TestCase("uxml", "<Style src=\"B.uss\" />", "Assets/Ui/B.uss")]
        [TestCase("uxml", "<Template name=\"P\" src = '/Assets/P.uxml' />", "Assets/P.uxml")]
        [TestCase("uxml", "<Style src=\"project://database/Assets/B.uss?fileID=1&amp;guid=ab&amp;type=3#B\" />", "ab Assets/B.uss")]
        [TestCase("uxml", "<a icon-image=\"project://database/Assets/I.png\" />", "Assets/I.png")]
        [TestCase("uxml", "<a icon-image=\"/Assets/I.png\" text=\"/Assets/J.png\" />", "Assets/I.png")]
        [TestCase("uxml", "<Template path=\"P\" />", "")]
        [TestCase("uxml", "<!-- <Style src=\"B.uss\" /> -->", "")]
        public void ReadsALink(string extension, string text, string expected)
        {
            string file = "Assets/Ui/File." + extension;
            string found = string.Join("|", TextLinks.Parse(file, "\r\n/* x\r\n */<!-- \n -->" + text).Select(l =>
            {
                Assert.AreEqual(4, l.Line);
                Assert.AreEqual(l.Path, l.Path == null ? null : l.PathFrom(file));
                return (l.Guid == null ? string.Empty : l.Guid + " ") + l.Path;
            }).ToArray());
            Assert.AreEqual(expected, found);
        }
    }
}
