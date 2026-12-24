using System.Collections.Generic;
using System.IO;
using NUnit.Framework;

namespace DotAsset.Tests
{
    // FL-7: From and To name Unity's own nodes by the words Exit, Entry and AnyState. A top-level state of that name
    // makes the word unclear, so the op fails instead of picking one.
    public sealed class AnimatorExitNameTests : RunFixture
    {
        static IEnumerable<TestCaseData> Cases()
        {
            foreach (string word in new[] { "Exit", "Entry", "AnyState" })
            {
                foreach (string key in new[] { "From", "To" })
                {
                    foreach (string op in new[] { "AddTransition", "SetTransition", "RemoveTransition" })
                    {
                        yield return new TestCaseData(word, key, op);
                    }
                }
            }
        }

        // A transition by the word first, then a state takes the word as its name. Unity's own nodes exist
        // without a state, the others are made through a state that is renamed afterwards.
        static string Setup(string word, string key)
        {
            bool node = key == "From" ? word != "Exit" : word == "Exit";
            string end = node ? word : "Tmp";
            string transition = "{'Op': 'AddTransition', 'From': '" + (key == "From" ? end : "Closed") + "', 'To': '"
                + (key == "To" ? end : "Opened") + "'}";
            return node
                ? transition + ", {'Op': 'AddState', 'Path': '" + word + "'}"
                : "{'Op': 'AddState', 'Path': 'Tmp'}, " + transition + ", {'Op': 'SetState', 'State': 'Tmp', 'NewName': '" + word + "'}";
        }

        [TestCaseSource("Cases")]
        public void AWordThatIsAlsoAStateFails(string word, string key, string op)
        {
            Edit(Setup(word, key));
            byte[] before = File.ReadAllBytes(Absolute(Door));
            string from = key == "From" ? word : "Closed";
            string to = key == "To" ? word : "Opened";
            string mute = op == "SetTransition" ? ", 'Mute': true" : "";
            RunResult r = Run("EditAnimatorController", Targets("{'Op': '" + op + "', 'From': '" + from + "', 'To': '" + to + "'" + mute + "}") + " -apply");
            string lines = string.Join("\n", r.Lines.ToArray());
            Assert.AreEqual(1, r.ExitCode, lines);
            StringAssert.Contains("rename the state", lines);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(Absolute(Door)));
        }

        [Test]
        public void AStateInASubStateMachineDoesNotTakeTheWord()
        {
            Edit("{'Op': 'AddStateMachine', 'Path': 'Air'}, {'Op': 'AddState', 'Path': 'Air/Exit'}");
            Edit("{'Op': 'AddTransition', 'From': 'Closed', 'To': 'Exit'}, {'Op': 'RemoveTransition', 'From': 'Closed', 'To': 'Exit'}");
        }

        string Targets(string ops)
        {
            return Spec("{'Targets': [{'AssetPath': '" + Door + "', 'Ops': [" + ops + "]}]}");
        }

        void Edit(string ops)
        {
            Ok("EditAnimatorController", Targets(ops) + " -apply");
        }
    }
}
