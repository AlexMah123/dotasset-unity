using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEditor;

namespace DotAsset
{
    // Points [SerializeReference] data saved under one type at another, by rewriting the type name in the YAML: in
    // type: {class, ns, asm}, in the overrides of prefab variants and instances, and in the arguments of generic types.
    // The fix after a class behind a [SerializeReference] field was renamed or moved to another namespace or assembly:
    // Unity reads such data as null until the entry names a compiled type. AuditMissingReference R5 lists them.
    // Needs Asset Serialization Mode = Force Text. Field data is kept as long as the new class has the same fields.
    // Usage: dotasset.py RenameSerializeReferenceType --args '-from="Assembly-CSharp Game.OldEffect" -to=Game.Effects.Burn -apply'
    // Documentation~/Migrate.md
    public sealed class RenameSerializeReferenceTypeCommand : DotAssetCommand
    {
        public override string Summary
        {
            get { return "Repoints [SerializeReference] data from one type name to a compiled type"; }
        }

        public override bool TakesAssetList
        {
            get { return false; }
        }

        public override IEnumerable<string> Arguments
        {
            get { return new[] { "from", "to", "scandir" }; }
        }

        public override ExitCode Execute(RunContext ctx)
        {
            if (!AssetScan.IsForceText())
            {
                ctx.Log.Error("RenameSerializeReferenceType rewrites YAML, set Project Settings > Editor > Asset Serialization Mode to Force Text first");
                return ExitCode.Refused;
            }
            string fromArg = ctx.Args.Get("from");
            string toArg = ctx.Args.Get("to");
            string fromAsm, fromNs, fromCls;
            if (fromArg == null || toArg == null || !ManagedTypes.Parse(fromArg, out fromAsm, out fromNs, out fromCls))
            {
                ctx.Log.Error("RenameSerializeReferenceType needs -from=\"<assembly> <namespace>.<class>\" (the assembly may be left out) and -to=<compiled type>");
                return ExitCode.Refused;
            }
            string error;
            Type to = TypeResolver.Find(toArg, null, out error);
            if (to == null)
            {
                ctx.Log.Error("-to: " + error);
                return ExitCode.Refused;
            }
            if (typeof(UnityEngine.Object).IsAssignableFrom(to) || to.IsAbstract || to.IsValueType || to.IsGenericTypeDefinition || !to.IsSerializable)
            {
                ctx.Log.Error("-to: " + to.FullName + " cannot be stored in a [SerializeReference] field, it must be a [Serializable] class, not abstract, generic or a UnityEngine.Object");
                return ExitCode.Refused;
            }
            string toAsm, toNs, toCls;
            ManagedTypes.Split(to, out toAsm, out toNs, out toCls);
            if (fromCls == toCls && fromNs == toNs && (fromAsm == null || fromAsm == toAsm))
            {
                ctx.Log.Error("-from and -to name the same type");
                return ExitCode.Refused;
            }
            if (ManagedTypes.Resolve(fromAsm ?? toAsm, fromNs, fromCls) != null)
            {
                ctx.Log.Warn(ManagedTypes.Name(fromAsm ?? toAsm, fromNs, fromCls) + " still compiles, its data moves to " + to.FullName + " anyway");
            }

            string toName = ManagedTypes.Name(toAsm, toNs, toCls);

            var files = AssetScan.All(AssetScan.Roots(ctx.Args), p => AssetScan.HasExtension(p, AssetScan.YamlExtensions));
            int changedFiles, changedRefs;
            YamlRewrite.Files(ctx, files, true,
                (string text, out int hits, out string conflict) =>
                {
                    conflict = null;
                    hits = 0;
                    return text.IndexOf(fromCls, StringComparison.Ordinal) < 0 ? text : Rewrite(text, fromAsm, fromNs, fromCls, toAsm, toNs, toCls, out hits);
                },
                hits => (ctx.DryRun ? "would repoint " : "repointed ") + hits + " [SerializeReference] entr" + (hits == 1 ? "y" : "ies"),
                hits => hits + " entr" + (hits == 1 ? "y" : "ies") + " to " + toName,
                out changedFiles, out changedRefs);
            ctx.Log.Info((ctx.DryRun ? "would change " : "changed ") + changedRefs + " entr" + (changedRefs == 1 ? "y" : "ies") + " in " + changedFiles + " file(s) to " + toName);
            return ctx.FailedTargets.Count > 0 ? ExitCode.Failed : ExitCode.Success;
        }

        // The text with the type renamed in each [SerializeReference] entry and each override that names it, as the type
        // of the data or inside a generic argument. fromAsm null matches any assembly. hits counts entries and overrides.
        internal static string Rewrite(string text, string fromAsm, string fromNs, string fromCls, string toAsm, string toNs, string toCls, out int hits)
        {
            int count = 0;
            string asm = fromAsm != null ? Regex.Escape(fromAsm) : @"[^\],\r\n]+";
            string type = Regex.Escape(ManagedTypes.Name(string.Empty, fromNs, fromCls));
            string toType = ManagedTypes.Name(string.Empty, toNs, toCls);
            // [My.Game.Old, Game] or [My.Game.Old[], Game]
            var argument = new Regex(@"\[" + type + @"(?<array>(?:\[\])*),(?<gap>\s+)" + asm + @"\]");
            var whole = new Regex(@"\A" + asm + @"\s+" + type + @"\z");
            Func<string, string> arguments = name => argument.Replace(name, a => "[" + toType + a.Groups["array"].Value + "," + a.Groups["gap"].Value + toAsm + "]");
            Func<Match, Group, string, string> put = (m, part, name) =>
            {
                if (name == part.Value)
                {
                    return m.Value;
                }
                count++;
                int at = part.Index - m.Index;
                return m.Value.Substring(0, at) + name + m.Value.Substring(at + part.Length);
            };
            text = ManagedTypes.Entry.Replace(text, m =>
            {
                Group cls = m.Groups["cls"];
                if (cls.Value == fromCls && m.Groups["ns"].Value == fromNs && (fromAsm == null || m.Groups["asm"].Value == fromAsm))
                {
                    count++;
                    return m.Groups["in"].Value + ManagedTypes.YamlEntry(toAsm, toNs, toCls);
                }
                return put(m, cls, arguments(cls.Value));
            });
            if (text.IndexOf("managedReferences[", StringComparison.Ordinal) >= 0)
            {
                text = ManagedTypes.Override.Replace(text, m =>
                {
                    Group name = m.Groups["type"];
                    return put(m, name, whole.IsMatch(name.Value) ? ManagedTypes.Name(toAsm, toNs, toCls) : arguments(name.Value));
                });
            }
            hits = count;
            return text;
        }
    }
}
