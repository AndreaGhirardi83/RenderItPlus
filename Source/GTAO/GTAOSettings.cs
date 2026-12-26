using System;
using System.IO;
using System.Xml.Serialization;
using ColossalFramework.IO;
using UnityEngine;

namespace GTAO
{
    public enum AOMode
    {
        // Multiplies the scene colour after opaque objects and before fog, transparent objects and the UI.
        // Also darkens direct sunlight: only a fallback when "ambient light only" is not possible.
        Multiply = 0,
        // Ambient only (default): subtracts the occluded part of the ambient light from the light buffer before
        // the final pass, so the sun is never darkened. Legacy deferred + HDR only (as Cities: Skylines renders);
        // otherwise falls back to Multiply (written to the log).
        AmbientOnly = 1
    }

    // Not saved, so the values can be renumbered freely (DebugNames follows this order)
    public enum DebugView
    {
        Off = 0,
        AOOnly = 1,     // AO only, in greyscale
        Normals = 2,    // normals used by the AO (flat surfaces must look smooth)
        TreeMask = 3,   // AO with detected trees tinted red (to tune the threshold)
        Thin = 4,       // AO with the objects treated as thin tinted red
        // "Darken only the ambient light" taking away exactly half of the ambient light it computes, everywhere:
        // compared with the AO off (same view, no grading), surfaces in shadow must be exactly half as bright.
        // Brighter: the game adds ambient light this AO does not know about; darker: it takes away too much.
        // Needs legacy deferred + HDR (otherwise it draws nothing), in any AO mode. Turn Render It! Plus's bounce light
        // off: during the check it takes away ambient light by itself too, and adds its own. Compare plain surfaces: on
        // normal maps and trees "Normal-map relief in the ambient light" changes the light by itself.
        AmbientCheck = 5
    }

    public class GTAOSettings
    {
        // Field names are the keys of GTAO.xml: do not rename them, or saved settings are lost.

        public bool Enabled = true;
        // Ambient only by default (exact, never darkens the sun; less clipping in game). Without HDR it multiplies.
        public AOMode Mode = AOMode.AmbientOnly;

        // Quality: slices (directions) and steps per side. 0 = low, 1 = medium, 2 = high, 3 = ultra
        public int Quality = 1;
        // Half resolution: about 3-4x faster, edges slightly softer (bilateral upsampling)
        public bool HalfResolution = true;

        // WIDE layer: soft, diffuse shading on facades, courtyards and building bases.
        // World radius: Radius metres up close, plus RadiusPerKm metres per km of distance from the camera,
        // so that the AO stays visible on buildings from afar instead of vanishing.
        // 40 m reaches the buildings across a street (ray-traced test: shaded facades error 38% -> 23% vs 12 m).
        public float Radius = 40f;
        public float RadiusPerKm = 6f;
        // Radius limit on screen (full-resolution pixels): keeps the cost under control up close
        public float MaxRadiusPixels = 1536f;
        // Last part of the radius over which occlusion fades out (avoids halos behind objects)
        public float FalloffFraction = 0.4f;

        public float Intensity = 1f;
        // Light bounced from the surrounding surfaces (0 = none; the XML key keeps its old name MinAmbient).
        // The game computes no bounced light, so the directions the AO finds blocked would be black. Physically they see
        // the surfaces that block them, lit by the sun and the sky: if those send k times the open ambient light, the
        // ambient a point receives is V + (1 - V) k, with V the visible sky (the AO). That is exactly ao = k + (1 - k) ao:
        // it lightens in proportion to how much is blocked (+0.04 where the AO is 0.9, +0.36 where it is 0.1), and open
        // surfaces are untouched. It replaced the GTAO paper's multi-bounce formula, which models only light bouncing
        // inside a cavity of one colour under the sky (no sunlit walls): in the same tests it could not get below an
        // error of 0.35 even with albedo 0.95. Path-traced tests with
        // real bounces (crossroads and street, sun at 35 deg, light walls 0.5 and dark walls 0.15): in shaded corners,
        // wall bases and under overhangs the log error drops from 0.79 (0) and 0.44 (0.15) to 0.23 at 0.40; open areas
        // improve slightly too. Best values: 0.35-0.40 with dark materials, 0.50-0.60 with light ones.
        public float MinAmbient = 0.40f;
        public float Power = 1.4f;

