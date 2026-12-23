using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace DotAsset
{
    // Renames a serialized field in the YAML of every component and ScriptableObject that uses one script, or a script
    // that inherits the field, and in the prefab overrides that target them, through variants and nested prefabs. Run it after renaming the field in
    // C#, in place of [FormerlySerializedAs], or to bake one in before removing it. Top-level fields only, needs Force Text.
    // An auto-property goes by its serialized name, <Max>k__BackingField.
    // Usage: dotasset.py RenameField --args '-script=Assets/Scripts/Enemy.cs -from=hp -to=health -apply'
    // Documentation~/Migrate.md
    public sealed class RenameFieldCommand : DotAssetCommand
    {
        static readonly Regex Header = new Regex(@"^--- !u!(\d+) &(-?\d+)( stripped)?\r?$", RegexOptions.Multiline | RegexOptions.Compiled);
        static readonly Regex SourceObject = new Regex(@"m_CorrespondingSourceObject: \{fileID: (-?\d+), guid: ([0-9a-f]{32})", RegexOptions.Compiled);
        static readonly Regex SourcePrefab = new Regex(@"m_SourcePrefab: \{fileID: \d+, guid: ([0-9a-f]{32})", RegexOptions.Compiled);
        // A field's name, or the one the compiler gives the field of [field: SerializeField] public float Max { get; set; }.
        static readonly Regex SerializedName = new Regex("^(?:[A-Za-z_][A-Za-z0-9_]*|<[A-Za-z_][A-Za-z0-9_]*>k__BackingField)$", RegexOptions.Compiled);

        public override string Summary
        {
            get { return "Renames a serialized field of one script in assets and prefab overrides"; }
        }

        public override bool TakesAssetList
        {
            get { return false; }
        }

        public override IEnumerable<string> Arguments
        {
            get { return new[] { "script", "from", "to", "scandir" }; }
        }

        sealed class Doc
        {
            public int ClassId;
            public long Id;
            public bool Stripped;
            public int Start;
            public int End;
        }

        static List<Doc> Docs(string text)
        {
            var docs = new List<Doc>();
            MatchCollection heads = Header.Matches(text);
            for (int i = 0; i < heads.Count; i++)
            {
                Match m = heads[i];
                docs.Add(new Doc
                {
                    ClassId = int.Parse(m.Groups[1].Value),
                    Id = long.Parse(m.Groups[2].Value),
                    Stripped = m.Groups[3].Success,
                    Start = m.Index,
                    End = i + 1 < heads.Count ? heads[i + 1].Index : text.Length,
                });
            }
            return docs;
        }

        internal static FieldInfo FieldOf(Type type, string name)
        {
            for (Type t = type; t != null && t != typeof(MonoBehaviour) && t != typeof(ScriptableObject); t = t.BaseType)
            {
                FieldInfo f = t.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (f != null)
                {
                    return f;
                }
            }
            return null;
        }

        // The serialized name of the auto-property called name, or null when the class has a field of that name or no such property.
        static string AutoProperty(Type type, string name)
        {
            string backing = "<" + name + ">k__BackingField";
            return FieldOf(type, name) == null && FieldOf(type, backing) != null ? backing : null;
        }

        public override ExitCode Execute(RunContext ctx)
        {
            if (!AssetScan.IsForceText())
            {
                ctx.Log.Error("RenameField rewrites YAML, set Project Settings > Editor > Asset Serialization Mode to Force Text first");
                return ExitCode.Refused;
            }
            string scriptArg = ctx.Args.Get("script");
            string from = ctx.Args.Get("from");
            string to = ctx.Args.Get("to");
            if (scriptArg == null || from == null || to == null)
            {
                ctx.Log.Error("RenameField needs -script=<script path or GUID>, -from=<old field name> and -to=<new field name>");
                return ExitCode.Refused;
            }
            if (!SerializedName.IsMatch(from) || !SerializedName.IsMatch(to) || from == to)
            {
                ctx.Log.Error("-from and -to must be two different field names, nested paths are not supported. An auto-property's is <Name>k__BackingField");
                return ExitCode.Refused;
            }
            string scriptGuid = Regex.IsMatch(scriptArg, "^[0-9a-fA-F]{32}$") ? scriptArg.ToLowerInvariant() : AssetDatabase.AssetPathToGUID(scriptArg);
            if (string.IsNullOrEmpty(scriptGuid))
            {
                ctx.Log.Error("-script is neither a 32-digit GUID nor a script path: " + scriptArg);
                return ExitCode.Refused;
            }
            string scriptPath = AssetDatabase.GUIDToAssetPath(scriptGuid);
            var script = AssetDatabase.LoadAssetAtPath<MonoScript>(scriptPath);
            Type type = script != null ? script.GetClass() : null;
            var scriptGuids = new List<string> { scriptGuid };
            if (type != null)
            {
                string toKey = AutoProperty(type, to);
                if (toKey != null)
                {
                    ctx.Log.Error(to + " is an auto-property of " + type.Name + ", Unity saves it as " + toKey + ". Pass -to=" + toKey);
                    return ExitCode.Refused;
                }
                // A field that became the auto-property of the same name was saved under the plain name.
                string fromKey = AutoProperty(type, from);
                if (fromKey != null && fromKey != to && FieldOf(type, fromKey).IsDefined(typeof(SerializeField), false))
                {
                    ctx.Log.Error(from + " is an auto-property of " + type.Name + ", Unity saves it as " + fromKey + ". Rename it in C# first, then pass -from=" + fromKey);
                    return ExitCode.Refused;
                }
                FieldInfo renamed = FieldOf(type, to);
                if (renamed == null)
                {
                    ctx.Log.Warn(type.Name + " has no field named " + to + ", Unity will drop the renamed values on the next save");
                }
                // Every script that inherits the field from the class declaring it carries the same key, siblings of
                // the given script included: the C# rename in that class renamed it for all of them.
                Type declaring = renamed != null ? renamed.DeclaringType : type;
                var classes = new List<KeyValuePair<Type, string>> { new KeyValuePair<Type, string>(type, scriptPath) };
                foreach (MonoScript s in MonoImporter.GetAllRuntimeMonoScripts())
                {
                    Type c = s.GetClass();
                    string guid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(s));
                    if (c != null && c != type && declaring.IsAssignableFrom(c) && !string.IsNullOrEmpty(guid) && !scriptGuids.Contains(guid))
                    {
                        scriptGuids.Add(guid);
                        classes.Add(new KeyValuePair<Type, string>(c, AssetDatabase.GUIDToAssetPath(guid)));
                    }
                }
                foreach (var c in classes)
                {
                    // Unity drops keys the class does not have on the next save, so the C# rename has to come first.
                    // A subclass that declares its own field of the old name makes the key ambiguous.
                    if (FieldOf(c.Key, from) != null)
                    {
                        ctx.Log.Error(c.Key.Name + " still has a field named " + from + ", rename it in C# to " + to + " first");
                        return ExitCode.Refused;
                    }
                    // All classes in a DLL share its GUID, so the documents cannot be told apart by script.
                    if (c.Value.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    {
                        ctx.Log.Error(c.Key.Name + " is in " + c.Value + ", RenameField only handles scripts that are .cs files");
                        return ExitCode.Refused;
                    }
                    if (c.Key != type)
                    {
                        ctx.Log.Info(c.Key.Name + " (" + c.Value + ") inherits " + to + " from " + declaring.Name + ", renaming its key too");
                    }
                }
            }
            else
            {
                ctx.Log.Warn("no compiled class for " + scriptArg + ", the field names cannot be checked and subclasses are not followed");
            }

            // Pass 1: every object that is a component of these scripts, by (file GUID, fileID).
            Regex scriptRef = ScriptRef(scriptGuids);
            var targets = new Targets();
            var candidates = new List<string>();
            var overrideKey = new Regex("propertyPath: '?" + from + @"(?=[.'\r\n])");
            var files = AssetScan.All(AssetScan.Roots(ctx.Args), p => AssetScan.HasExtension(p, AssetScan.YamlExtensions));
            for (int i = 0; i < files.Count; i++)
            {
                string path = files[i];
                if (i % 100 == 0)
                {
                    ctx.Progress(i, files.Count, path);
                }
                string text;
                try
                {
                    text = File.ReadAllText(DotAssetPaths.Absolute(path));
                }
                catch (Exception e)
                {
                    ctx.FailTarget(path, e.Message);
                    continue;
                }
                bool uses = scriptGuids.Exists(g => text.IndexOf(g, StringComparison.Ordinal) >= 0);
                bool overrides = overrideKey.IsMatch(text);
                if (uses || overrides)
                {
                    candidates.Add(path);
                }
                if (!uses && text.IndexOf("m_SourcePrefab:", StringComparison.Ordinal) < 0)
                {
                    continue;
                }
                targets.Scan(AssetDatabase.AssetPathToGUID(path), text, scriptRef);
            }
            targets.Follow();

            // Pass 2: the keys in this script's documents, and the override paths that target one of its objects.
            int changedFiles, changedKeys;
            YamlRewrite.Files(ctx, candidates, false,
                (string text, out int hits, out string conflict) => Rewrite(text, from, to, scriptRef, targets, out hits, out conflict),
                hits => (ctx.DryRun ? "would rename " : "renamed ") + hits + " key(s)",
                hits => hits + " key(s) " + from + " to " + to,
                out changedFiles, out changedKeys);
            ctx.Log.Info((ctx.DryRun ? "would rename " : "renamed ") + changedKeys + " key(s) in " + changedFiles + " file(s), " + from + " to " + to);
            // FindProperty("hp") in a custom inspector or an own run finds nothing under the new name.
            RenameShaderPropertyCommand.WarnScripts(ctx, AssetScan.Roots(ctx.Args), from, to, " where it means the field");
            return ctx.FailedTargets.Count > 0 ? ExitCode.Failed : ExitCode.Success;
        }

        internal static Regex ScriptRef(IEnumerable<string> scriptGuids)
        {
            return new Regex(@"m_Script: \{fileID: \d+, guid: (" + string.Join("|", scriptGuids) + "),");
        }

        // The objects of the scripts, by file GUID and fileID, followed into the prefab instances that hold them. An
        // object inside a prefab instance has fileID (source fileID ^ instance fileID) & long.MaxValue, stripped or not.
        internal sealed class Targets
        {
            readonly Dictionary<string, HashSet<long>> ids = new Dictionary<string, HashSet<long>>();
            readonly List<KeyValuePair<string, KeyValuePair<long, string>>> instances = new List<KeyValuePair<string, KeyValuePair<long, string>>>();
            readonly List<KeyValuePair<string, KeyValuePair<long, KeyValuePair<long, string>>>> strips = new List<KeyValuePair<string, KeyValuePair<long, KeyValuePair<long, string>>>>();

            public void Scan(string guid, string text, Regex scriptRef)
            {
                foreach (Doc d in Docs(text))
                {
                    string body = text.Substring(d.Start, d.End - d.Start);
                    if (d.Stripped)
                    {
                        Match s = SourceObject.Match(body);
                        if (s.Success)
                        {
                            strips.Add(new KeyValuePair<string, KeyValuePair<long, KeyValuePair<long, string>>>(guid,
                                new KeyValuePair<long, KeyValuePair<long, string>>(d.Id, new KeyValuePair<long, string>(long.Parse(s.Groups[1].Value), s.Groups[2].Value))));
                        }
                    }
                    else if (d.ClassId == 114 && scriptRef.IsMatch(body))
                    {
                        Add(guid, d.Id);
                    }
                    else if (d.ClassId == 1001)
                    {
                        Match s = SourcePrefab.Match(body);
                        if (s.Success)
                        {
                            instances.Add(new KeyValuePair<string, KeyValuePair<long, string>>(guid, new KeyValuePair<long, string>(d.Id, s.Groups[1].Value)));
                        }
                    }
                }
            }

            // Called once every file is scanned: variants and nested prefabs come in any order.
            public void Follow()
            {
                for (bool grew = true; grew;)
                {
                    grew = false;
                    foreach (var s in strips)
                    {
                        if (Contains(s.Value.Value.Value, s.Value.Value.Key))
                        {
                            grew |= Add(s.Key, s.Value.Key);
                        }
                    }
                    foreach (var inst in instances)
                    {
                        HashSet<long> found;
                        if (ids.TryGetValue(inst.Value.Value, out found))
                        {
                            foreach (long id in new List<long>(found))
                            {
                                grew |= Add(inst.Key, (id ^ inst.Value.Key) & long.MaxValue);
                            }
                        }
                    }
                }
            }

            public bool Contains(string guid, long id)
            {
                HashSet<long> found;
                return ids.TryGetValue(guid, out found) && found.Contains(id);
            }

            bool Add(string guid, long id)
            {
                HashSet<long> found;
                if (!ids.TryGetValue(guid, out found))
                {
                    found = new HashSet<long>();
                    ids[guid] = found;
                }
                return found.Add(id);
            }
        }

        // Target and the rest of the path of each override of the field.
        static HashSet<string> OverridesOf(string body, string field)
        {
            var overrides = new Regex(@"- target: \{fileID: (-?\d+),\s+guid: ([0-9a-f]{32}),\s+type: \d+\}\r?\n\s*propertyPath: '?" + field + @"(\.[^'\r\n]*)?['\r\n]");
            var found = new HashSet<string>(StringComparer.Ordinal);
            foreach (Match m in overrides.Matches(body))
            {
                found.Add(m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value);
            }
            return found;
        }

        // Renames the key in the documents of the scripts and the override paths that target one of their objects.
        // Returns the new text, or null with the reason in conflict when such a document already has the new key.
        internal static string Rewrite(string text, string from, string to, Regex scriptRef, Targets targets, out int hits, out string conflict)
        {
            var key = new Regex("^  " + from + ":", RegexOptions.Multiline);
            var clash = new Regex("^  " + to + ":", RegexOptions.Multiline);
            // Unity puts a path that ends in a bracket in quotes ('hp.Array.data[0]'), and older versions wrapped the target line.
            var modification = new Regex(@"(- target: \{fileID: (-?\d+),\s+guid: ([0-9a-f]{32}),\s+type: \d+\}\r?\n\s*propertyPath: '?)" + from + @"(?=(\.[^'\r\n]*)?['\r\n])");
            int count = 0;
            hits = 0;
            conflict = null;
            List<Doc> docs = Docs(text);
            if (docs.Count == 0)
            {
                return text;
            }
            var sb = new StringBuilder(text.Length);
            sb.Append(text, 0, docs[0].Start);
            foreach (Doc d in docs)
            {
                string body = text.Substring(d.Start, d.End - d.Start);
                if (d.ClassId == 114 && !d.Stripped && scriptRef.IsMatch(body) && key.IsMatch(body))
                {
                    if (clash.IsMatch(body))
                    {
                        conflict = "object &" + d.Id + " already has a field named " + to;
                        return null;
                    }
                    body = key.Replace(body, "  " + to + ":");
                    count++;
                }
                HashSet<string> renamed = modification.IsMatch(body) ? OverridesOf(body, to) : null;
                body = modification.Replace(body, m =>
                {
                    // A resave with [FormerlySerializedAs] can have written the override again under the new name. That one
                    // is the value in use, a second entry for the same path could win over it.
                    if (!renamed.Contains(m.Groups[2].Value + m.Groups[3].Value + m.Groups[4].Value)
                        && targets.Contains(m.Groups[3].Value, long.Parse(m.Groups[2].Value)))
                    {
                        count++;
                        return m.Groups[1].Value + to;
                    }
                    return m.Value;
                });
                sb.Append(body);
            }
            hits = count;
            return sb.ToString();
        }
    }
}
