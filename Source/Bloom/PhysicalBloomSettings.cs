using System;
using System.IO;
using System.Reflection;
using System.Xml.Serialization;
using ColossalFramework.IO;
using UnityEngine;

namespace PhysicalBloom
{
    public enum BloomDebugView
    {
        Off = 0,
        BloomOnly = 1,   // the bloom layer alone
        Input = 2,       // what enters the bloom (after expansion, the luminance cap and the threshold)
        Luminance = 3,   // scene luminance before tonemapping, in false colour
        Spikes = 4       // the diffraction spikes alone
    }

    // Field names are the keys of PhysicalBloom.xml: do not rename them, or saved settings are lost.
    public class PhysicalBloomSettings
    {
        public bool Enabled = true;

        // Fraction of the light that the lens scatters around (energy conserving). The defaults of the lens
        // (Intensity, Tail, spike intensity, length and colour) come from a simulated real camera lens (exact
        // diffraction of a 6-blade aperture at f/8 plus the scattering of its glass surfaces, about 2-3 %)
        // compared with this effect on a 4K test scene.
        public float Intensity = 0.025f;

        // Weight ratio from one octave of size on screen to the next, wider one. 1 = the same light in every
        // octave, as the scattering of a real lens (brightness ~ 1/r^2); lower = tighter glow. The total is
        // fixed by Intensity, so this changes the shape, not the amount.
        public float Tail = 1.0f;

        // 0 = physical: everything scatters a little and only very bright sources show a visible halo.
        // Above 0 only what is brighter than the threshold scatters, added on top (the classic "game" look).
        public float Threshold = 0f;
        public float SoftKnee = 0.5f;

        // Luminance cap of what enters the bloom (the scene pixel itself is not capped). Stops single
        // pixels of sun reflected by glass or water from flashing huge halos while the camera moves.
        public float MaxLuminance = 80f;

        // Upsampling radius, in texels of the smaller level (1 = standard tent; above 1.5 the taps leave gaps)
        public float Radius = 1f;

        // Highlight expansion (bloom input only): above HighlightStart, luminance grows as a power with this
        // exponent, giving back the range that the game's lighting lacks. 1 = off.
        // (Start and exponent depend on how bright the game draws its highlights, not on the lens: these are
        // the values tuned in game.)
        public float HighlightStart = 2.35f;
        public float HighlightExpansion = 2.2f;

        // Glint focus: the light of a small isolated bright spot (a sun reflection spread over a whole low-poly car
        // window) is gathered into its brightest point before it spreads. 0 = off, 1 = all of it.
        public float BloomFocus = 0.75f;

        // Highlight expansion and spike sources only as far as the sun reaches, by day (the sun's shadow mask): a
        // sun reflection cannot be in the shade, but the game draws some there (car windows, through Real Glass).
        // What the game draws in the shade keeps its own brightness and still glows; at dusk and at night nothing changes.
        public bool SunlitOnly = true;

        // Diffraction spikes: rays from very bright points only (sun reflections on glass, water, metal)
        public bool SpikesEnabled = true;
        // Fraction of the light of a glint that goes into the rays (the rays carry exactly that much). About
        // 0.08 for a real lens at f/8 (with the glint focus on), twice as much at f/16.
        public float SpikeIntensity = 0.08f;
        // Luminance (after the highlight expansion, averaged over about 4x4 pixels at 4K) above which a glint
        // makes rays; what passes keeps all its light (the threshold only selects)
        public float SpikeThreshold = 25f;
        // Number of rays: 4 (two struts), 6 or 8 (aperture blades)
        public int SpikeCount = 6;
        public float SpikeRotation = 15f;    // degrees
        // Reach of the rays: 1 = brightness ~ 1/r^2 along the ray (small glints short rays, only big bright
        // sources long ones); higher = the light reaches further out
        public float SpikeLength = 1f;
        public float SpikeColour = 1f;       // colour fringes along the rays: 1 = real (diffraction ~ wavelength), 0 = white
        // Rays start from one point of a small bright spot instead of from its whole area (thinner rays)
        public float SpikeFocus = 1f;
        // Rays drawn at half the screen resolution (up to 2048 px wide) instead of a 1024-wide texture:
        // thinner, sharper rays at 4K, more GPU work. No effect at 1080p or below.
        public bool SpikeThin = true;

        // Width of the base level: 0 = 512 (fast), 1 = 1024, 2 = 2048 (sharper small highlights)
        public int Quality = 1;

        // Turn off the game's own bloom while this one is on (it would otherwise be applied on top)
        public bool DisableGameBloom = true;

        // Format revision of the settings file, for one-off migrations in Load() when a setting changes meaning.
        // (Revisions 2 and 3 reset Intensity and the spike profile; those migrations were removed.)
        // 4: no Karis average and spikes with all the glint's light: the lens values go to the new defaults.
        // (A file without this element loads as the current revision: every file written since revision 2 has it.)
        public const int CurrentRevision = 4;
        public int SettingsRevision = CurrentRevision;

