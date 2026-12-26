using RenderIt.Helpers;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace RenderIt.Managers
{
    public class ProfileManager
    {
        public bool IsActiveProfileUpdated { get; set; }

        private List<Profile> _allProfiles;

        public List<Profile> AllProfiles
        {
            get
            {
                if (_allProfiles == null)
                {
                    _allProfiles = ModConfig.Instance.Profiles.Select(x => x.Clone()).ToList();
                }

                SortStable(_allProfiles);

                return _allProfiles;
            }
        }

        // By name, as before, but stable: List.Sort is not, so two profiles with the same name could change places
        // from one read of the list to the next, and the index the panel had just taken (Select, Rename, Remove)
        // then meant the other one. In place, no allocation; a single pass when the list is already in order.
        private static void SortStable(List<Profile> list)
        {
            for (int i = 1; i < list.Count; i++)
            {
                Profile profile = list[i];
                int j = i - 1;

                while (j >= 0 && Compare(list[j], profile) > 0)
                {
                    list[j + 1] = list[j];
                    j--;
                }

                if (j + 1 != i)
                {
                    list[j + 1] = profile;
                }
            }
        }

        // Null entries first, as List.Sort did
        private static int Compare(Profile a, Profile b)
        {
            return a == null ? (b == null ? 0 : -1) : a.CompareTo(b);
        }

        private Profile _activeProfile;

        public Profile ActiveProfile
        {
            get
            {
                if (_activeProfile == null)
                {
                    if (AllProfiles.Count == 0)
                    {
                        _activeProfile = new Profile
                        {
                            Name = "Default",
                            Active = true
                        };
                        AllProfiles.Add(_activeProfile);
                    }
                    else if (AllProfiles.Count == 1)
                    {
                        _activeProfile = AllProfiles[0];
                        _activeProfile.Active = true;
                    }
                    else
                    {
                        _activeProfile = AllProfiles.Find(x => x.Active == true);

                        if (_activeProfile == null)
                        {
                            _activeProfile = AllProfiles[0];
                            _activeProfile.Active = true;
                        }
                    }
                }

                ReplaceUnspecifiedValues();

                return _activeProfile;
            }
            set
            {
                if (value != null)
                {
                    foreach (Profile profile in AllProfiles)
                    {
                        profile.Active = false;
                    }

                    _activeProfile = value;
                    _activeProfile.Active = true;

                    Apply();
                }
                else
                {
                    _activeProfile = value;
                }
            }
        }

        private static ProfileManager instance;

        public static ProfileManager Instance
        {
            get
            {
                return instance ?? (instance = new ProfileManager());
            }
        }

        public void Apply()
        {
            IsActiveProfileUpdated = true;
        }

        public void Reset()
        {
            try
            {
                _allProfiles = ModConfig.Instance.Profiles.Select(x => x.Clone()).ToList();

                _activeProfile = null;

                IsActiveProfileUpdated = true;
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] ProfileManager:Reset -> Exception: " + e.Message);
            }
        }

        // Autosave: closing the panel, leaving the city and quitting the game save every profile as it is,
        // as if Save had been clicked. Never with nothing loaded (would overwrite the saved profiles with an empty list).
        public void AutoSave()
        {
            if (_allProfiles == null || _allProfiles.Count == 0) return;
            Save();
        }

        public void Save()
        {
            try
            {
                ModConfig.Instance.Profiles = _allProfiles.Select(x => x.Clone()).ToList();

                ModConfig.Instance.Save();
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] ProfileManager:Save -> Exception: " + e.Message);
            }
        }

        // The game's own value read by DefaultManager, or "not specified" again (NaN, -1) when it has none: a cast
        // of a missing default threw here on every read of ActiveProfile, which is every frame (ModManager.Update).
        private static float DefaultFloat(string name)
        {
            object value = DefaultManager.Instance.Get(name);
            return value is float ? (float)value : float.NaN;
        }

        private static int DefaultInt(string name)
        {
            object value = DefaultManager.Instance.Get(name);
            return value is int ? (int)value : -1;
        }

        // The game's gradient as a colour list. Without that default the list stays as it is: never null (Clone,
        // the colours panel), and nothing allocated on the next reads.
        private static List<Profile.TimedColor> DefaultColors(string name, List<Profile.TimedColor> current)
        {
            GradientColorKey[] keys = DefaultManager.Instance.Get(name) as GradientColorKey[];
            List<Profile.TimedColor> colors = keys != null ? ColorsHelper.ConvertToTimedColorList(keys) : null;
            return colors ?? current ?? new List<Profile.TimedColor>();
        }

        private void ReplaceUnspecifiedValues()
        {
            try
            {
                // First, before anything below can throw: the panel uses it as a list index.
                if (_activeProfile.AntialiasingTechnique < 0)
                {
                    object aa = DefaultManager.Instance.Get("AntialiasingTechnique");
                    _activeProfile.AntialiasingTechnique = aa is int ? (int)aa : 1;
                }
                // Same for the colour correction LUT ("None" if the game's option could not be read, as before).
                if (string.IsNullOrEmpty(_activeProfile.VanillaColorCorrectionLutName))
                {
                    _activeProfile.VanillaColorCorrectionLutName = DefaultManager.Instance.Get("VanillaColorCorrectionLutName") as string ?? "None";
                }

                if (_activeProfile.ShadowType == -1)
                {
                    _activeProfile.ShadowType = DefaultInt("ShadowType");
                }

                if (_activeProfile.ShadowResolution == -1)
                {
                    _activeProfile.ShadowResolution = DefaultInt("ShadowResolution");
                }

                if (_activeProfile.ShadowProjection == -1)
                {
                    _activeProfile.ShadowProjection = DefaultInt("ShadowProjection");
                }

                if (float.IsNaN(_activeProfile.SunIntensity))
                {
                    _activeProfile.SunIntensity = DefaultFloat("SunIntensity");
                }

                if (float.IsNaN(_activeProfile.SunShadowStrength))
                {
                    _activeProfile.SunShadowStrength = DefaultFloat("SunShadowStrength");
                }

                if (float.IsNaN(_activeProfile.SunShadowBias))
                {
                    _activeProfile.SunShadowBias = DefaultFloat("SunShadowBias");
                }

                if (float.IsNaN(_activeProfile.MoonIntensity))
                {
                    _activeProfile.MoonIntensity = DefaultFloat("MoonIntensity");
                }

                if (float.IsNaN(_activeProfile.MoonShadowStrength))
                {
                    _activeProfile.MoonShadowStrength = DefaultFloat("MoonShadowStrength");
                }

                if (float.IsNaN(_activeProfile.MoonShadowBias))
                {
                    _activeProfile.MoonShadowBias = DefaultFloat("MoonShadowBias");
                }

                if (float.IsNaN(_activeProfile.SkyRayleighScattering))
                {
                    _activeProfile.SkyRayleighScattering = DefaultFloat("SkyRayleighScattering");
                }

                if (float.IsNaN(_activeProfile.SkyMieScattering))
                {
                    _activeProfile.SkyMieScattering = DefaultFloat("SkyMieScattering");
                }

                if (float.IsNaN(_activeProfile.SkyExposure))
                {
                    _activeProfile.SkyExposure = DefaultFloat("SkyExposure");
                }

                if (float.IsNaN(_activeProfile.SkyTintR) || float.IsNaN(_activeProfile.SkyTintG) || float.IsNaN(_activeProfile.SkyTintB))
                {
                    _activeProfile.SkyTintR = DefaultFloat("SkyTintR");
                    _activeProfile.SkyTintG = DefaultFloat("SkyTintG");
                    _activeProfile.SkyTintB = DefaultFloat("SkyTintB");
                }

                if (float.IsNaN(_activeProfile.SkyRedWaveLength))
                {
                    _activeProfile.SkyRedWaveLength = DefaultFloat("SkyRedWaveLength");
                }

                if (float.IsNaN(_activeProfile.SkyGreenWaveLength))
                {
                    _activeProfile.SkyGreenWaveLength = DefaultFloat("SkyGreenWaveLength");
                }

                if (float.IsNaN(_activeProfile.SkyBlueWaveLength))
                {
                    _activeProfile.SkyBlueWaveLength = DefaultFloat("SkyBlueWaveLength");
                }

                if (FeatureManager.Instance.IsAvailable(FeatureManager.Feature.LightColors))
                {
                    if (_activeProfile.LightColors == null || _activeProfile.LightColors.Count < 1)
                    {
                        _activeProfile.LightColors = DefaultColors("LightColors", _activeProfile.LightColors);
                    }

                    if (_activeProfile.SkyColors == null || _activeProfile.SkyColors.Count < 1)
                    {
                        _activeProfile.SkyColors = DefaultColors("SkyColors", _activeProfile.SkyColors);
                    }

                    if (_activeProfile.EquatorColors == null || _activeProfile.EquatorColors.Count < 1)
                    {
                        _activeProfile.EquatorColors = DefaultColors("EquatorColors", _activeProfile.EquatorColors);
                    }

                    if (_activeProfile.GroundColors == null || _activeProfile.GroundColors.Count < 1)
                    {
                        _activeProfile.GroundColors = DefaultColors("GroundColors", _activeProfile.GroundColors);
                    }
                }

                if (FeatureManager.Instance.IsAvailable(FeatureManager.Feature.Fog))
                {
                    if (float.IsNaN(_activeProfile.FogHeight))
                    {
                        _activeProfile.FogHeight = DefaultFloat("FogHeight");
                    }

                    if (float.IsNaN(_activeProfile.FogHorizonHeight))
                    {
                        _activeProfile.FogHorizonHeight = DefaultFloat("FogHorizonHeight");
                    }

                    if (float.IsNaN(_activeProfile.FogDensity))
                    {
                        _activeProfile.FogDensity = DefaultFloat("FogDensity");
                    }

                    if (float.IsNaN(_activeProfile.FogStart))
                    {
                        _activeProfile.FogStart = DefaultFloat("FogStart");
                    }

                    if (float.IsNaN(_activeProfile.FogDistance))
                    {
                        _activeProfile.FogDistance = DefaultFloat("FogDistance");
                    }

                    if (float.IsNaN(_activeProfile.FogEdgeDistance))
                    {
                        _activeProfile.FogEdgeDistance = DefaultFloat("FogEdgeDistance");
                    }

                    if (float.IsNaN(_activeProfile.FogNoiseContribution))
                    {
                        _activeProfile.FogNoiseContribution = DefaultFloat("FogNoiseContribution");
                    }

                    if (float.IsNaN(_activeProfile.FogPollutionAmount))
                    {
                        _activeProfile.FogPollutionAmount = DefaultFloat("FogPollutionAmount");
                    }

                    if (float.IsNaN(_activeProfile.FogColorDecay))
                    {
                        _activeProfile.FogColorDecay = DefaultFloat("FogColorDecay");
                    }

                    if (float.IsNaN(_activeProfile.FogScattering))
                    {
                        _activeProfile.FogScattering = DefaultFloat("FogScattering");
                    }
                }
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] ProfileManager:ReplaceUnspecifiedValues -> Exception: " + e.Message);
            }
        }
    }
}
