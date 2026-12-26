using CitiesHarmony.API;
using ICities;
using RenderIt.Helpers;
using System.Reflection;

namespace RenderIt
{
    public class ModInfo : IUserMod
    {
        public string Name => "Render It! Plus";
        public string Description => "Render It! with GTAO, contact shadows, aerial perspective, cubemaps, game speed and dynamic resolution for ReShade";

        public void OnEnabled()
        {
            ShippedDefaults.SeedOnce();   // before any settings file is read
            HarmonyHelper.DoOnHarmonyReady(() => Patcher.Sync());
        }

        public void OnDisabled()
        {
            if (HarmonyHelper.IsHarmonyInstalled)
            {
                Patcher.UnpatchAll();
            }
        }

        public void OnSettingsUI(UIHelperBase helper)
        {
            UIHelperBase group;
            bool selected;

            AssemblyName assemblyName = Assembly.GetExecutingAssembly().GetName();

            group = helper.AddGroup(Name + " - " + assemblyName.Version.Major + "." + assemblyName.Version.Minor);

            OtherMods.Detect();
            if (OtherMods.Blocked) helper.AddGroup("NOT ACTIVE, this mod is enabled and has priority: " + OtherMods.BlockingNames);

            selected = ModConfig.Instance.ShowButton;
            group.AddCheckbox("Show Button", selected, sel =>
            {
                ModConfig.Instance.ShowButton = sel;
                ModConfig.Instance.Save();
            });

            group.AddSpace(10);

            group.AddButton("Reset Positioning of Panel", () =>
            {
                ModProperties.Instance.ResetPanelPosition();
            });

            group.AddSpace(10);

            group.AddButton("Reset Positioning of Button", () =>
            {
                ModProperties.Instance.ResetButtonPosition();
            });

            // Just titles, as a reminder.
            helper.AddGroup("Stays off while Relight, Lumina or Render It! is enabled: they have priority");
            helper.AddGroup("Has priority over Play It!, Theme Mixer, Cubemap Replacer and Fog Controller for the values it sets");
            helper.AddGroup("Disable the separate GTAO, Physical Bloom and Local Clarity mods: they are built in");

            group = helper.AddGroup("Features");

            selected = ModConfig.Instance.AutomaticColorCorrectionOverride;
            group.AddCheckbox("Automatic Color Correction Override", selected, sel =>
            {
                ModConfig.Instance.AutomaticColorCorrectionOverride = sel;
                ModConfig.Instance.Save();
            });
        }
    }
}