        // Fade with distance (m): beyond FadeEnd there is no AO and almost no GPU work
        public float FadeStart = 1500f;
        public float FadeEnd = 4000f;

        public bool Blur = true;
        // Blur the fine (contact) layer too: off by default, it keeps contact shadows sharp on the objects
        public bool BlurFine = false;
        // Depth tolerance of the blur, as a percentage of the distance
        public float BlurDepthTolerancePercent = 2f;

        // Trees: AO strength relative to everything else (1 = same, 0 = no AO on trees).
        // Detected by the specular power (alpha of the game's normals) below the threshold.
        // Needs CS1's legacy deferred rendering; otherwise it has no effect.
        public float TreeIntensity = 0.5f;
        public float TreeThreshold = 0.4f;

        // "Normal-map relief in the ambient light", with "Darken only the ambient light" in legacy deferred: the ambient
        // light follows the normal maps, the right way up, on every opaque surface. Without it the game adds it by the
        // per-vertex normal and the AO takes it away by the per-pixel one: where little of it stays the relief comes out
        // upside down. While the city camera draws, the game's three ambient colours are one and the AO's pass puts the
        // real ambient light in their place (GTAOBehaviour.OnPreRender; GTAO.shader, fragAmbientLegacy). Trees (found by
        // TreeThreshold) get the mean of the ambient on the two faces of a leaf: the game bends their normals upwards.
        public bool AmbientNormalMaps = true;

        // Thin objects (poles, people, signs): their width is measured from the depth buffer and they occlude
        // only as deep as they are wide, instead of leaving GTAO halos and streaks.
        public bool ThinObjects = true;
        // Objects narrower than this (m) are treated as thin
        public float ThinMaxWidth = 3f;

        // FINE layer: sharp contact shadows (cornices, sills, kerbs). Fixed radius in metres, multiplied
        // with the wide layer. Costs DetailSteps extra samples per side and direction, all close by.
        public bool DetailEnabled = true;
        public float DetailRadius = 1.25f;
        public float DetailMaxPixels = 80f;
        public int DetailSteps = 4;
        public float DetailIntensity = 0.6f;
        public float DetailPower = 1.0f;

        // Temporal accumulation: removes noise over TemporalFrames frames with a still camera (8 frames = about
        // 0.5 s at 15 fps). With TemporalWhileMoving the previous frames are reprojected (moved to where the camera
        // now sees them) and accumulation goes on while the camera moves, over at most TemporalMovingFrames frames.
        // Grey-cubes test with a moving camera and a car: frame-to-frame shimmer 0.85% -> 0.23% with 4 frames
        // (0.16% with 8), but a short trail behind moving objects and a slight lag of the AO (low-frequency
        // error 0.31% -> 0.43% with 4 frames, 0.63% with 8): 4 is the compromise. Off: it restarts at every move.
        // With it the blur (Blur) works everywhere while the camera moves; with a still camera only where few frames
        // are accumulated (it fades out as they come in, and stays on pixels that restart behind moving objects).
        public bool TemporalEnabled = false;
        public int TemporalFrames = 8;
        public bool TemporalWhileMoving = true;
        public int TemporalMovingFrames = 4;

        // Removed settings (old XML keys are simply ignored when loading). On 2026-12-10:
        // - the "visibility bitmask" algorithm and its thickness (thin objects measure real widths instead);
        // - direction-weighted AO (no visible gain) and the far field (blocky in game; a smooth version is kept
        //   in test-cubi/far-field);
        // - the sun-aware weighting of the multiply mode (SunAware, AmbientToSun): superseded by "ambient light
        //   only", which never darkens the sun;
        // - game normals for the AO (NormalSource, GameNormalsFlipY: false AO on flat ground from normal maps),
        //   the extra wide blur (WideSmooth: hurt against ray tracing) and the deferred-shading path (CS1 uses
        //   legacy deferred);
        // - the multi-bounce formula (MultiBounce, Albedo, 2026-12-11): MinAmbient does the same job and is closer to
        //   path tracing with real bounces.

