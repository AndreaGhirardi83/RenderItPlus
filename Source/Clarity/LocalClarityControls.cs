using System;
using UnityEngine;

namespace LocalClarity
{
    // Where the controls are drawn: Render It! Plus's Extra tab (MainPanel.Extra.cs, ClaritySink).
    public interface IClarityControlSink
    {
        void Group(string title);
        void Check(string text, bool value, Action<bool> set);
        void Drop(string text, string[] items, int value, Action<int> set);
        // fmt: number format for the value shown next to the label
        void Slider(string text, float min, float max, float step, float value, string fmt, Action<float> set);
        void Button(string text, Action click);
    }

    // The list of settings controls (from the former separate mod, where several UIs shared it).
    public static class LocalClarityControls
    {
        public static void Build(IClarityControlSink c)
        {
            LocalClaritySettings s = LocalClaritySettings.Instance;
            Action save = () => s.Save();

            c.Group("Clarity");
            c.Check("Enabled", s.Enabled, v => { s.Enabled = v; save(); });
            c.Slider("Local contrast (negative = softer)", LocalClaritySettings.GainMin, LocalClaritySettings.GainMax, 0.01f, s.LocalContrast, "0.00",
                v => { s.LocalContrast = v; save(); });
            c.Slider("Large-scale contrast (whole facades and blocks)", LocalClaritySettings.GainMin, LocalClaritySettings.GainMax, 0.01f, s.LargeContrast, "0.00",
                v => { s.LargeContrast = v; save(); });
            c.Slider("Texture (fine detail; negative = softer)", LocalClaritySettings.GainMin, LocalClaritySettings.GainMax, 0.01f, s.Texture, "0.00",
                v => { s.Texture = v; save(); });
            c.Slider("Radius (pixels at 1080p)", LocalClaritySettings.RadiusMin, LocalClaritySettings.RadiusMax, 1f, s.Radius, "0",
                v => { s.Radius = v; save(); });
            c.Slider("Edge threshold (stops; lower = fewer halos)", LocalClaritySettings.EdgeMin, LocalClaritySettings.EdgeMax, 0.05f, s.EdgeThreshold, "0.00",
                v => { s.EdgeThreshold = v; save(); });
            c.Slider("Highlight detail (sunlit facades flattened by the tonemapper)", 0f, 1f, 0.05f, s.HighlightDetail, "0.00",
                v => { s.HighlightDetail = v; save(); });
            c.Slider("Shadow protection", 0f, 1f, 0.05f, s.ShadowProtection, "0.00",
                v => { s.ShadowProtection = v; save(); });

            c.Group("Distance (near values above, far values here)");
            c.Check("Distance fade", s.DistanceFade, v => { s.DistanceFade = v; save(); });
            c.Slider("Far local contrast (negative = softer)", LocalClaritySettings.GainMin, LocalClaritySettings.GainMax, 0.01f, s.FarLocalContrast, "0.00",
                v => { s.FarLocalContrast = v; save(); });
            c.Slider("Far texture (negative = softer)", LocalClaritySettings.GainMin, LocalClaritySettings.GainMax, 0.01f, s.FarTexture, "0.00",
                v => { s.FarTexture = v; save(); });
            c.Slider("Fade start (m)", 0f, LocalClaritySettings.FadeMax, 50f, s.FadeStart, "0", v => { s.FadeStart = v; save(); });
            c.Slider("Fade end (m)", 0f, LocalClaritySettings.FadeMax, 50f, s.FadeEnd, "0", v => { s.FadeEnd = v; save(); });
            c.Drop("Depth orientation (Weight view: the far city must turn blue)", LocalClaritySettings.OrientationNames,
                Mathf.Clamp((int)s.DepthOrientation, 0, LocalClaritySettings.OrientationNames.Length - 1),
                v => { s.DepthOrientation = (DepthOrientation)v; save(); });

            c.Group("Diagnostics (not saved)");
            c.Drop("Debug view", LocalClaritySettings.DebugNames, Mathf.Clamp((int)s.View, 0, LocalClaritySettings.DebugNames.Length - 1),
                v => { s.View = (ClarityDebugView)v; });
            c.Button("Reset to defaults", () => s.ResetToDefaults());
        }
    }
}
