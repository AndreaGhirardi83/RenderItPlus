using System;
using ICities;
using UnityEngine;

namespace GTAO
{
    // The list of settings controls, written once and shown both in the game's Options (mod settings)
    // and in the R2 panel, so the two always match.
    public interface IControlSink
    {
        void Group(string title);
        void Check(string text, bool value, Action<bool> set);
        void Drop(string text, string[] items, int value, Action<int> set);
        // fmt: number format for the value shown next to the label (the R2 panel shows it, Options does not)
        void Slider(string text, float min, float max, float step, float value, string fmt, Action<float> set);
    }

    public static class GTAOControls
    {
        public static void Build(IControlSink c)
        {
            var s = GTAOSettings.Instance;
            Action save = () => s.MarkDirty();

            c.Group("General  (Alt+Shift+Z toggles the effect)");
            c.Check("Enabled", s.Enabled, v => { s.Enabled = v; save(); });
            // Ambient light only: the AO is subtracted from the ambient part of the game's light buffer (legacy deferred
            // + HDR, as Cities: Skylines renders), so the sun is never darkened. Off: multiplies the scene colour (also
            // darkens sunlit faces). Falls back to multiplying in the debug views or without HDR.
            c.Check("Darken only the ambient light (exact, needs HDR)", s.Mode == AOMode.AmbientOnly,
                v => { s.Mode = v ? AOMode.AmbientOnly : AOMode.Multiply; save(); });
            // Only with the option above: the ambient light that stays follows the normal maps (GTAOSettings.AmbientNormalMaps)
            c.Check("Normal-map relief in the ambient light (needs the option above)", s.AmbientNormalMaps, v => { s.AmbientNormalMaps = v; save(); });
            c.Drop("Quality", GTAOSettings.QualityNames, Mathf.Clamp(s.Quality, 0, 3), v => { s.Quality = v; save(); });
            c.Check("Half resolution (faster, slightly softer edges)", s.HalfResolution, v => { s.HalfResolution = v; save(); });

            // With Render It! Plus's Bounce light on, the bounce's own search replaces the wide layer wherever it is
            // applied: its settings then act only where the bounce fades out (beyond its distance fade; with the
            // default fades of both, nowhere) and on trees with a strength of their own ("AO on trees" between 0 and 1:
            // Bounce light is off there), and the contrast and the nearby bounced light below act on those trees alone.
            // The R2 panel is rebuilt when Bounce light is switched on or off (GTAOPanelHost).
            bool bounce = GTAOSettings.BounceLightActive;
            c.Group(bounce ? "Wide layer (beyond Bounce light, and trees with AO 0-1)" : "Wide layer (soft shading on facades): radius");
            c.Slider("Near radius (m)", 0.5f, 60f, 0.5f, s.Radius, "0.0", v => { s.Radius = v; save(); });
            c.Slider("Extra radius per km of distance (m)", 0f, 40f, 0.5f, s.RadiusPerKm, "0.0", v => { s.RadiusPerKm = v; save(); });
            c.Slider("Max radius on screen (pixels)", 32f, 2048f, 16f, s.MaxRadiusPixels, "0", v => { s.MaxRadiusPixels = v; save(); });
            c.Slider("Falloff at the edge of the radius", 0.1f, 1f, 0.05f, s.FalloffFraction, "0.00", v => { s.FalloffFraction = v; save(); });

            c.Group("Wide layer: look");
            c.Slider("Intensity", 0f, 1f, 0.05f, s.Intensity, "0.00", v => { s.Intensity = v; save(); });
            c.Slider(bounce ? "Contrast / exponent (only trees with AO 0-1)" : "Contrast / exponent", 0.5f, 4f, 0.1f, s.Power, "0.0",
                v => { s.Power = v; save(); });
            // Light bounced from the surrounding surfaces into the occluded directions (see GTAOSettings.MinAmbient)
            c.Slider(bounce ? "Nearby bounced light (only trees with AO 0-1)" : "Nearby bounced light", 0f, 0.6f, 0.05f, s.MinAmbient, "0.00",
                v => { s.MinAmbient = v; save(); });

            c.Group("Fine layer (contact shadows: cornices, sills, kerbs)");
            c.Check("Enabled", s.DetailEnabled, v => { s.DetailEnabled = v; save(); });
            c.Slider("Fine radius (m)", 0.2f, 2f, 0.05f, s.DetailRadius, "0.00", v => { s.DetailRadius = v; save(); });
            c.Slider("Fine intensity", 0f, 1f, 0.05f, s.DetailIntensity, "0.00", v => { s.DetailIntensity = v; save(); });
            c.Slider("Fine contrast", 0.5f, 4f, 0.1f, s.DetailPower, "0.0", v => { s.DetailPower = v; save(); });
            c.Slider("Fine max radius (pixels)", 8f, 128f, 4f, s.DetailMaxPixels, "0", v => { s.DetailMaxPixels = v; save(); });
            c.Slider("Fine steps", 1f, 8f, 1f, s.DetailSteps, "0", v => { s.DetailSteps = Mathf.RoundToInt(v); save(); });

            c.Group("Thin objects (poles, people, signs)");
            c.Check("Occlude as deep as wide (less halo behind)", s.ThinObjects,
                v => { s.ThinObjects = v; save(); });
            c.Slider("Thin object max width (m)", 0.5f, 8f, 0.25f, s.ThinMaxWidth, "0.00",
                v => { s.ThinMaxWidth = v; save(); });

            c.Group("Trees");
            c.Slider("AO on trees, relative to the rest", 0f, 1f, 0.05f, s.TreeIntensity, "0.00", v => { s.TreeIntensity = v; save(); });
            c.Slider("Tree detection threshold (check with 'Tree mask')", 0f, 1f, 0.01f, s.TreeThreshold, "0.00",
                v => { s.TreeThreshold = v; save(); });

            c.Group("Distance and blur");
            c.Slider("Fade start (m)", 100f, 8000f, 100f, s.FadeStart, "0", v => { s.FadeStart = v; save(); });
            c.Slider("Fade end (m)", 200f, 10000f, 100f, s.FadeEnd, "0", v => { s.FadeEnd = v; save(); });
            c.Check("Blur the wide layer (auto with accumulation)", s.Blur, v => { s.Blur = v; save(); });
            c.Check("Blur the contact layer too (softer contacts)", s.BlurFine,
                v => { s.BlurFine = v; save(); });
            c.Slider("Blur depth tolerance (%)", 0.5f, 10f, 0.5f, s.BlurDepthTolerancePercent, "0.0",
                v => { s.BlurDepthTolerancePercent = v; save(); });

            c.Group("Temporal accumulation (GTAO and Bounce light)");
            c.Check("Enabled (less noise, slight trail on movers)", s.TemporalEnabled,
                v => { s.TemporalEnabled = v; save(); });
            c.Slider("Frames to accumulate (still camera)", 2f, 32f, 1f, s.TemporalFrames, "0", v => { s.TemporalFrames = Mathf.RoundToInt(v); save(); });
            c.Check("Keep accumulating while moving", s.TemporalWhileMoving,
                v => { s.TemporalWhileMoving = v; save(); });
            c.Slider("Frames to accumulate (moving camera)", 2f, 16f, 1f, s.TemporalMovingFrames, "0",
                v => { s.TemporalMovingFrames = Mathf.RoundToInt(v); save(); });

            c.Group("Diagnostics (not saved)");
            c.Drop("Debug view", GTAOSettings.DebugNames, Mathf.Clamp((int)s.Debug, 0, GTAOSettings.DebugNames.Length - 1),
                v => { s.Debug = (DebugView)v; s.Touch(); });
        }
    }

    // Controls in the game's Options, through UIHelperBase
    public class OptionsSink : IControlSink
    {
        readonly UIHelperBase root;
        UIHelperBase group;

        public OptionsSink(UIHelperBase root) { this.root = root; }

        // Build always opens a group first; the root is only a fallback
        UIHelperBase G { get { return group ?? root; } }

        public void Group(string title) { group = root.AddGroup(title); }
        public void Check(string text, bool value, Action<bool> set) { G.AddCheckbox(text, value, v => set(v)); }
        public void Drop(string text, string[] items, int value, Action<int> set) { G.AddDropdown(text, items, value, v => set(v)); }
        public void Slider(string text, float min, float max, float step, float value, string fmt, Action<float> set)
        {
            G.AddSlider(text + " (" + min.ToString("0.##") + "-" + max.ToString("0.##") + ")", min, max, step, value, v => set(v));
        }
    }
}
