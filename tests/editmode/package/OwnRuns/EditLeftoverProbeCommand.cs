using System.Collections.Generic;
using DotAsset;
using UnityEditor;
using UnityEngine;

// For LeftoverTests: changes the given assets in memory and does not save them, as a run with a mistake does.
// -settings changes the time settings too, -written saves a new value to the first one before, -fail and -throw end the run badly.
public sealed class EditLeftoverProbeCommand : DotAssetCommand
{
    public override string Summary
    {
        get { return "Test run: changes assets and leaves them unsaved"; }
    }

    public override IEnumerable<string> Arguments
    {
        get { return new[] { "fail", "throw", "written", "settings" }; }
    }

    public override ExitCode Execute(RunContext ctx)
    {
        if (ctx.Args.Has("written"))
        {
            var first = AssetDatabase.LoadAssetAtPath<ScriptableObject>(ctx.Assets[0]);
            ctx.Keep(ctx.Assets[0], ctx.Assets[0]);
            SetFloat(first, "health", 50f);
            EditorUtility.SetDirty(first);
            AssetDatabase.SaveAssetIfDirty(first);
        }
        foreach (string path in ctx.Assets)
        {
            Change(path);
        }
        if (ctx.Args.Has("settings"))
        {
            Change("ProjectSettings/TimeManager.asset");
        }
        if (ctx.Args.Has("throw"))
        {
            throw new System.InvalidOperationException("the run broke");
        }
        return ctx.Args.Has("fail") ? ExitCode.Failed : ExitCode.Success;
    }

    static void SetFloat(Object target, string property, float value)
    {
        var so = new SerializedObject(target);
        so.FindProperty(property).floatValue = value;
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    static void Change(string path)
    {
        Object changed;
        if (path.StartsWith("ProjectSettings/"))
        {
            changed = AssetDatabase.LoadAllAssetsAtPath(path)[0];
            SetFloat(changed, "m_TimeScale", 0.5f);
        }
        else if (path.EndsWith(".png"))
        {
            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            importer.maxTextureSize = 64;
            changed = importer;
        }
        else if (path.EndsWith(".mat"))
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            material.renderQueue = 2100;
            changed = material;
        }
        else if (path.EndsWith(".prefab"))
        {
            var body = AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponent<Rigidbody>();
            body.mass = 77f;
            changed = body;
        }
        else
        {
            changed = AssetDatabase.LoadAssetAtPath<ScriptableObject>(path);
            SetFloat(changed, "health", 77f);
        }
        EditorUtility.SetDirty(changed);
    }
}
