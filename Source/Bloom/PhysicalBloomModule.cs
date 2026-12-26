using System;
using System.Reflection;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

namespace PhysicalBloom
{
    // Shader loading and diagnostics
    public static class PhysicalBloomModule
    {
        public static Func<Shader> ShaderSource;   // set by Loading: the shader from the mod's bundle

        public static Shader LoadShader()
        {
            Shader shader = ShaderSource != null ? ShaderSource() : null;
            if (shader != null && shader.isSupported) return shader;
            Debug.LogError("[Physical Bloom] Shader missing or not supported by this GPU/API");
            return null;
        }

        // One-off report in output_log.txt: what the camera looks like and who else draws on it
        // (RealGlass, aerial perspective, AO...), so we know where the bloom sits in the frame.
        public static void LogCameraReport(Camera cam)
        {
            try
            {
                var sb = new StringBuilder();
                sb.Append("[Physical Bloom] Camera '").Append(cam.name).Append("', path ").Append(cam.actualRenderingPath)
                  .Append(", HDR ").Append(cam.allowHDR).Append(", colour space ").Append(QualitySettings.activeColorSpace)
                  .Append(", size ").Append(cam.pixelWidth).Append('x').Append(cam.pixelHeight)
                  .Append(", target ").Append(cam.targetTexture != null ? cam.targetTexture.format.ToString() : "screen").Append('\n');

                sb.Append("  Components in order (image effects run in this order after the command buffers):\n");
                foreach (MonoBehaviour mb in cam.GetComponents<MonoBehaviour>())
                {
                    if (mb == null) continue;
                    sb.Append("    ").Append(mb.GetType().FullName).Append(mb.enabled ? "" : " (disabled)");
                    // [ImageEffectOpaque] effects (e.g. fog, if marked so) run BEFORE our command buffer, the others after
                    MethodInfo ori = mb.GetType().GetMethod("OnRenderImage", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (ori != null)
                        sb.Append(ori.GetCustomAttributes(typeof(ImageEffectOpaque), true).Length > 0 ? " [image effect, opaque: before bloom]" : " [image effect: after bloom]");
                    sb.Append('\n');
                }

                sb.Append("  Command buffers per camera event:\n");
                foreach (CameraEvent ev in Enum.GetValues(typeof(CameraEvent)))
                {
                    CommandBuffer[] list = cam.GetCommandBuffers(ev);
                    if (list == null || list.Length == 0) continue;
                    sb.Append("    ").Append(ev).Append(':');
                    foreach (CommandBuffer cb in list) sb.Append(" '").Append(cb.name).Append('\'');
                    sb.Append('\n');
                }
                Debug.Log(sb.ToString());
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Physical Bloom] Camera report failed: " + e.Message);
            }
        }
    }
}
