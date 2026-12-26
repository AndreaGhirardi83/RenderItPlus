using System;
using System.Reflection;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

namespace LocalClarity
{
    // Shader loading and diagnostics. Render It! Plus (Loading.cs) sets ShaderSource, which returns the shader
    // from its own bundle for a shader name, and Suspended (its ON/OFF switch).
    public static class LocalClarityModule
    {
        public const string ClarityShaderName = "Hidden/LocalClarity";
        public static Func<string, Shader> ShaderSource;
        // Render It! Plus's ON/OFF switch: true = draw nothing, settings untouched.
        public static Func<bool> Suspended;

        // Null (the caller then stays off) if the shader is missing; the bundle loader logs why.
        public static Shader LoadShader(string name)
        {
            return ShaderSource != null ? ShaderSource(name) : null;
        }

        // One-off report in output_log.txt: what the camera looks like and who else draws on it
        // (tonemapper, Render It's post-processing, anti-aliasing...): clarity runs after all of them.
        public static void LogCameraReport(Camera cam)
        {
            try
            {
                var sb = new StringBuilder();
                sb.Append("[Local Clarity] Camera '").Append(cam.name).Append("', path ").Append(cam.actualRenderingPath)
                  .Append(", HDR ").Append(cam.allowHDR).Append(", colour space ").Append(QualitySettings.activeColorSpace)
                  .Append(", size ").Append(cam.pixelWidth).Append('x').Append(cam.pixelHeight)
                  .Append(", target ").Append(cam.targetTexture != null ? cam.targetTexture.format.ToString() : "screen").Append('\n');

                sb.Append("  Components in order:\n");
                foreach (MonoBehaviour mb in cam.GetComponents<MonoBehaviour>())
                {
                    if (mb == null) continue;
                    sb.Append("    ").Append(mb.GetType().FullName).Append(mb.enabled ? "" : " (disabled)");
                    // image effects run in component order: clarity (LocalClarityImageEffect) must be the last one
                    if (LocalClarityBehaviour.HasOnRenderImage(mb.GetType()))
                        sb.Append(mb is LocalClarityImageEffect ? " [image effect: clarity]" : " [image effect]");
                    sb.Append('\n');
                }

                // Camera.GetCommandBuffers through reflection, so the code still loads if it is missing.
                MethodInfo get = typeof(Camera).GetMethod("GetCommandBuffers", new[] { typeof(CameraEvent) });
                if (get != null)
                {
                    sb.Append("  Command buffers per camera event:\n");
                    foreach (CameraEvent ev in Enum.GetValues(typeof(CameraEvent)))
                    {
                        var list = get.Invoke(cam, new object[] { ev }) as CommandBuffer[];
                        if (list == null || list.Length == 0) continue;
                        sb.Append("    ").Append(ev).Append(':');
                        foreach (CommandBuffer cb in list) sb.Append(" '").Append(cb.name).Append('\'');
                        sb.Append('\n');
                    }
                }
                else sb.Append("  (Camera.GetCommandBuffers not available: total ").Append(cam.commandBufferCount).Append(")\n");
                Debug.Log(sb.ToString());
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Local Clarity] Camera report failed: " + e.Message);
            }
        }
    }
}
