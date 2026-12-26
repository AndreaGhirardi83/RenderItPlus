// "Everything off" switch of Render It! Plus (top left of the panel, Alt+Shift+R): for before/after comparisons.
// Off = every effect of this mod off and the game's own values back (lighting, sky, colours, fog, shadows,
// textures, cubemaps, vanilla bloom / tonemapper / LUT, the game's anti-aliasing, Unity's own sun shadow pass). Runtime only: never saved,
// profiles are not touched, so switching back on restores the active profile exactly.
// Not covered: dynamic resolution (the camera setup ReShade relies on; at factor 1 and 1 row per pixel it changes nothing) and
// game speed. Local clarity and Physical Bloom (built in) are included.
using System;
using RenderIt.Managers;

namespace RenderIt
{
    public static class MasterSwitch
    {
        public static bool Off { get; private set; }

        // UI follows (checkbox) when the hotkey is used.
        public static event Action Changed;

        public static void Set(bool off)
        {
            if (off == Off) return;
            Off = off;
            RenderIt.Helpers.TextureHelper.MasterSwitchChanged();
            ProfileManager.Instance.Apply();
            SyncBloom();
            if (Changed != null) Changed();
        }

        // Physical Bloom has no switch of its own for this: off = the component disabled (buffer detached, the game's
        // bloom given back as it was found; the vanilla values set by Apply decide it).
        private static void SyncBloom()
        {
            UnityEngine.Camera cam = CameraUtils.GetCityCamera();
            PhysicalBloom.PhysicalBloomBehaviour bloom = cam != null ? cam.GetComponent<PhysicalBloom.PhysicalBloomBehaviour>() : null;
            if (bloom != null) bloom.enabled = !Off;
        }

        public static void Toggle()
        {
            Set(!Off);
        }

        // Start of a level: the switch is a runtime comparison tool, a city must not start with everything off
        // because the previous one was left that way. Nothing is applied and nobody is notified (no component of
        // the mod exists yet). Not done at level unloading: ModManager and the camera components can still run in
        // that frame, and ModManager.Update would take the AO that OFF switched off for a choice made in the GTAO
        // panel and write it into the active profile.
        public static void ResetForNewLevel()
        {
            Off = false;
        }
    }
}
