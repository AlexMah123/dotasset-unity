using System.Collections.Generic;
using System.IO;
using DotAsset;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

// Every member of the stable table in Documentation~/Own-Runs.md, used the way a project's own run uses it. It is here to
// be compiled: when one is renamed, or takes or returns something else, this file no longer does.
// tests/test_surface.py checks that none is left out.
public sealed class StableNamesCommand : DotAssetCommand
{
    public override string Summary
    {
        get { return "Uses every stable name, for the compiler"; }
    }

    public override IEnumerable<string> Arguments
    {
        get { return new[] { "text", "whole", "number", "list" }; }
    }

    public override bool TakesAssetList
    {
        get { return true; }
    }

    public override bool WritesWithoutApply
    {
        get { return false; }
    }

    public override ExitCode Execute(RunContext ctx)
    {
        IReadOnlyList<string> assets = ctx.Assets;
        bool dry = ctx.DryRun;
        bool apply = ctx.Apply;
        bool inEditor = ctx.InEditor;
        string runName = ctx.RunName;
        string name = Name;
        CommandGroup[] groups = { ctx.Group, Group, CommandGroup.Export, CommandGroup.Import, CommandGroup.Edit, CommandGroup.Migrate, CommandGroup.Audit };

        RunArgs args = ctx.Args;
        bool has = args.Has("text");
        string text = args.Get("text");
        text = args.Get("text", "fallback");
        int whole = args.GetInt("whole", 1);
        float number = args.GetFloat("number", 1f);
        List<string> list = args.GetList("list");

        RunLog log = ctx.Log;
        log.Info(name + runName + text + whole + number + has + inEditor + apply + groups.Length + list.Count);
        log.Warn("warning");
        log.Error("error");
        if (assets.Count == 0)
        {
            return ExitCode.Refused;
        }

        for (int i = 0; i < assets.Count; i++)
        {
            string path = assets[i];
            ctx.Progress(i, assets.Count, path);
            ctx.BeginTarget();
            if (dry)
            {
                ctx.PlanChanges(path, new List<JObject>());
                ctx.PlanFile("rewrite", path, "detail");
                continue;
            }
            bool done = path.EndsWith(".prefab") ? Prefab(ctx, path) : path.EndsWith(".unity") ? SceneFile(ctx, path) : TextFile(ctx, path);
            if (!done)
            {
                continue;
            }
            ctx.WarnIfSavedWithErrors(path);
            ctx.AddOutput(Path.GetFullPath(path));
        }
        return list.Count > 0 ? ExitCode.IssuesFound : has ? ExitCode.Failed : ExitCode.Success;
    }

    static bool Prefab(RunContext ctx, string path)
    {
        string error;
        using (PrefabSession session = PrefabSession.Open(path, out error))
        {
            if (session == null)
            {
                ctx.FailTarget(path, error);
                return false;
            }
            GameObject root = session.Root;
            root.name = Path.GetFileNameWithoutExtension(session.Path);
            if (!ctx.ReadyToSave(out error) || !session.Save(out error))
            {
                ctx.FailTarget(path, error);
                return false;
            }
        }
        return true;
    }

    static bool SceneFile(RunContext ctx, string path)
    {
        string error;
        SceneSession session = SceneSession.Open(path, path, out error);
        if (session == null)
        {
            ctx.FailTarget(path, error);
            return false;
        }
        Scene scene = session.Scene;
        bool saved = scene.IsValid() && session.Save(out error);
        session.Dispose();
        return saved;
    }

    static bool TextFile(RunContext ctx, string path)
    {
        Object asset = null;
        if (!ctx.Keep(path, path) || !ctx.Keep(path, path, true))
        {
            return false;
        }
        RunJournal.Keep(path);
        ctx.BeforeSave(path);
        ctx.BeforeSave(path, asset, asset);
        DotAssetPaths.ReplaceText(path, "text");
        if (ctx.SaveFailed(path) || ctx.TargetFailed())
        {
            ctx.FailTarget(path, ctx.TargetError);
            return false;
        }
        return true;
    }
}
