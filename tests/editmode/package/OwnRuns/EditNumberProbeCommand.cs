using System.Collections.Generic;
using DotAsset;

// An own run that reads both number getters, before its first write or, with -late, after it.
public sealed class EditNumberProbeCommand : DotAssetCommand
{
    public override string Summary
    {
        get { return "Test run: reads -whole and -number"; }
    }

    public override IEnumerable<string> Arguments
    {
        get { return new[] { "whole", "number", "late" }; }
    }

    public override ExitCode Execute(RunContext ctx)
    {
        string path = ctx.Assets[0];
        if (ctx.Args.Has("late") && !ctx.DryRun)
        {
            if (!ctx.Keep(path, path))
            {
                return ExitCode.Failed;
            }
            DotAssetPaths.ReplaceText(path, "written");
        }
        int whole = ctx.Args.GetInt("whole", 7);
        float number = ctx.Args.GetFloat("number", 2.5f);
        ctx.Log.Info("read " + whole + " " + number.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return ExitCode.Success;
    }
}
