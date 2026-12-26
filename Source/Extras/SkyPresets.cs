// Sky presets for Render It! Plus.
// The CS1 sky is an atmospheric scattering model: Rayleigh scattering by the air (blue, grows as
// 1/wavelength^4) and Mie scattering by suspended particles (haze: white glow around the sun, milky horizon).
// In a real sky the wavelengths of red, green and blue never change, and at a given place the amount of air
// changes by a few per cent at most: what makes a clear day different from a hazy one is the haze. So the
// presets are levels of haze only: they put the wavelengths and the air back to the game's own values and
// set the Mie scattering as a multiple of the game's. Time-of-day colours (sunrise, sunset) come from the
// sun's height, which the game already handles; they are not presets. The haze presets set the theme's sky tint
// to neutral (0.5) too: it shifts the wavelengths, so only then are they the real ones. "Vanilla (game)" gives
// the theme's tint back.
// The game's value is taken as an ordinary day. Steps follow the aerosol optical depth of real skies at
// 550 nm, about 0.05 very clean (after rain, mountain air), 0.1 clear, 0.15 ordinary, 0.3 hazy, 0.5 heavy
// summer haze: so x0.35, x0.65, x1, x2, x3.3 of the game's value.
// Blue depth / Horizon warmth / Air density stay in the panel as manual, artistic controls.
using RenderIt.Managers;
using UnityEngine;

namespace RenderIt.Extras
{
    public class SkyPreset
    {
        public string Name;
        public float Mie;   // haze, multiple of the game's Mie scattering (presets never change the exposure)

        public SkyPreset(string name, float mie)
        {
            Name = name; Mie = mie;
        }
    }

    public static class SkyPresets
    {
        public static readonly SkyPreset[] All =
        {
            new SkyPreset("Vanilla (game)",                         1.00f),
            new SkyPreset("Very clear (after rain, mountain air)",  0.35f),
            new SkyPreset("Clear",                                  0.65f),
            new SkyPreset("Light haze",                             2.00f),
            new SkyPreset("Heavy summer haze",                      3.30f),
        };

        public static string[] Names
        {
            get
            {
                string[] n = new string[All.Length];
                for (int i = 0; i < All.Length; i++) n[i] = All[i].Name;
                return n;
            }
        }

        public static float Vanilla(string key)
        {
            object v = DefaultManager.Instance.Get(key);
            return v is float ? (float)v : float.NaN;
        }

        // Wavelength unit scale: nm if vanilla values are > 10, otherwise micrometres.
        public static float NmToUnit
        {
            get
            {
                float r = Vanilla("SkyRedWaveLength");
                return (!float.IsNaN(r) && r < 10f) ? 0.001f : 1f;
            }
        }

        public static void Apply(SkyPreset p, Profile profile)
        {
            // Vanilla values not read yet (no city loaded): leave the profile alone instead of writing NaN.
            if (float.IsNaN(Vanilla("SkyRedWaveLength")) || float.IsNaN(Vanilla("SkyMieScattering")))
            {
                Debug.LogWarning("[Render It! Plus] Sky preset not applied: the game's sky values are not known yet.");
                return;
            }
            // Physical: the wavelengths and the amount of air are the game's, only the haze changes
            profile.SkyRedWaveLength = Vanilla("SkyRedWaveLength");
            profile.SkyGreenWaveLength = Vanilla("SkyGreenWaveLength");
            profile.SkyBlueWaveLength = Vanilla("SkyBlueWaveLength");
            profile.SkyRayleighScattering = Vanilla("SkyRayleighScattering");
            profile.SkyMieScattering = Vanilla("SkyMieScattering") * p.Mie;
            // The sky tint shifts the wavelengths (+150 nm at 0 to -150 nm at 1): neutral, so they are the real ones;
            // "Vanilla (game)" gives the theme's back (NaN if it was not read: then left as it is)
            if (p == All[0])
            {
                if (!float.IsNaN(Vanilla("SkyTintR")))
                {
                    profile.SkyTintR = Vanilla("SkyTintR");
                    profile.SkyTintG = Vanilla("SkyTintG");
                    profile.SkyTintB = Vanilla("SkyTintB");
                }
            }
            else profile.SkyTintR = profile.SkyTintG = profile.SkyTintB = 0.5f;
            // Exposure is NOT changed: in CS1 it also drives the ambient light of the whole scene, so a preset
            // would change the brightness of the city, not only the sky colour. Set it by hand if needed.
        }

        public static void LogVanilla()
        {
            Debug.Log("[Render It! Plus] Vanilla sky: wavelengths R/G/B = " +
                      Vanilla("SkyRedWaveLength") + " / " + Vanilla("SkyGreenWaveLength") + " / " + Vanilla("SkyBlueWaveLength") +
                      ", Rayleigh " + Vanilla("SkyRayleighScattering") + ", Mie " + Vanilla("SkyMieScattering") +
                      ", exposure " + Vanilla("SkyExposure") + ", sky tint R/G/B = " + Vanilla("SkyTintR") + " / " +
                      Vanilla("SkyTintG") + " / " + Vanilla("SkyTintB"));
        }
    }
}
