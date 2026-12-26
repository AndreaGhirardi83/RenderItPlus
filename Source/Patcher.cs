using CitiesHarmony.API;
using HarmonyLib;
using RenderIt.Helpers;
using System;
using System.Reflection;
using UnityEngine;

namespace RenderIt
{
    public static class Patcher
    {
        private const string HarmonyId = "com.renderitplus.csl";

        private static bool patched = false;
        private static bool playItPatched, cubemapReplacerPatched;
        private static Assembly realGlassPatched;   // another one when the game loads an updated copy of that mod

        // Patches in place only while no mod that has priority (Relight, Lumina, Render It!) is enabled. Called when this
        // mod is enabled, when a level starts loading and when it has loaded: the other mods can be switched in between.
        public static void Sync()
        {
            OtherMods.Detect();
            try
            {
                if (!HarmonyHelper.IsHarmonyInstalled) return;
                if (OtherMods.Blocked)
                {
                    UnpatchAll();
                    return;
                }
                PatchAll();
                PatchOtherMods();
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Render It! Plus] Patcher:Sync -> Exception: " + e);
            }
        }

        public static void PatchAll()
        {
            if (patched)
            {
                return;
            }

            patched = true;
            Harmony harmony = new Harmony(HarmonyId);
            try { harmony.PatchAll(Assembly.GetExecutingAssembly()); }
            finally
            {
                RenderIt.Extras.AgXTonemapper.Patch(harmony);
                RenderManagerUpdateCameraInfoPatch.Patch(harmony);
                RenderIt.Extras.DynamicResolutionPatches.Patch(harmony);
            }
        }

        public static void UnpatchAll()
        {
            if (!patched)
            {
                return;
            }

            Harmony harmony = new Harmony(HarmonyId);
            harmony.UnpatchAll(HarmonyId);
            RenderManagerUpdateCameraInfoPatch.Unpatched();
            RenderIt.Extras.RealGlassScreenSize.Unpatched();
            patched = false;
            playItPatched = cubemapReplacerPatched = false;
            realGlassPatched = null;
        }

        // The mods Render It! Plus takes some values over from. Without these patches Play It! would write its location back
        // every second, and with its panel open it would save the location and the game speed set here as its own; Cubemap
        // Replacer would build and set its own cubemap when the city loads. Cubemap Replacer has two versions
        // with the same assembly name: the Workshop one (1183931915), and the one on GitHub, which also has the outer space
        // cubemap and a component writing the cubemaps on every frame (nothing at all if Initialize is skipped).
        // Real Glass & Water keeps all its values: only the size of some of its buffers changes (RealGlassScreenSize).
        private static void PatchOtherMods()
        {
            if (OtherMods.PlayIt != null && !playItPatched)
            {
                playItPatched = true;
                Skip(OtherMods.PlayIt, "PlayIt.Panels.MainPanel", nameof(PlayItLocationPrefix), true, "UpdateLatitudeAndLongitude",
                     "RefreshLatitude", "RefreshLongitude");
                Skip(OtherMods.PlayIt, "PlayIt.Panels.MainPanel", nameof(PlayItGameSpeedPrefix), true, "RefreshGameSpeed");
            }
            if (OtherMods.CubemapReplacer != null && !cubemapReplacerPatched)
            {
                cubemapReplacerPatched = true;
                const string main = "SkyboxReplacer.SkyboxReplacer";
                Skip(OtherMods.CubemapReplacer, main, nameof(CubemapReplacerInitializePrefix), true, "Initialize");
                Skip(OtherMods.CubemapReplacer, main, nameof(CubemapReplacerPrefix), true, "SetDayCubemap", "SetNightCubemap");
                Skip(OtherMods.CubemapReplacer, main, nameof(CubemapReplacerPrefix), false, "MinimizeHorizon", "SetOuterSpaceCubemap");
                Skip(OtherMods.CubemapReplacer, "SkyboxReplacer.CubemapMonitor", nameof(CubemapReplacerPrefix), false, "Update", "OnDestroy");
            }
            if (OtherMods.RealGlass != null && OtherMods.RealGlass != realGlassPatched)
            {
                realGlassPatched = OtherMods.RealGlass;
                RenderIt.Extras.RealGlassScreenSize.Patch(new Harmony(HarmonyId), realGlassPatched);
            }
        }

        // required: false = only some versions of that mod have it
        private static void Skip(Assembly assembly, string typeName, string prefix, bool required, params string[] methods)
        {
            Harmony harmony = new Harmony(HarmonyId);
            foreach (string name in methods)
            {
                try
                {
                    Type type = assembly.GetType(typeName, false);
                    MethodInfo method = type != null ? AccessTools.Method(type, name) : null;
                    if (method != null) harmony.Patch(method, prefix: new HarmonyMethod(typeof(Patcher), prefix));
                    else if (required) Debug.LogWarning("[Render It! Plus] " + typeName + "." + name + " not found: another version of that mod?");
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[Render It! Plus] " + typeName + "." + name + " not patched: " + e.Message);
                }
            }
        }

        // False = the other mod's method is skipped
        private static bool PlayItLocationPrefix()
        {
            return !(Loading.InGame && !MasterSwitch.Off && ModConfig.Instance.LocationOverride);
        }

        private static bool PlayItGameSpeedPrefix()
        {
            return !(Loading.InGame && RenderIt.Extras.SpeedController.HoldsGameSpeed);
        }

        // Decided once per level, when that mod starts: its other methods also run while the level is being unloaded.
        // In the editors Render It! Plus does nothing, so that mod works as usual.
        private static bool cubemapReplacerSkipped;

        private static bool CubemapReplacerInitializePrefix()
        {
            cubemapReplacerSkipped = OtherMods.InCity;
            return !cubemapReplacerSkipped;
        }

        private static bool CubemapReplacerPrefix()
        {
            return !cubemapReplacerSkipped;
        }
    }
}