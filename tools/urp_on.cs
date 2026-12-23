using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace DotAsset.Setup
{
    // Switches a test project that has the URP package from Built-in to URP: a renderer and a pipeline asset under
    // Assets/Rendering, set as the default render pipeline. Quality levels without their own pipeline inherit it.
    // Not part of the package. Copy it into Assets/DotAssetUrpSetup/Editor/, run it with the editor closed, delete
    // Assets/DotAssetUrpSetup and its .meta afterwards. Back up GraphicsSettings.asset and QualitySettings.asset in
    // ProjectSettings first, UndoRun does not cover them. The first headless host and the first editor start after it
    // write URPProjectSettings.asset and a few values in both files, so the first smoke pass of each route reports them.
    // Usage: dotasset.py SwitchToUrp --args "-apply"
    public sealed class SwitchToUrpCommand : DotAssetCommand
    {
        const string Folder = "Assets/Rendering";
        const string PipelinePath = Folder + "/URP.asset";
        const string RendererPath = Folder + "/URP_Renderer.asset";

        public override string Summary
        {
            get { return "Test project setup only: creates a URP pipeline asset and makes it the default render pipeline"; }
        }

        public override bool TakesAssetList
        {
            get { return false; }
        }

        public override ExitCode Execute(RunContext ctx)
        {
            if (GraphicsSettings.defaultRenderPipeline != null)
            {
                ctx.Log.Info("already on " + AssetDatabase.GetAssetPath(GraphicsSettings.defaultRenderPipeline));
                return ExitCode.Success;
            }
            var pipeline = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(PipelinePath);
            if (!ctx.Apply)
            {
                ctx.Log.Info("would make " + PipelinePath + " the default render pipeline" + (pipeline == null ? " after creating it and " + RendererPath : ""));
                return ExitCode.Success;
            }
            if (pipeline == null)
            {
                Directory.CreateDirectory(DotAssetPaths.Absolute(Folder));
                AssetDatabase.Refresh();
                var renderer = ScriptableObject.CreateInstance<UniversalRendererData>();
                AssetDatabase.CreateAsset(renderer, RendererPath);
                ResourceReloader.ReloadAllNullIn(renderer, UniversalRenderPipelineAsset.packagePath);
                EditorUtility.SetDirty(renderer);
                pipeline = UniversalRenderPipelineAsset.Create(renderer);
                AssetDatabase.CreateAsset(pipeline, PipelinePath);
            }
            GraphicsSettings.defaultRenderPipeline = pipeline;
            // The whole project on purpose: the settings file has no asset path SaveAssetIfDirty would take.
            AssetDatabase.SaveAssets();
            ctx.Log.Info("the default render pipeline is " + PipelinePath);
            return ExitCode.Success;
        }
    }
}
