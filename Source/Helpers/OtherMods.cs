// Mods that do the same job as Render It! Plus, and who has priority:
//  - Relight, Lumina or the original Render It! enabled: they have priority. Render It! Plus stays off completely (no
//    patches, components, panels or profile) and says so on screen in the city.
//  - Play It!, Theme Mixer, Cubemap Replacer, Fog Controller: Render It! Plus has priority for the values both mods set
//    (Patcher, OtherModsGuard, SpeedController) and says so on screen, with the place where to change them.
// None of these mods is needed: everything here is looked up by name.
using System;
using System.Collections.Generic;
using System.Reflection;
using ColossalFramework;
using ColossalFramework.Plugins;
using UnityEngine;

namespace RenderIt.Helpers
{
    public static class OtherMods
    {
        // Assembly names. Exact match: Lumina styles saved as local mods are called "Lumina_<style>0", and this mod's own
        // assembly is RenderItPlus.
        private static readonly string[,] BlockingMods =
        {
            { "LightingRebalance", "Relight" },
            { "Lumina", "Lumina" },
            { "RenderIt", "Render It!" }
        };

        private static string[] _blocking = new string[0];

        public static bool Blocked { get { return _blocking.Length > 0; } }
        public static string BlockingNames { get { return string.Join(", ", _blocking); } }

        // Null when the mod is missing or disabled
        public static Assembly PlayIt { get; private set; }
        public static Assembly ThemeMixer { get; private set; }
        public static Assembly CubemapReplacer { get; private set; }
        public static Assembly FogController { get; private set; }
        public static Assembly RealGlass { get; private set; }   // Real Glass & Water: no value in common

        public static bool AnyOverridden
        {
            get { return PlayIt != null || ThemeMixer != null || CubemapReplacer != null || FogController != null; }
        }

        // When the mod is enabled, when a level starts loading and when it has loaded: mods can be switched in between.
        public static void Detect()
        {
            try
            {
                List<string> blocking = new List<string>();
                for (int i = 0; i < BlockingMods.GetLength(0); i++)
                {
                    if (Find(BlockingMods[i, 0]) != null) blocking.Add(BlockingMods[i, 1]);
                }
                _blocking = blocking.ToArray();

                PlayIt = Find("PlayIt");
                ThemeMixer = Find("ThemeMixer");
                CubemapReplacer = Find("SkyboxReplacer");
                FogController = Find("FogController");
                RealGlass = Find("RealGlass");
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] OtherMods:Detect -> Exception: " + e.Message);
            }
        }

        private static Assembly Find(string assemblyName)
        {
            foreach (PluginManager.PluginInfo plugin in PluginManager.instance.GetPluginsInfo())
            {
                if (plugin == null || !plugin.isEnabled) continue;
                foreach (Assembly assembly in plugin.GetAssemblies())
                {
                    if (string.Equals(assembly.GetName().Name, assemblyName, StringComparison.OrdinalIgnoreCase)) return assembly;
                }
            }
            return null;
        }

        // A city and not an editor, also while the level is still loading (Loading.InGame is only set at the end)
        public static bool InCity
        {
            get
            {
                ToolController tools = Singleton<ToolManager>.exists ? Singleton<ToolManager>.instance.m_properties : null;
                return tools != null && (tools.m_mode & ItemClass.Availability.Game) != ItemClass.Availability.None;
            }
        }

        // ---------------- on-screen messages (always in English) ----------------

        public static string BlockedMessage
        {
            get
            {
                return "Render It! Plus is NOT active in this city, because this mod is enabled:\n\n" +
                       "    " + BlockingNames + "\n\n" +
                       "Relight, Lumina and Render It! change the same things (lighting, sky, colours, post-processing) and " +
                       "would conflict with Render It! Plus. They have priority, so Render It! Plus has switched itself off.\n\n" +
                       "To use Render It! Plus: disable them in Content Manager > Mods, then restart the game.";
            }
        }

        // The mods the message below is about; the "don't show again" tick is for this list only.
        public static string OverriddenKey
        {
            get
            {
                List<string> names = new List<string>();
                if (PlayIt != null) names.Add("PlayIt");
                if (ThemeMixer != null) names.Add("ThemeMixer");
                if (CubemapReplacer != null) names.Add("CubemapReplacer");
                if (FogController != null) names.Add("FogController");
                return string.Join(",", names.ToArray());
            }
        }

        public static string OverriddenMessage
        {
            get
            {
                string text = "Render It! Plus replaces some values of the mods below. Change these values in the Render It! Plus " +
                              "panel: changing them in the other mod has no effect here.";
                if (ThemeMixer != null)
                {
                    text += "\n\nTheme Mixer\n" +
                            "- Exposure, Rayleigh and Mie scattering: Options tab > Lighting > Sky\n" +
                            "- Sky tint: Extra tab > Sky\n" +
                            "- Sun glow, latitude and longitude, only if ticked: Extra tab > Speed\n" +
                            "- Color correction LUT, when a profile is applied: Options tab > Post-Processing\n" +
                            "Everything else (textures, water, moon, stars, sun size...) stays with Theme Mixer.";
                }
                if (PlayIt != null)
                {
                    text += "\n\nPlay It!\n" +
                            "- Game speed, if not 1: Extra tab > Speed\n" +
                            "- Day/night speed, if not \"game\": Extra tab > Speed\n" +
                            "- Latitude and longitude, if ticked: Extra tab > Speed\n" +
                            "The ones not set in Render It! Plus, and the weather, stay with Play It!.";
                }
                if (CubemapReplacer != null)
                {
                    text += "\n\nCubemap Replacer (skipped, not needed: you can disable it, keep its cubemap packs)\n" +
                            "- Cubemaps: Extra tab > Cubemap\n" +
                            "- Horizon: Options tab > Environment > Fog";
                }
                if (FogController != null)
                {
                    text += "\n\nFog Controller\n" +
                            "- Fog: Options tab > Environment > Fog";
                }
                return text;
            }
        }
    }
}
