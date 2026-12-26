using System;
using UnityEngine;

namespace PhysicalBloom
{
    // Where the controls are drawn (the Extra tab of the panel)
    public interface IBloomControlSink
    {
        void Group(string title);
        void Check(string text, bool value, Action<bool> set);
        void Drop(string text, string[] items, int value, Action<int> set);
        // def: the default value (shown next to the bar); fmt: number format for the value shown next to the label
        void Slider(string text, float min, float max, float step, float value, float def, string fmt, Action<float> set);
        void Button(string text, Action click);
    }

    // The list of settings controls
    public static class PhysicalBloomControls
    {
        public static void Build(IBloomControlSink c)
        {
            PhysicalBloomSettings s = PhysicalBloomSettings.Instance;
            PhysicalBloomSettings d = new PhysicalBloomSettings();   // defaults (shown next to the sliders)
            Action save = () => s.Save();

            c.Group("Lens bloom");
            c.Check("Enabled", s.Enabled, v => { s.Enabled = v; save(); });
            c.Check("Turn off the game's bloom (untick to compare)", s.DisableGameBloom, v => { s.DisableGameBloom = v; save(); });
            c.Slider("Intensity (fraction of light scattered; real lens about 0.025)", 0f, PhysicalBloomSettings.IntensityMax, 0.005f, s.Intensity, d.Intensity, "0.000",
                v => { s.Intensity = v; save(); });
            c.Slider("Tail (1 = real lens; lower = tighter glow)", PhysicalBloomSettings.TailMin, PhysicalBloomSettings.TailMax, 0.01f, s.Tail, d.Tail, "0.00", v => { s.Tail = v; save(); });
            c.Slider("Upsampling radius", PhysicalBloomSettings.RadiusMin, PhysicalBloomSettings.RadiusMax, 0.05f, s.Radius, d.Radius, "0.00", v => { s.Radius = v; save(); });
            c.Drop("Quality", PhysicalBloomSettings.QualityNames, Mathf.Clamp(s.Quality, 0, 2), v => { s.Quality = v; save(); });

            c.Group("What enters the bloom");
            c.Slider("Highlight expansion (1 = off; gives sun reflections the brightness the game lacks)", PhysicalBloomSettings.ExpansionMin, PhysicalBloomSettings.ExpansionMax, 0.05f,
                s.HighlightExpansion, d.HighlightExpansion, "0.00", v => { s.HighlightExpansion = v; save(); });
            c.Slider("Expansion starts at luminance", PhysicalBloomSettings.HighStartMin, PhysicalBloomSettings.HighStartMax, 0.05f,
                s.HighlightStart, d.HighlightStart, "0.00", v => { s.HighlightStart = v; save(); });
            c.Slider("Max luminance (caps sun reflections on glass and water)", PhysicalBloomSettings.MaxLumMin, PhysicalBloomSettings.MaxLumMax, 1f, s.MaxLuminance, d.MaxLuminance, "0",
                v => { s.MaxLuminance = v; save(); });
            c.Slider("Threshold (0 = physical; above 0 = classic additive look)", 0f, PhysicalBloomSettings.ThresholdMax, 0.05f, s.Threshold, d.Threshold, "0.00",
                v => { s.Threshold = v; save(); });
            c.Slider("Threshold soft knee", PhysicalBloomSettings.KneeMin, PhysicalBloomSettings.KneeMax, 0.05f, s.SoftKnee, d.SoftKnee, "0.00", v => { s.SoftKnee = v; save(); });
            c.Slider("Glint focus (small reflections glow from one point; 0 = off)", 0f, 1f, 0.05f, s.BloomFocus, d.BloomFocus, "0.00",
                v => { s.BloomFocus = v; save(); });
            c.Check("Sun reflections only where the sun reaches (no expansion or spikes in the shade, by day)", s.SunlitOnly,
                v => { s.SunlitOnly = v; save(); });

            c.Group("Diffraction spikes (very bright points only)");
            c.Check("Spikes", s.SpikesEnabled, v => { s.SpikesEnabled = v; save(); });
            c.Slider("Spike intensity (real lens: 0.08 at f/8, 0.16 at f/16)", 0f, PhysicalBloomSettings.SpikeIntensityMax, 0.005f, s.SpikeIntensity, d.SpikeIntensity, "0.000", v => { s.SpikeIntensity = v; save(); });
            c.Slider("Spike threshold (lower = more glints make rays)", PhysicalBloomSettings.SpikeThresholdMin, PhysicalBloomSettings.SpikeThresholdMax, 0.5f,
                s.SpikeThreshold, d.SpikeThreshold, "0.0", v => { s.SpikeThreshold = v; save(); });
            c.Drop("Number of rays", PhysicalBloomSettings.SpikeCountNames, Mathf.Max(0, Array.IndexOf(PhysicalBloomSettings.SpikeCounts, s.SpikeCount)),
                v => { s.SpikeCount = PhysicalBloomSettings.SpikeCounts[Mathf.Clamp(v, 0, PhysicalBloomSettings.SpikeCounts.Length - 1)]; save(); });
            c.Slider("Rotation (degrees)", 0f, 180f, 1f, s.SpikeRotation, d.SpikeRotation, "0", v => { s.SpikeRotation = v; save(); });
            c.Slider("Length (1 = real lens: small glints short rays)", PhysicalBloomSettings.SpikeLengthMin, PhysicalBloomSettings.SpikeLengthMax, 0.05f, s.SpikeLength, d.SpikeLength, "0.00", v => { s.SpikeLength = v; save(); });
            c.Slider("Colour fringes (1 = real lens)", 0f, 1f, 0.05f, s.SpikeColour, d.SpikeColour, "0.00", v => { s.SpikeColour = v; save(); });
            c.Slider("Glint focus (rays start from one point; 0 = off)", 0f, 1f, 0.05f, s.SpikeFocus, d.SpikeFocus, "0.00",
                v => { s.SpikeFocus = v; save(); });
            c.Check("Thin rays (half screen resolution, more GPU)", s.SpikeThin, v => { s.SpikeThin = v; save(); });

            c.Group("Diagnostics (not saved)");
            c.Drop("Debug view", PhysicalBloomSettings.DebugNames, Mathf.Clamp((int)s.View, 0, PhysicalBloomSettings.DebugNames.Length - 1),
                v => { s.View = (BloomDebugView)v; });
            c.Button("Swap with the other set (in use: set " + s.ActiveSet + ")", () => s.SwapSets());
            c.Button("Reset this set to defaults", () => s.ResetToDefaults());
        }
    }
}
