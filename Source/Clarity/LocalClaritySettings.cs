using System;
using System.IO;
using System.Reflection;
using System.Xml.Serialization;
using ColossalFramework.IO;
using UnityEngine;

namespace LocalClarity
{
    public enum ClarityDebugView
    {
        Off = 0,
        SplitScreen = 1,   // left half without the effect
        Change = 2,        // grey = no change, lighter / darker = what the effect adds or removes
        Weight = 3         // tonal weight (mid grey = normal strength, white = double), tinted blue with distance
    }

    public enum DepthOrientation
    {
        Auto = 0,
        Normal = 1,
        Flipped = 2
    }

    // Field names are the keys of LocalClarity.xml: do not rename them, or saved settings are lost.
    public class LocalClaritySettings
    {
        public bool Enabled = true;

        // Gain of the local contrast (detail above an edge-aware base, without the finest texture). Negative values soften.
        public float LocalContrast = 0.5f;

        // Gain of the large scale: whole facades and blocks against their surroundings (a second guided filter
        // with 4x the radius). Not raised in the highlights. Negative values flatten.
        public float LargeContrast = 0.3f;

        // Gain of the finest texture (about 1 px at 1080p, never finer than 3 px on screen). Negative values soften.
        public float Texture = 0.3f;

        // Size of what counts as "local", in pixels at 1080p (scaled with the height, so 4K and dynamic
        // resolution look the same)
        public float Radius = 24f;

        // Brightness steps larger than this (in stops) are treated as edges and left alone: lower = fewer
        // halos around buildings against the sky, but less effect on strong shapes
        public float EdgeThreshold = 1f;

        // Tonemappers flatten bright surfaces (sunlit facades): this raises the positive gains there (up to 2x)
        // and bends their smooth base gently below white (white stays white), so the texture has room. 0 = off.
        public float HighlightDetail = 0.5f;

        // 0 = the same everywhere, 1 = deep shadows keep their look (no amplified noise in dark corners)
        public float ShadowProtection = 0.5f;

        // Distance: between FadeStart and FadeEnd (at least 50 m apart) the two gains above blend into the far
        // gains below. Negative far gains soften the distance (haze, depth without a depth-of-field blur) while
        // the near city stays crisp. The depth buffer is always read (the sky is left untouched).
        public bool DistanceFade = true;
        public float FarLocalContrast = 0.2f;
        public float FarTexture = -0.1f;
        public float FadeStart = 750f;
        public float FadeEnd = 3000f;

        // Orientation of the depth buffer against the image (saved: it depends on the setup, not on taste).
        // Auto = Normal for now (the copy of the image and the depth texture share Unity's UV convention);
        // Flipped is the manual override if the Weight view shows blue at the bottom of the screen.
        public DepthOrientation DepthOrientation = DepthOrientation.Auto;

        // Format revision of the settings file. 2: FarStrength replaced by DistanceFade + far gains.
        public const int CurrentRevision = 2;
        public int SettingsRevision = CurrentRevision;

        // Revision 1 only: read from old files for the migration, never written again (-1 = not in the file)
        public float FarStrength = -1f;
        [XmlIgnore] public bool FarStrengthSpecified { get { return false; } set { } }   // never written (Mono honours *Specified)

        // Diagnostics (not saved, back to default on Reset)
        [XmlIgnore] public ClarityDebugView View = ClarityDebugView.Off;

        // Limits shared by the controls and by Sanitize()
        public const float GainMin = -1f, GainMax = 1f, RadiusMin = 12f, RadiusMax = 64f, EdgeMin = 0.25f, EdgeMax = 3f;
        public const float FadeMax = 20000f, FadeMinRange = 50f;

        public static readonly string[] DebugNames = { "Off", "Split screen (left: without)", "What changes (grey = nothing)", "Weight (grey = normal, blue = far)" };
        public static readonly string[] OrientationNames = { "Auto", "Normal", "Flipped" };

        // Far gains in use: with the fade off the near gains apply everywhere
        public bool FarDiffers { get { return DistanceFade && (FarLocalContrast != LocalContrast || FarTexture != Texture); } }

        // ---------------------------------------------------------------

        static LocalClaritySettings instance;
        public static LocalClaritySettings Instance
        {
            get
            {
                if (instance == null) instance = Load();
                return instance;
            }
        }

        // The same file as the former separate mod: its settings carry over.
        const string FileName = "LocalClarity.xml";

        static string FilePath
        {
            get { return Path.Combine(DataLocation.localApplicationData, FileName); }
        }

        static XmlSerializer serializer;
        static XmlSerializer Serializer
        {
            get { return serializer ?? (serializer = new XmlSerializer(typeof(LocalClaritySettings))); }
        }

        static LocalClaritySettings Load()
        {
            LocalClaritySettings s = null;
            try
            {
                // A save interrupted between removing the old file and moving the new one in leaves only the .tmp
                if (!File.Exists(FilePath) && File.Exists(FilePath + ".tmp")) File.Move(FilePath + ".tmp", FilePath);
                if (File.Exists(FilePath))
                {
                    using (var reader = new StreamReader(FilePath))
                        s = (LocalClaritySettings)Serializer.Deserialize(reader);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Local Clarity] Could not read the settings: " + e.Message);
            }
            // No file yet (new user, never used the separate mod): built into Render It! Plus, so off until turned on.
            if (s == null) s = new LocalClaritySettings { Enabled = false };
            s.Migrate();
            s.Sanitize();
            return s;
        }

