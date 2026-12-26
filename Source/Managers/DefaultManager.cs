using System;
using System.Collections.Generic;
using UnityEngine;

namespace RenderIt.Managers
{
    public class DefaultManager
    {
        private readonly Dictionary<string, object> _defaults = new Dictionary<string, object>();

        private static DefaultManager instance;
        private static bool _shadowsRead;
        private static int _shadowType, _shadowResolution, _shadowProjection;
        private static string _gameLut;              // the game's colour correction option (LUT name) before this mod first set it

        public static DefaultManager Instance
        {
            get
            {
                return instance ?? (instance = new DefaultManager());
            }
        }

        public void Initialize()
        {
            try
            {
                _defaults.Clear();

                // QualitySettings are global to the process: read them once, before this mod first changes them,
                // or a second level would take the profile's values as the game's.
                if (!_shadowsRead)
                {
                    _shadowsRead = true;
                    _shadowType = (int)QualitySettings.shadows;
                    _shadowResolution = (int)QualitySettings.shadowResolution;
                    _shadowProjection = (int)QualitySettings.shadowProjection;
                }
                _defaults.Add("ShadowType", _shadowType);
                _defaults.Add("ShadowResolution", _shadowResolution);
                _defaults.Add("ShadowProjection", _shadowProjection);
                // A new profile takes the game's own AA (technique 1). Not the option read at start: the game saves the
                // option this mod sets (techniques 2-5 switch it off), so from the second session on it would read 0
                // and a new profile would have no anti-aliasing at all (same reason as the vanilla profile in ModManager).
                _defaults.Add("AntialiasingTechnique", 1);
                // And for its colour correction option (Automatic Color Correction Override sets it from the profile).
                if (_gameLut == null) _gameLut = GameLutName();
                if (_gameLut != null) _defaults.Add("VanillaColorCorrectionLutName", _gameLut);
                _defaults.Add("SunIntensity", DayNightProperties.instance.m_SunIntensity);
                _defaults.Add("SunShadowStrength", DayNightProperties.instance.sunLightSource.shadowStrength);
                _defaults.Add("SunShadowBias", DayNightProperties.instance.sunLightSource.shadowBias);
                _defaults.Add("MoonIntensity", DayNightProperties.instance.m_MoonIntensity);
                _defaults.Add("MoonShadowStrength", DayNightProperties.instance.moonLightSource.shadowStrength);
                _defaults.Add("MoonShadowBias", DayNightProperties.instance.moonLightSource.shadowBias);
                _defaults.Add("SkyRayleighScattering", DayNightProperties.instance.m_RayleighScattering);
                _defaults.Add("SkyMieScattering", DayNightProperties.instance.m_MieScattering);
                _defaults.Add("SkyExposure", DayNightProperties.instance.m_Exposure);
                _defaults.Add("SkyRedWaveLength", DayNightProperties.instance.m_WaveLengths.x);
                _defaults.Add("SkyGreenWaveLength", DayNightProperties.instance.m_WaveLengths.y);
                _defaults.Add("SkyBlueWaveLength", DayNightProperties.instance.m_WaveLengths.z);
                _defaults.Add("SkyTintR", DayNightProperties.instance.m_SkyTint.r);
                _defaults.Add("SkyTintG", DayNightProperties.instance.m_SkyTint.g);
                _defaults.Add("SkyTintB", DayNightProperties.instance.m_SkyTint.b);
                _defaults.Add("LightColors", (GradientColorKey[])DayNightProperties.instance.m_LightColor.colorKeys.Clone());
                _defaults.Add("SkyColors", (GradientColorKey[])DayNightProperties.instance.m_AmbientColor.skyColor.colorKeys.Clone());
                _defaults.Add("EquatorColors", (GradientColorKey[])DayNightProperties.instance.m_AmbientColor.equatorColor.colorKeys.Clone());
                _defaults.Add("GroundColors", (GradientColorKey[])DayNightProperties.instance.m_AmbientColor.groundColor.colorKeys.Clone());

                // Diagnostics: exact vanilla colour values. Render It converts them to Color32 (0-255):
                // a channel above 1.0 (HDR) would be clipped and shadows would get darker.
                LogGradient("Light (sun)", DayNightProperties.instance.m_LightColor.colorKeys);
                LogGradient("Sky", DayNightProperties.instance.m_AmbientColor.skyColor.colorKeys);
                LogGradient("Equator", DayNightProperties.instance.m_AmbientColor.equatorColor.colorKeys);
                LogGradient("Ground", DayNightProperties.instance.m_AmbientColor.groundColor.colorKeys);

                FogProperties fogProperties = UnityEngine.Object.FindObjectOfType<FogProperties>();
                if (fogProperties != null)
                {
                    _defaults.Add("FogHeight", fogProperties.m_FogHeight);
                    _defaults.Add("FogHorizonHeight", fogProperties.m_HorizonHeight);
                    _defaults.Add("FogDensity", fogProperties.m_FogDensity);
                    _defaults.Add("FogStart", fogProperties.m_FogStart);
                    _defaults.Add("FogDistance", fogProperties.m_FogDistance);
                    _defaults.Add("FogEdgeDistance", fogProperties.m_EdgeFogDistance);
                    _defaults.Add("FogNoiseContribution", fogProperties.m_NoiseContribution);
                    _defaults.Add("FogPollutionAmount", fogProperties.m_PollutionAmount);
                    _defaults.Add("FogColorDecay", fogProperties.m_ColorDecay);
                    _defaults.Add("FogScattering", fogProperties.m_Scattering);
                }
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] DefaultManager:Initialize -> Exception: " + e.Message);
            }
        }

        public object Get(string name)
        {
            object obj = null;

            try
            {
                if (_defaults == null || _defaults.Count < 1)
                {
                    Initialize();
                }

                _defaults.TryGetValue(name, out object value);

                if (value != null)
                {
                    obj = value;
                }
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] DefaultManager:Get -> Exception: " + e.Message);
            }

            return obj;
        }
    
        // Null if the options panel was not found. The drop-down lists the LUTs in LutManager.Names order (the
        // override in ModManager sets it with the same index).
        private static string GameLutName()
        {
            try
            {
                int index = RenderIt.Helpers.GameOptionsHelper.GetColorCorrectionOverrideInOptionsGraphicsPanel();
                string[] names = LutManager.Instance.Names;
                return index >= 0 && names != null && index < names.Length ? names[index] : null;
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] DefaultManager:GameLutName -> Exception: " + e.Message);
                return null;
            }
        }

        private static void LogGradient(string label, GradientColorKey[] keys)
        {
            var sb = new System.Text.StringBuilder("[Render It! Plus] Vanilla colours " + label + ":");
            foreach (GradientColorKey k in keys)
            {
                sb.Append(" t=").Append(k.time.ToString("0.000"))
                  .Append(" (").Append(k.color.r.ToString("0.000")).Append(", ")
                  .Append(k.color.g.ToString("0.000")).Append(", ")
                  .Append(k.color.b.ToString("0.000")).Append(")");
            }
            Debug.Log(sb.ToString());
        }
    }
}
