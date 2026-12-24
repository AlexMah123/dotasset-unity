using NUnit.Framework;

namespace DotAsset.Tests
{
    // A command's declared group and WritesWithoutApply must agree with its name, or the registry leaves it out.
    public sealed class RegistryTests
    {
        // The registry builds only commands with a public parameterless constructor, the probes have internal ones.
        public abstract class Probe : DotAssetCommand
        {
            public override string Summary
            {
                get { return "test only"; }
            }

            public override ExitCode Execute(RunContext ctx)
            {
                return ExitCode.Failed;
            }
        }

        sealed class Declared : Probe
        {
            internal Declared()
            {
            }

            public override string Name
            {
                get { return "CreateDeclaredProbe"; }
            }

            public override bool WritesWithoutApply
            {
                get { return true; }
            }
        }

        sealed class Undeclared : Probe
        {
            internal Undeclared()
            {
            }

            public override string Name
            {
                get { return "CreateUndeclaredProbe"; }
            }
        }

        sealed class MigrateThatWrites : Probe
        {
            internal MigrateThatWrites()
            {
            }

            public override string Name
            {
                get { return "MoveProbe"; }
            }

            public override bool WritesWithoutApply
            {
                get { return true; }
            }
        }

        sealed class WrongGroup : Probe
        {
            internal WrongGroup()
            {
            }

            public override string Name
            {
                get { return "MoveProbe"; }
            }

            public override CommandGroup Group
            {
                get { return CommandGroup.Edit; }
            }
        }

        sealed class RightGroup : Probe
        {
            internal RightGroup()
            {
            }

            public override string Name
            {
                get { return "EditProbe"; }
            }

            public override CommandGroup Group
            {
                get { return CommandGroup.Edit; }
            }
        }

        [Test]
        public void DeclarationsThatMatchTheNameAreAccepted()
        {
            Assert.IsNull(CommandRegistry.Refusal(new Declared()));
            Assert.IsNull(CommandRegistry.Refusal(new RightGroup()));
        }

        [Test]
        public void ImportRunMustDeclareItWritesWithoutApply()
        {
            StringAssert.Contains("WritesWithoutApply", CommandRegistry.Refusal(new Undeclared()));
        }

        [Test]
        public void OnlyImportRunsMayWriteWithoutApply()
        {
            StringAssert.Contains("only Import runs", CommandRegistry.Refusal(new MigrateThatWrites()));
        }

        [Test]
        public void GroupMustMatchTheName()
        {
            StringAssert.Contains("its name makes it Migrate", CommandRegistry.Refusal(new WrongGroup()));
        }

        sealed class SameNameAsBuiltIn : Probe
        {
            internal SameNameAsBuiltIn()
            {
            }

            public override string Name
            {
                get { return "AuditAudio"; }
            }
        }

        [Test]
        public void ABuiltInRunKeepsItsNameAndTheOtherIsRejected()
        {
            var commands = new System.Collections.Generic.Dictionary<string, DotAssetCommand>(System.StringComparer.OrdinalIgnoreCase);
            var rejected = new System.Collections.Generic.Dictionary<string, string>(System.StringComparer.OrdinalIgnoreCase);
            DotAssetCommand builtIn = CommandRegistry.Find("AuditAudio");
            CommandRegistry.Register(new[] { new SameNameAsBuiltIn(), builtIn }, commands, rejected);
            Assert.AreSame(builtIn, commands["AuditAudio"]);
            StringAssert.Contains("SameNameAsBuiltIn has the run name AuditAudio", rejected["AuditAudio"]);
        }

        [Test]
        public void ADroppedRunSaysSoWhenItsNameIsCalled()
        {
            var rejected = (System.Collections.Generic.IDictionary<string, string>)CommandRegistry.Rejected;
            rejected["CommandCatalogExport"] = "a probe has the name of CommandCatalogExport, rename it";
            try
            {
                RunResult r = RunDispatcher.Run("CommandCatalogExport", new string[0], "", false);
                Assert.AreEqual(0, r.ExitCode, string.Join("\n", r.Lines.ToArray()));
                StringAssert.Contains("W a probe has the name", string.Join("\n", r.Lines.ToArray()));
            }
            finally
            {
                rejected.Remove("CommandCatalogExport");
            }
        }

        [Test]
        public void EveryRegisteredRunAgrees()
        {
            foreach (DotAssetCommand cmd in CommandRegistry.All.Values)
            {
                Assert.AreEqual(cmd.Group == CommandGroup.Import, cmd.WritesWithoutApply, cmd.Name);
            }
            Assert.IsTrue(CommandRegistry.Find("CreateAsset").WritesWithoutApply);
        }

        [Test]
        public void CouldWriteGoesByTheRunTheRegistryFinds()
        {
            // L1: the registry finds runs in any case, so the "may have written" answer must too
            Assert.IsTrue(Groups.CouldWrite("createasset", string.Empty), "createasset is CreateAsset, an Import run");
            Assert.IsTrue(Groups.CouldWrite("EDITMATERIAL", "-apply"));
            Assert.IsFalse(Groups.CouldWrite("materialexport", "-apply"), "materialexport is MaterialExport, it never writes");
            Assert.IsFalse(Groups.CouldWrite("auditmaterial", "-apply"));
            Assert.IsFalse(Groups.CouldWrite("EditMaterial", string.Empty), "a dry run");
        }
    }
}
