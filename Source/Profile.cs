using System;
using System.Collections.Generic;

namespace RenderIt
{
    public class Profile : IComparable<Profile>
    {
        public string Name { get; set; } = "Unnamed";
        public bool Active { get; set; } = false;
        public int ShadowType { get; set; } = -1;
        public int ShadowResolution { get; set; } = -1;
        public int ShadowProjection { get; set; } = -1;
        public float SunIntensity { get; set; } = float.NaN;
        public float SunShadowStrength { get; set; } = float.NaN;
        public bool SunShadowBiasEnabled { get; set; } = false;
        public float SunShadowBias { get; set; } = float.NaN;
        public float MoonIntensity { get; set; } = float.NaN;
        public float MoonShadowStrength { get; set; } = float.NaN;
        public bool MoonShadowBiasEnabled { get; set; } = false;
        public float MoonShadowBias { get; set; } = float.NaN;
        public float SkyRayleighScattering { get; set; } = float.NaN;
        public float SkyMieScattering { get; set; } = float.NaN;
        public float SkyExposure { get; set; } = float.NaN;
        public float SkyRedWaveLength { get; set; } = float.NaN;
        public float SkyGreenWaveLength { get; set; } = float.NaN;
        public float SkyBlueWaveLength { get; set; } = float.NaN;
        // The game's sky tint (DayNightProperties.m_SkyTint, from the map theme): it shifts each wavelength above by
        // +150 nm at 0 to -150 nm at 1 (0.5 = no shift). NaN = the theme's.
        public float SkyTintR { get; set; } = float.NaN;
        public float SkyTintG { get; set; } = float.NaN;
        public float SkyTintB { get; set; } = float.NaN;
        public bool LightColorsEnabled { get; set; } = false;
        public List<TimedColor> LightColors { get; set; } = new List<TimedColor> { };
        public bool SkyColorsEnabled { get; set; } = false;
        public List<TimedColor> SkyColors { get; set; } = new List<TimedColor> { };
        public bool EquatorColorsEnabled { get; set; } = false;
        public List<TimedColor> EquatorColors { get; set; } = new List<TimedColor> { };
        public bool GroundColorsEnabled { get; set; } = false;
        public List<TimedColor> GroundColors { get; set; } = new List<TimedColor> { };
        public int GeneralAnisoLevel { get; set; } = 0;
        public int GeneralMipMapBias { get; set; } = 5;
        public bool GeneralLODIncluded { get; set; } = false;
        public int BuildingsAnisoLevel { get; set; } = 3;
        public int BuildingsMipMapBias { get; set; } = 5;
        public bool BuildingsLODIncluded { get; set; } = false;
        public int NetworksAnisoLevel { get; set; } = 4;
        public int NetworksMipMapBias { get; set; } = 5;
        public bool NetworksLODIncluded { get; set; } = false;
        public int PropsAnisoLevel { get; set; } = 3;
        public int PropsMipMapBias { get; set; } = 5;
        public bool PropsLODIncluded { get; set; } = false;
        public int CitizensAnisoLevel { get; set; } = 3;
        public int CitizensMipMapBias { get; set; } = 5;
        public bool CitizensLODIncluded { get; set; } = false;
        public int VehiclesAnisoLevel { get; set; } = 3;
        public int VehiclesMipMapBias { get; set; } = 5;
        public bool VehiclesLODIncluded { get; set; } = false;
        public int TreesAnisoLevel { get; set; } = 3;
        public int TreesMipMapBias { get; set; } = 5;
        public bool TreesLODIncluded { get; set; } = false;
        public bool FogEnabled { get; set; } = false;
        public bool FogDayNightEnabled { get; set; } = true;
        public float FogHeight { get; set; } = float.NaN;
        public float FogHorizonHeight { get; set; } = float.NaN;
        public float FogDensity { get; set; } = float.NaN;
        public float FogStart { get; set; } = float.NaN;
        public float FogDistance { get; set; } = float.NaN;
        public float FogEdgeDistance { get; set; } = float.NaN;
        public float FogNoiseContribution { get; set; } = float.NaN;
        public float FogPollutionAmount { get; set; } = float.NaN;
        public float FogColorDecay { get; set; } = float.NaN;
        public float FogScattering { get; set; } = float.NaN;
        // -1 = not chosen yet: the game's own anti-aliasing option when the profile is first used (ProfileManager),
        // so a new profile does not switch off (and save off) the game's AA.
        public int AntialiasingTechnique { get; set; } = -1;
        public bool VanillaBloomEnabled { get; set; } = true;
        public bool VanillaTonemappingEnabled { get; set; } = true;
        public bool VanillaColorCorrectionLutEnabled { get; set; } = true;
        // "" = not chosen yet: the game's own colour correction option (Options > Graphics) when the profile is first
        // used (ProfileManager), so a new profile does not reset (and save) a LUT the user chose there. Never null (Clone).
        public string VanillaColorCorrectionLutName { get; set; } = "";
        // Render It! Plus: vanilla tonemapper adjustments (1 / 1 / 0 = as in the game)
        public float VanillaTonemapBrightness { get; set; } = 1f;
        public float VanillaTonemapGamma { get; set; } = 1f;
        public float VanillaTonemapContrast { get; set; } = 0f;
        public bool AmbientOcclusionEnabled { get; set; } = false;
        public bool ColorGradingEnabled { get; set; } = false;
        public int FXAAQuality { get; set; } = 2;
        public float TAAJitterSpread { get; set; } = 0.75f;
        public float TAAStationaryBlending { get; set; } = 0.95f;
        public float TAAMotionBlending { get; set; } = 0.85f;
        public float TAASharpen { get; set; } = 0.3f;
        // Render It! Plus: SMAA (AntialiasingTechnique 4, see Extras/SMAAEffect.cs). Defaults = the Balanced
        // preset (SMAAEffect.ApplyPreset): SMAA "Ultra" searches, colour edges with depth predication.
        public int SMAAPreset { get; set; } = 1;                   // 0 Sharp, 1 Balanced, 2 Smooth, 3 Custom (see SMAAEffect.ApplyPreset)
        public float SMAAThreshold { get; set; } = 0.05f;   // = Balanced preset
        public float SMAASearchSteps { get; set; } = 32f;
        public float SMAADiagonalSteps { get; set; } = 16f;
        public float SMAACornerRounding { get; set; } = 25f;
        public bool SMAAPredication { get; set; } = true;          // depth lowers the threshold on geometry edges
        public float SMAADepthThreshold { get; set; } = 0.1f;      // log2 of the depth: 0.1 = 7% depth jump
        public float SMAAPredicationScale { get; set; } = 2f;
        public float SMAAPredicationStrength { get; set; } = 0.4f;
        // Render It! Plus: FXAA Plus (AntialiasingTechnique 5, see Extras/FXAAPlusEffect.cs): presets only
        public int FXAAPlusPreset { get; set; } = 1;               // sharpness: 0 Sharp, 1 Balanced, 2 Soft, 3 Uniform
        public int FXAAPlusQuality { get; set; } = 4;              // 0 Extreme Performance ... 4 Extreme Quality (as PPv1 FXAA)
        public float CGPostExposure { get; set; } = 0f;
        public float CGTemperature { get; set; } = 0f;
        public float CGTint { get; set; } = 0f;
        public float CGHueShift { get; set; } = 0f;
        public float CGSaturation { get; set; } = 1f;
        public float CGContrast { get; set; } = 1f;
        public int CGTonemapper { get; set; } = 2;
        // Render It! Plus: 0 = off, 1 = AgX (2 = the removed AgX Punchy, read as 1). Separate from CGTonemapper (kept 0-2), so profiles
        // stay readable by the original Render It!.
        public int CGAgX { get; set; } = 0;
        public float CGNeutralBlackIn { get; set; } = 0.02f;
        public float CGNeutralWhiteIn { get; set; } = 10f;
        public float CGNeutralBlackOut { get; set; } = 0f;
        public float CGNeutralWhiteOut { get; set; } = 10f;
        public float CGNeutralWhiteLevel { get; set; } = 5.3f;
        public float CGNeutralWhiteClip { get; set; } = 10f;
        public float CGChannelMixerRedRed { get; set; } = 1f;
        public float CGChannelMixerRedGreen { get; set; } = 0f;
        public float CGChannelMixerRedBlue { get; set; } = 0f;
        public float CGChannelMixerGreenRed { get; set; } = 0f;
        public float CGChannelMixerGreenGreen { get; set; } = 1f;
        public float CGChannelMixerGreenBlue { get; set; } = 0f;
        public float CGChannelMixerBlueRed { get; set; } = 0f;
        public float CGChannelMixerBlueGreen { get; set; } = 0f;
        public float CGChannelMixerBlueBlue { get; set; } = 1f;

