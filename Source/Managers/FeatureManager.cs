using RenderIt.Helpers;
using System;
using UnityEngine;

namespace RenderIt.Managers
{
    public class FeatureManager
    {
        public enum Feature
        {
            LightColors,
            Fog
        }

        // Plain array indexed by the enum: IsAvailable is called several times per frame (ProfileManager.ActiveProfile),
        // and a Dictionary with an enum key boxes the key on every lookup on this Mono version.
        private readonly bool[] _features = new bool[2];
        private bool _initialized;

        private static FeatureManager instance;

        public static FeatureManager Instance
        {
            get
            {
                return instance ?? (instance = new FeatureManager());
            }
        }

        // Also called when a level is loaded: the other mods may have been enabled or disabled since.
        public void Initialize()
        {
            _initialized = true;   // first: a failure below must not make IsAvailable retry (and log) every frame

            try
            {
                _features[(int)Feature.LightColors] = !CompatibilityHelper.IsAnyLightColorsManipulatingModsEnabled();
                _features[(int)Feature.Fog] = !CompatibilityHelper.IsAnyFogManipulatingModsEnabled();
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] FeatureManager:Initialize -> Exception: " + e.Message);
            }
        }

        public bool IsAvailable(Feature feature)
        {
            if (!_initialized)
            {
                Initialize();
            }

            return _features[(int)feature];
        }
    }
}