        // Revision 1 had one "strength far away" multiplier (0.6 by default, 1 = no fade) and fade 1000-4000 m.
        // Untouched distance settings take the new defaults; changed ones are carried over.
        void Migrate()
        {
            // A file without <SettingsRevision> gets the field's default (current): FarStrength tells it apart
            if (SettingsRevision >= CurrentRevision && FarStrength < 0f) return;
            var d = new LocalClaritySettings();
            bool untouched = (FarStrength < 0f || Mathf.Approximately(FarStrength, 0.6f))
                          && Mathf.Approximately(FadeStart, 1000f) && Mathf.Approximately(FadeEnd, 4000f);
            if (untouched)
            {
                DistanceFade = d.DistanceFade;
                FarLocalContrast = d.FarLocalContrast;
                FarTexture = d.FarTexture;
                FadeStart = d.FadeStart;
                FadeEnd = d.FadeEnd;
            }
            else
            {
                float f = FarStrength < 0f ? 1f : Mathf.Clamp01(FarStrength);
                DistanceFade = f < 0.999f;
                FarLocalContrast = LocalContrast * f;
                FarTexture = Texture * f;
            }
            FarStrength = -1f;
            SettingsRevision = CurrentRevision;
            Debug.Log("[Local Clarity] Settings moved to revision " + CurrentRevision + (untouched ? " (new distance defaults)" : " (distance settings carried over)"));
            Save();
        }

        static float Fix(float v, float min, float max, float fallback)
        {
            if (float.IsNaN(v) || float.IsInfinity(v)) return fallback;
            return Mathf.Clamp(v, min, max);
        }

        // Values edited by hand in the XML (or NaN) are brought back into the ranges of the controls
        void Sanitize()
        {
            var d = new LocalClaritySettings();
            LocalContrast = Fix(LocalContrast, GainMin, GainMax, d.LocalContrast);
            LargeContrast = Fix(LargeContrast, GainMin, GainMax, d.LargeContrast);
            Texture = Fix(Texture, GainMin, GainMax, d.Texture);
            Radius = Fix(Radius, RadiusMin, RadiusMax, d.Radius);
            EdgeThreshold = Fix(EdgeThreshold, EdgeMin, EdgeMax, d.EdgeThreshold);
            HighlightDetail = Fix(HighlightDetail, 0f, 1f, d.HighlightDetail);
            ShadowProtection = Fix(ShadowProtection, 0f, 1f, d.ShadowProtection);
            FarLocalContrast = Fix(FarLocalContrast, GainMin, GainMax, d.FarLocalContrast);
            FarTexture = Fix(FarTexture, GainMin, GainMax, d.FarTexture);
            if (DepthOrientation < DepthOrientation.Auto || DepthOrientation > DepthOrientation.Flipped) DepthOrientation = d.DepthOrientation;
            FadeStart = Fix(FadeStart, 0f, FadeMax, d.FadeStart);
            FadeEnd = Fix(FadeEnd, 0f, FadeMax, d.FadeEnd);
            if (FadeEnd < FadeStart + FadeMinRange) FadeEnd = Mathf.Min(FadeStart + FadeMinRange, FadeMax + FadeMinRange);
        }

        // Every public field goes back to its default, so a setting added later cannot be forgotten here.
        public void ResetToDefaults()
        {
            var d = new LocalClaritySettings();
            // Depends on the setup, not on taste: kept. On/off too: resetting the values must not switch the effect on.
            DepthOrientation orientation = DepthOrientation;
            bool enabled = Enabled;
            foreach (FieldInfo f in typeof(LocalClaritySettings).GetFields(BindingFlags.Public | BindingFlags.Instance))
                f.SetValue(this, f.GetValue(d));
            DepthOrientation = orientation;
            Enabled = enabled;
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
            // Written to a temporary file first and then swapped in: a crash while saving cannot leave a broken
            // file (which would reset the settings on the next start)
            string path = FilePath, tmp = path + ".tmp";
            try
            {
                using (var writer = new StreamWriter(tmp))
                    Serializer.Serialize(writer, this);
                if (File.Exists(path))
                {
                    try { File.Replace(tmp, path, null); }
                    catch (Exception) { File.Delete(path); File.Move(tmp, path); }
                }
                else File.Move(tmp, path);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Local Clarity] Could not save the settings: " + e.Message);
                dirty = true;                                  // tried again in a while
                dirtySince = Time.realtimeSinceStartup + 4.5f;
            }
        }
    }

    // The single owner of delayed saving: lives across scene loads, in the main menu too.
    public class SettingsSaver : MonoBehaviour
    {
        static SettingsSaver instance;

        public static void Ensure()
        {
            if (instance != null) return;
            var go = new GameObject("LocalClaritySettingsSaver");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<SettingsSaver>();
        }

        void Update() { LocalClaritySettings.Instance.FlushIfDue(); }
        void OnApplicationQuit() { LocalClaritySettings.Instance.Flush(); }
        void OnDestroy() { LocalClaritySettings.Instance.Flush(); if (instance == this) instance = null; }
    }
}
