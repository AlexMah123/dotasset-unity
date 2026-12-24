using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace DotAsset
{
    // Changes materials through the shader's property names: values, textures, keywords, render queue, shader, variant parent.
    // Usage: dotasset.py EditMaterial --args '-spec="C:/temp/mat.json" -apply'
    // Documentation~/Edit.md
    public sealed class EditMaterialCommand : DotAssetCommand
    {
        public override string Summary
        {
            get { return "Material shader properties, keywords, render queue, shader and variant parent"; }
        }

        public override bool TakesAssetList
        {
            get { return false; }
        }

        public override IEnumerable<string> Arguments
        {
            get { return new[] { "spec" }; }
        }

        public override ExitCode Execute(RunContext ctx)
        {
            JArray targets = Spec.LoadTargets(ctx);
            if (targets == null)
            {
                return ExitCode.Refused;
            }
            var allowed = new List<string>(MaterialWriter.Keys) { "AssetPath" };
            for (int i = 0; i < targets.Count; i++)
            {
                if (!Spec.CheckKeys(ctx, targets[i], "Targets[" + i + "]", allowed.ToArray()))
                {
                    return ExitCode.Refused;
                }
            }

            int written = 0;
            foreach (JToken target in targets)
            {
                string path = Json.Str(target, "AssetPath");
                string refused = WriteTarget.Refused(ctx, path);
                if (refused != null)
                {
                    ctx.FailTarget(path, refused);
                    continue;
                }
                var mat = path != null ? AssetDatabase.LoadAssetAtPath<Material>(path) : null;
                if (mat == null)
                {
                    ctx.FailTarget(path ?? "(no AssetPath)", "no material at that path" + AssetScan.Waiting(path));
                    continue;
                }
                if (AssetDatabase.IsForeignAsset(mat) || AssetImporter.GetAtPath(path) is ModelImporter)
                {
                    // A material that lives inside a model comes out of its importer, a write would be lost on the next import.
                    ctx.FailTarget(path, "the material at that path is imported from a model, extract it or remap it with EditImporter first");
                    continue;
                }
                // The serialized material tells whether anything differs, the values tell the dry run what.
                string saved = EditorJsonUtility.ToJson(mat);
                JObject before = ctx.DryRun ? Values(mat) : null;
                ctx.BeginTarget();
                var errors = new List<string>();
                using (var snapshot = new AssetSnapshot(mat))
                {
                    bool ok = MaterialWriter.Apply(mat, target, errors, ctx.Log);
                    if (!ok || ctx.TargetFailed())
                    {
                        ctx.FailTarget(path, errors.Count > 0 ? errors[0] : ctx.TargetError);
                        continue;
                    }
                    if (EditorJsonUtility.ToJson(mat) == saved)
                    {
                        // No journal either: UndoRun -run=last would take this run and give back nothing.
                        ctx.Log.Info(path + ": the values are already there" + (ctx.DryRun ? string.Empty : ", not saved"));
                        continue;
                    }
                    if (ctx.DryRun)
                    {
                        ctx.Log.Info("would write " + path);
                        ctx.PlanFile("write", path, null);
                        ctx.PlanChanges(path, Diff(mat.name, before, Values(mat)));
                        continue;
                    }
                    Dictionary<string, object> asked = MaterialWriter.Written(mat, target);
                    EditorUtility.SetDirty(mat);
                    if (!ctx.Keep(path, path))
                    {
                        continue;
                    }
                    ctx.BeforeSave(path, mat);
                    AssetDatabase.SaveAssetIfDirty(mat);
                    if (ctx.SaveFailed(path))
                    {
                        continue;
                    }
                    snapshot.Commit();
                    written++;
                    ctx.Log.Info("wrote " + path);
                    MaterialWriter.WarnReplaced(mat, asked, path, ctx.Log);
                }
            }
            ctx.Log.Info((ctx.DryRun ? "checked " : "wrote ") + (ctx.DryRun ? targets.Count - ctx.FailedTargets.Count : written) + " material(s)");
            return ctx.FailedTargets.Count > 0 ? ExitCode.Failed : ExitCode.Success;
        }

        // The material by property name, as MaterialExport prints it. A variant's inherited values count too.
        static JObject Values(Material mat)
        {
            var export = new JObject();
            MaterialExportCommand.Describe(mat, export, true);
            var values = new JObject();
            foreach (string key in new[]
            {
                "Shader", "Parent", "RenderQueue", "Keywords", "EnableInstancing", "DoubleSidedGI", "GlobalIlluminationFlags", "StaleProperties",
            })
            {
                values[key] = export[key] ?? JValue.CreateNull();
            }
            foreach (string block in new[] { "Inherited", "Properties" })
            {
                var properties = export[block] as JObject;
                if (properties != null)
                {
                    values.Merge(properties);
                }
            }
            return values;
        }

        static List<JObject> Diff(string material, JObject before, JObject after)
        {
            var changes = new List<JObject>();
            foreach (string key in before.Properties().Select(p => p.Name).Union(after.Properties().Select(p => p.Name)))
            {
                JToken a = before[key] ?? JValue.CreateNull();
                JToken b = after[key] ?? JValue.CreateNull();
                if (!JToken.DeepEquals(a, b))
                {
                    changes.Add(new JObject { ["Object"] = material, ["Property"] = key, ["Before"] = a, ["After"] = b });
                }
            }
            return changes;
        }
    }
}