        // Which of the two sets this is (see SwapSets): shown on the swap button, so the user knows which is in use
        public int ActiveSet = 1;

        // Diagnostics (not saved, back to default on Reset)
        [XmlIgnore] public BloomDebugView View = BloomDebugView.Off;

        // Limits shared by the controls and by Sanitize()
        public const float HighStartMin = 0.25f, HighStartMax = 8f, ExpansionMin = 1f, ExpansionMax = 4f;
        public const float SpikeIntensityMax = 1f, SpikeThresholdMin = 0.5f, SpikeThresholdMax = 64f, SpikeLengthMin = 0.25f, SpikeLengthMax = 3f;
        public static readonly int[] SpikeCounts = { 4, 6, 8 };
        public static readonly string[] SpikeCountNames = { "4 rays", "6 rays", "8 rays" };
        public const float IntensityMax = 0.5f, TailMin = 0.3f, TailMax = 1.2f, ThresholdMax = 10f;
        public const float KneeMin = 0.05f, KneeMax = 1f, MaxLumMin = 4f, MaxLumMax = 1000f, RadiusMin = 0.5f, RadiusMax = 1.5f;

        public static readonly string[] QualityNames = { "Fast (512 px base)", "Normal (1024 px base)", "High (2048 px base)" };
        static readonly int[] QualityWidths = { 512, 1024, 2048 };
        public int BaseWidth { get { return QualityWidths[Mathf.Clamp(Quality, 0, 2)]; } }

        public static readonly string[] DebugNames = { "Off", "Bloom only", "Bloom input (what spreads)",
            "Scene luminance (false colour)",   // short: Render It! Plus has a 320 px list; the colours are in the README
            "Diffraction spikes only" };

        // ---------------------------------------------------------------

        static PhysicalBloomSettings instance;
        public static PhysicalBloomSettings Instance
        {
            get
            {
                if (instance == null) instance = Load();
                return instance;
            }
        }

        const string FileName = "PhysicalBloom.xml";

        static string FilePath
        {
            get { return Path.Combine(DataLocation.localApplicationData, FileName); }
        }

        // The other set of values, swapped in and out by SwapSets()
        static string OtherPath
        {
            get { return Path.Combine(DataLocation.localApplicationData, Path.GetFileNameWithoutExtension(FileName) + "-other-set.xml"); }
        }

        static XmlSerializer serializer;
        static XmlSerializer Serializer
        {
            get { return serializer ?? (serializer = new XmlSerializer(typeof(PhysicalBloomSettings))); }
        }

        // Reads a settings file; null if it is missing or unreadable
        static PhysicalBloomSettings Read(string file)
        {
            try
            {
                // (only the temporary file: the game stopped between deleting the old file and renaming the new one)
                string path = File.Exists(file) ? file : File.Exists(file + ".tmp") ? file + ".tmp" : null;
                if (path == null) return null;
                using (var reader = new StreamReader(path))
                    return (PhysicalBloomSettings)Serializer.Deserialize(reader);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Physical Bloom] Could not read " + Path.GetFileName(file) + ": " + e.Message);
                return null;
            }
        }

        // Written to a temporary file first, then swapped in: a crash while writing cannot leave a half file
        static bool writeFailed;   // the warning is logged once per run of failures, not at every retry

        static bool Write(PhysicalBloomSettings s, string file)
        {
            string tmp = file + ".tmp";
            try
            {
                using (var writer = new StreamWriter(tmp))
                    Serializer.Serialize(writer, s);
                if (File.Exists(file)) File.Delete(file);
                File.Move(tmp, file);
                writeFailed = false;
                return true;
            }
            catch (Exception e)
            {
                if (!writeFailed) Debug.LogWarning("[Physical Bloom] Could not save " + Path.GetFileName(file) + ": " + e.Message);
                writeFailed = true;
                return false;
            }
        }

        // Every public field, the diagnostics included, so a setting added later cannot be forgotten here
        void CopyFrom(PhysicalBloomSettings src)
        {
            foreach (FieldInfo f in typeof(PhysicalBloomSettings).GetFields(BindingFlags.Public | BindingFlags.Instance))
                f.SetValue(this, f.GetValue(src));
        }

        static PhysicalBloomSettings Load()
        {
            // Nothing read: the user's file is damaged, or there was no file in the mod's Defaults folder to create it
            // from (see ShippedDefaults). Off until turned on.
            PhysicalBloomSettings s = Read(FilePath) ?? new PhysicalBloomSettings { Enabled = false };
            if (s.SettingsRevision < 4)
            {
                // The values in use are kept, untouched, as the other set, to compare them with the new ones
                if (!File.Exists(OtherPath))
                {
                    var mine = new PhysicalBloomSettings();
                    mine.CopyFrom(s);
                    mine.SettingsRevision = CurrentRevision;
                    mine.ActiveSet = 2;
                    mine.Sanitize();
                    Write(mine, OtherPath);
                }
                // Revision 4: the bloom no longer loses most of a small glint's light and the spikes keep all of
                // it, so the old lens values would be far too strong; the game-dependent ones are kept
                var d = new PhysicalBloomSettings();
                s.Intensity = d.Intensity; s.Tail = d.Tail;
                s.SpikeIntensity = d.SpikeIntensity; s.SpikeColour = d.SpikeColour;
            }
            if (s.SettingsRevision < CurrentRevision)
            {
                s.SettingsRevision = CurrentRevision;
                s.Save();
            }
            s.Sanitize();
            return s;
        }

