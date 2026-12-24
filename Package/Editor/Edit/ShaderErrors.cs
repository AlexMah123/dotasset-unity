using System.Linq;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace DotAsset
{
    // Whether a material's shader compiles. Unity logs a shader's error once, so only the material written at that moment
    // failed. ShaderUtil.ShaderHasError alone says too much: after a build for another graphics API, or once a variant
    // of another material failed, it is true for a shader that works here.
    internal static class ShaderErrors
    {
        // Why the material does not show, or null. Only an error Unity knows by now is looked at: 6000.7 compiles a
        // shader when it is used, not on import.
        internal static string Of(Material mat)
        {
            Shader shader = mat.shader;
            if (shader == null || !ShaderUtil.ShaderHasError(shader))
            {
                return null;
            }
            ShaderCompilerPlatform platform = Platform();
            string error = ShaderUtil.GetShaderMessages(shader).Where(m => m.severity == ShaderCompilerMessageSeverity.Error)
                .Where(m => ByUnity(m, platform)).Select(m => m.message).FirstOrDefault();
            if (error == null)
            {
                using (RunDispatcher.MuteEngineLog())
                {
                    error = CompileError(mat, platform);
                }
            }
            return error == null ? null : "shader " + shader.name + " does not compile: " + error;
        }

        // Found before there was a pass to compile: a mistake in the ShaderLab part, which has no platform, or one the
        // surface shader generator hit, which names no program.
        static bool ByUnity(ShaderMessage message, ShaderCompilerPlatform platform)
        {
            return (int)message.platform < 0 || (message.platform == platform && string.IsNullOrEmpty(message.messageDetails));
        }

        // The material's own variant, for the graphics API of this editor. Nothing of it is logged or kept.
        static string CompileError(Material mat, ShaderCompilerPlatform platform)
        {
            ShaderData data = ShaderUtil.GetShaderData(mat.shader);
            ShaderData.Subshader sub = data.ActiveSubshader;
            for (int i = 0; sub != null && i < sub.PassCount; i++)
            {
                ShaderData.Pass pass = sub.GetPass(i);
                foreach (ShaderType stage in new[] { ShaderType.Vertex, ShaderType.Fragment })
                {
                    if (!pass.HasShaderStage(stage))
                    {
                        continue;
                    }
                    ShaderData.VariantCompileInfo compiled = pass.CompileVariant(stage, mat.shaderKeywords, platform, Target());
                    // A failure without a message is no error of the shader, a pass taken over with UsePass gives one.
                    string error = compiled.Success || compiled.Messages == null ? null
                        : compiled.Messages.Where(m => m.severity == ShaderCompilerMessageSeverity.Error).Select(m => m.message).FirstOrDefault();
                    if (error != null)
                    {
                        return error;
                    }
                }
            }
            return null;
        }

        static ShaderCompilerPlatform Platform()
        {
            switch (SystemInfo.graphicsDeviceType)
            {
                case GraphicsDeviceType.Vulkan:
                    return ShaderCompilerPlatform.Vulkan;
                case GraphicsDeviceType.OpenGLCore:
                    return ShaderCompilerPlatform.OpenGLCore;
                case GraphicsDeviceType.Metal:
                    return ShaderCompilerPlatform.Metal;
            }
            // Direct3D, or no device with -nographics.
            return Application.platform == RuntimePlatform.OSXEditor ? ShaderCompilerPlatform.Metal
                : Application.platform == RuntimePlatform.LinuxEditor ? ShaderCompilerPlatform.Vulkan
                : ShaderCompilerPlatform.D3D;
        }

        // The computer's own target. The project may build for one that has no compiler for the editor's API.
        static BuildTarget Target()
        {
            return Application.platform == RuntimePlatform.OSXEditor ? BuildTarget.StandaloneOSX
                : Application.platform == RuntimePlatform.LinuxEditor ? BuildTarget.StandaloneLinux64
                : BuildTarget.StandaloneWindows64;
        }
    }
}