        public Profile Clone()
        {
            Profile other = (Profile)MemberwiseClone();
            other.LightColors = CloneColors(LightColors);
            other.SkyColors = CloneColors(SkyColors);
            other.EquatorColors = CloneColors(EquatorColors);
            other.GroundColors = CloneColors(GroundColors);
            return other;
        }

        // A missing list (or entry) must not throw: Save clones every profile, so one such profile stopped the saving
        // of all of them
        private static List<TimedColor> CloneColors(List<TimedColor> colors)
        {
            List<TimedColor> other = new List<TimedColor>(colors != null ? colors.Count : 0);
            if (colors != null)
            {
                foreach (TimedColor color in colors)
                {
                    if (color != null) other.Add(color.Clone());
                }
            }
            return other;
        }

        // A YAML import can leave the reference fields null ("name:" with nothing after it, "lightColors:" ...):
        // the name is shown in the list and edited by Rename, the colour lists are read on every use of the profile.
        public void ReplaceNulls()
        {
            if (Name == null) Name = "Unnamed";
            if (VanillaColorCorrectionLutName == null) VanillaColorCorrectionLutName = "";   // "" = not chosen yet
            LightColors = CloneColors(LightColors);
            SkyColors = CloneColors(SkyColors);
            EquatorColors = CloneColors(EquatorColors);
            GroundColors = CloneColors(GroundColors);
        }

        public int CompareTo(Profile other)
        {
            // Strings are immutable (MemberwiseClone shares them safely); a profile imported without a name must not
            // make the sort, and with it every save, throw
            return other == null ? 1 : string.Compare(Name, other.Name);
        }

        public class TimedColor
        {
            public byte Red { get; set; }
            public byte Green { get; set; }
            public byte Blue { get; set; }
            public byte Alpha { get; set; }
            public float Time { get; set; }

            public TimedColor()
            {
                Red = 0;
                Green = 0;
                Blue = 0;
                Alpha = 0;
                Time = 0f;
            }

            public TimedColor(byte red, byte green, byte blue, byte alpha, float time)
            {
                Red = red;
                Green = green;
                Blue = blue;
                Alpha = alpha;
                Time = time;
            }

            public TimedColor Clone()
            {
                TimedColor other = (TimedColor)MemberwiseClone();
                return other;
            }
        }
    }
}