        // Settings file revision: files saved before revision 2 are reset once to the recommended values
        public int SettingsRevision = 0;
        const int CurrentRevision = 10;

        // Diagnostics (not saved)
        [XmlIgnore] public DebugView Debug = DebugView.Off;

        // Set every frame by Render It! Plus's bounce light (Extras/BounceLight.cs) while it is drawing. The AO then
        // computes its wide layer only where the bounce light is not fully applied (its search finds the far
        // occluders), with exponent 1, and MinAmbient is not used (the real bounced light replaces what it stood in
        // for). Trees with a strength of their own (TreeIntensity between 0 and 1), where the bounce light is off, keep the
        // wide layer, with Power and MinAmbient (GTAOBehaviour.TreesKeepWide). The saved values are kept.
        public static bool BounceLightActive;
        // Also set by the bounce light every frame: where its distance fade starts and ends (m), the weight the bounce has at
        // each depth, which the AO's wide layer leaves to it (GTAO.shader, BounceWeight; its intensity scales only the light
        // it sends back). The AO skips its wide layer entirely when they cover its own fade
        // (GTAOBehaviour.BounceCoversAll) and no tree needs it.
        public static float BounceLightFadeStart, BounceLightFadeEnd;
        // Set by the bounce light every frame, before this AO's OnPreCull: this frame it draws its light and its share
        // at full resolution (_RIPBL_Share) for the "ambient light only" pass to apply, and does not add its light
        // itself. The decision is the bounce light's own, taken once per frame from these settings: that pass reads
        // the texture only while this is set. If Enabled, Mode or Debug change between that decision and this AO's
        // OnPreCull, the frame of the change is drawn without the bounce, or with the ambient taken away by both.
        public static bool BounceLightForAO;

        // Set by Render It! Plus's dynamic resolution: rows of pixels the camera renders in the width of one column
        // (1 = square pixels, 2 to 4 with its extra rows).
        public static int RowsPerColumn = 1;

        public static readonly string[] DebugNames =
        {
            "Off", "AO only", "Normals used by the AO", "Tree mask (red)", "Thin objects (red)", "Ambient check (half removed)"
        };

        // Changes on every settings change
        [XmlIgnore] public int Version;

        public static readonly string[] QualityNames =
            { "Low (2 directions x 4 steps)", "Medium (3 x 6)", "High (4 x 8)", "Ultra (6 x 12)" };
        static readonly int[] QualitySlices = { 2, 3, 4, 6 };
        static readonly int[] QualitySteps = { 4, 6, 8, 12 };

        public int Slices { get { return QualitySlices[Mathf.Clamp(Quality, 0, 3)]; } }
        public int Steps { get { return QualitySteps[Mathf.Clamp(Quality, 0, 3)]; } }

        // ---------------------------------------------------------------

        static GTAOSettings instance;
        // Built once, on first use inside the try blocks below: creating an XmlSerializer is slow (it generates code)
        static XmlSerializer serializer;
        static XmlSerializer Serializer { get { return serializer ?? (serializer = new XmlSerializer(typeof(GTAOSettings))); } }
        public static GTAOSettings Instance
        {
            get
            {
                if (instance == null) instance = Load();
                return instance;
            }
        }

        static string FilePath
        {
            get { return Path.Combine(DataLocation.localApplicationData, "GTAO.xml"); }
        }

