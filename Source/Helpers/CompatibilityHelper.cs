namespace RenderIt.Helpers
{
    // Other mods that write the same game values: the matching section of Render It! Plus is switched off
    // (FeatureManager). Names are assembly names in lower case. The mods Render It! Plus has priority over, and those
    // that switch it off completely, are in OtherMods.
    public static class CompatibilityHelper
    {
        public static readonly string[] LIGHT_COLORS_MANIPULATING_MODS = { "daylightclassic", "softershadows" };

        public static readonly string[] FOG_MANIPULATING_MODS = { "fogoptions", "daylightclassic" };

        public static bool IsAnyLightColorsManipulatingModsEnabled()
        {
            return ModUtils.IsAnyModsEnabled(LIGHT_COLORS_MANIPULATING_MODS);
        }

        public static bool IsAnyFogManipulatingModsEnabled()
        {
            return ModUtils.IsAnyModsEnabled(FOG_MANIPULATING_MODS);
        }
    }
}