        static float Fix(float v, float min, float max, float fallback)
        {
            if (float.IsNaN(v) || float.IsInfinity(v)) return fallback;
            return Mathf.Clamp(v, min, max);
        }

        // Values edited by hand in the XML (or NaN) are brought back into the ranges of the controls
        void Sanitize()
        {
            var d = new PhysicalBloomSettings();
            Intensity = Fix(Intensity, 0f, IntensityMax, d.Intensity);
            Tail = Fix(Tail, TailMin, TailMax, d.Tail);
            Threshold = Fix(Threshold, 0f, ThresholdMax, d.Threshold);
            SoftKnee = Fix(SoftKnee, KneeMin, KneeMax, d.SoftKnee);
            MaxLuminance = Fix(MaxLuminance, MaxLumMin, MaxLumMax, d.MaxLuminance);
            Radius = Fix(Radius, RadiusMin, RadiusMax, d.Radius);
            HighlightStart = Fix(HighlightStart, HighStartMin, HighStartMax, d.HighlightStart);
            HighlightExpansion = Fix(HighlightExpansion, ExpansionMin, ExpansionMax, d.HighlightExpansion);
            SpikeIntensity = Fix(SpikeIntensity, 0f, SpikeIntensityMax, d.SpikeIntensity);
            SpikeThreshold = Fix(SpikeThreshold, SpikeThresholdMin, SpikeThresholdMax, d.SpikeThreshold);
            SpikeRotation = Fix(SpikeRotation, 0f, 180f, d.SpikeRotation);
            SpikeLength = Fix(SpikeLength, SpikeLengthMin, SpikeLengthMax, d.SpikeLength);
            SpikeColour = Fix(SpikeColour, 0f, 1f, d.SpikeColour);
            BloomFocus = Fix(BloomFocus, 0f, 1f, d.BloomFocus);
            SpikeFocus = Fix(SpikeFocus, 0f, 1f, d.SpikeFocus);
            if (Array.IndexOf(SpikeCounts, SpikeCount) < 0) SpikeCount = d.SpikeCount;
            Quality = Mathf.Clamp(Quality, 0, 2);
            if (ActiveSet != 2) ActiveSet = 1;
        }

        // Every field of this set goes back to its default; the set keeps its number, the other set is untouched.
        public void ResetToDefaults()
        {
            int set = ActiveSet;
            CopyFrom(new PhysicalBloomSettings());
            ActiveSet = set;
            Save();
            Flush();
        }

        // A/B comparison: the values in use go to the other set's file and that set comes in, so nothing is lost.
        // With no other set yet, it starts from the defaults.
        public void SwapSets()
        {
            PhysicalBloomSettings other = Read(OtherPath);
            if (other == null) other = new PhysicalBloomSettings();
            if (!Write(this, OtherPath)) return;   // the other set stays where it is: nothing changes
            BloomDebugView view = View;
            int next = ActiveSet == 1 ? 2 : 1;   // not taken from the file: a copied or edited file may say anything
            CopyFrom(other);
            View = view;   // the debug view stays as it is
            ActiveSet = next;
            SettingsRevision = CurrentRevision;
            Sanitize();
            Save();
            Flush();
        }

        // Sliders call Save() on every tick: the file is written once, about half a second after the last
        // change, by a small hidden object that also writes on exit.
        bool dirty;
        float dirtySince;

        public void Save()
        {
            dirty = true;
            dirtySince = Time.realtimeSinceStartup;
            SettingsSaver.Ensure();
        }

        public void FlushIfDue()
        {
            if (dirty && Time.realtimeSinceStartup - dirtySince > 0.5f) Flush();
        }

        public void Flush()
        {
            if (!dirty) return;
            dirty = false;
            // On failure (file locked, for example) it tries again a moment later, until it works or the game exits
            if (!Write(this, FilePath)) { dirty = true; dirtySince = Time.realtimeSinceStartup + 4.5f; }
        }
    }

    // The single owner of delayed saving: lives across scene loads, in the main menu too.
    public class SettingsSaver : MonoBehaviour
    {
        static SettingsSaver instance;

        public static void Ensure()
        {
            if (instance != null) return;
            var go = new GameObject("PhysicalBloomSettingsSaver");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<SettingsSaver>();
        }

        void Update() { PhysicalBloomSettings.Instance.FlushIfDue(); }
        void OnApplicationQuit() { PhysicalBloomSettings.Instance.Flush(); }
        void OnDestroy() { PhysicalBloomSettings.Instance.Flush(); if (instance == this) instance = null; }
    }
}
