using System.Collections.Generic;
using DotAsset;
using UnityEditor;
using UnityEngine;

// For UrpSaveTests: imports the material at -path, or creates one there, which a dry run refuses.
public sealed class EditMaterialProbeCommand : DotAssetCommand
{
    public override string Summary
    {
        get { return "Imports or creates a material"; }
    }

    public override IEnumerable<string> Arguments
    {
        get { return new[] { "path" }; }
    }

    public override ExitCode Execute(RunContext ctx)
    {
        string path = ctx.Args.Get("path", "");
        if (AssetDatabase.LoadAssetAtPath<Material>(path) != null)
        {
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        }
        else
        {
            AssetDatabase.CreateAsset(new Material(Shader.Find("Universal Render Pipeline/Lit")), path);
        }
        return ExitCode.Success;
    }
}