        static GTAOSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    GTAOSettings loaded;
                    using (var reader = new StreamReader(FilePath))
                        loaded = (GTAOSettings)Serializer.Deserialize(reader);
                    int rev = loaded.SettingsRevision;
                    if (rev >= 2 && rev < CurrentRevision)
                    {
                        // Once only: values re-tuned against ray-traced test scenes with the sun (street with
                        // props and crossroads). Only these values change; every other setting is kept.
                        if (rev <= 3)
                        {
                            // Revision 4: softer contact line at the base of walls
                            loaded.DetailIntensity = 0.6f;
                            loaded.DetailRadius = 1.25f;
                            loaded.DetailMaxPixels = 80f;
                        }
                        // Revision 5: the horizon fix makes the AO stronger by itself, so the wide contrast
                        // goes back from 2.0 (which compensated) to 1.4. A contrast the user changed is kept.
                        if (rev <= 4 && (rev <= 3 || Mathf.Abs(loaded.Power - 2.0f) < 0.01f)) loaded.Power = 1.4f;
                        // Revision 6: sharper blur (users found it spread the AO onto objects): fine layer
                        // unblurred, depth tolerance 3% -> 2% if it was the default.
                        if (rev <= 5)
                        {
                            loaded.BlurFine = false;
                            if (Mathf.Abs(loaded.BlurDepthTolerancePercent - 3f) < 0.01f) loaded.BlurDepthTolerancePercent = 2f;
                        }
                        // (Revision 7 switched the AO to geometric normals: now the only option.)
                        // Revision 8: "ambient light only" now also works in legacy deferred (Cities: Skylines): on
                        if (rev <= 7) loaded.Mode = AOMode.AmbientOnly;
                        // Revision 9: minimum ambient light in corners (value closest to ray tracing)
                        if (rev <= 8) loaded.MinAmbient = 0.15f;
                        // Revision 10: minimum ambient re-tuned against path tracing with bounced light (0.15 -> 0.40),
                        // only if it was still the old default
                        if (rev <= 9 && Mathf.Abs(loaded.MinAmbient - 0.15f) < 0.001f) loaded.MinAmbient = 0.40f;
                        loaded.SettingsRevision = CurrentRevision;
                        loaded.Save();
                        UnityEngine.Debug.Log("[GTAO] Settings updated from revision " + rev + " (re-tuned against ray tracing)");
                    }
                    if (loaded.SettingsRevision < CurrentRevision)
                    {
                        // Files older than revision 2 (before the fine layer): reset once to the recommended
                        // values and overwrite the file.
                        bool enabled = loaded.Enabled;
                        loaded = new GTAOSettings { SettingsRevision = CurrentRevision, Enabled = enabled };
                        loaded.Save();
                        UnityEngine.Debug.Log("[GTAO] Settings reset to the recommended values (wide + fine layers)");
                    }
                    return loaded;
                }
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning("[GTAO] Could not read the settings: " + e.Message);
            }
            return new GTAOSettings { SettingsRevision = CurrentRevision };
        }

        // Diagnostics-only changes bump Version without writing the file
        public void Touch() { Version++; }

        // Private and static members are never serialised
        bool dirty;
        float dirtySince;

        // A change from a slider or checkbox: applied at once, written to disk a moment later (see SaveIfDirty),
        // so dragging a slider does not write the XML file on every tick.
        // True while a GTAOBehaviour ticks SaveIfDirty every frame; otherwise (main menu) write at once.
        public static bool HasTicker;

        public void MarkDirty()
        {
            Version++;
            if (!HasTicker) { Write(); return; }
            dirty = true;
            dirtySince = Time.realtimeSinceStartup;
        }

        // Called once per frame: one comparison when nothing changed.
        public void SaveIfDirty(bool now = false)
        {
            if (dirty && (now || Time.realtimeSinceStartup - dirtySince > 1f)) Write();
        }

        public void Save()
        {
            Version++;
            Write();
        }

        void Write()
        {
            dirty = false;
            try
            {
                using (var writer = new StreamWriter(FilePath))
                    Serializer.Serialize(writer, this);
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning("[GTAO] Could not save the settings: " + e.Message);
            }
        }
    }
}
