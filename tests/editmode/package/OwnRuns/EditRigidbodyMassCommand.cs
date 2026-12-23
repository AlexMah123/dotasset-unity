using System.Collections.Generic;
using System.Globalization;
using DotAsset;
using Newtonsoft.Json.Linq;
using UnityEngine;

// Multiplies the mass of every Rigidbody in the given prefabs. A dry run unless -apply is given.
public sealed class EditRigidbodyMassCommand : DotAssetCommand
{
    public override string Summary
    {
        get { return "Multiplies the mass of every Rigidbody in the given prefabs by -multiply"; }
    }

    public override IEnumerable<string> Arguments
    {
        get { return new[] { "multiply" }; }
    }

    public override ExitCode Execute(RunContext ctx)
    {
        float factor;
        if (!float.TryParse(ctx.Args.Get("multiply", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out factor)
            || ctx.Assets.Count == 0)
        {
            ctx.Log.Error("give prefab paths and -multiply=<number>, for example -multiply=1.5");
            return ExitCode.Refused;
        }
        foreach (string path in ctx.Assets)
        {
            string error;
            ctx.BeginTarget();
            // The session loads a copy of the prefab. Leaving the using block without Save() drops every change.
            using (PrefabSession session = PrefabSession.Open(path, out error))
            {
                if (session == null)
                {
                    ctx.FailTarget(path, error);
                    continue;
                }
                var changes = new List<JObject>();
                foreach (Rigidbody body in session.Root.GetComponentsInChildren<Rigidbody>(true))
                {
                    float before = body.mass;
                    body.mass = before * factor;
                    if (body.mass != before)
                    {
                        changes.Add(new JObject { ["Object"] = body.name, ["Property"] = "mass", ["Before"] = before, ["After"] = body.mass });
                    }
                }
                if (changes.Count == 0)
                {
                    continue;
                }
                if (ctx.DryRun)
                {
                    ctx.PlanChanges(path, changes);
                    continue;
                }
                // ReadyToSave says no when anything logged an error since BeginTarget. Save keeps the file in the journal.
                if (!ctx.ReadyToSave(out error) || !session.Save(out error))
                {
                    ctx.FailTarget(path, error);
                    continue;
                }
                ctx.WarnIfSavedWithErrors(path);
                ctx.Log.Info("wrote " + path);
            }
        }
        return ExitCode.Success;
    }
}
