// "Extra" tab of Render It! Plus: sky, vanilla tonemapper, AgX and dithering, anisotropic filtering,
// aerial perspective, local exposure, local clarity, sun step, sun shadows, contact shadows, bounce light, cubemaps,
// game speed and time of day, sun and place, dynamic resolution.
using System;
using System.Collections.Generic;
using ColossalFramework;
using ColossalFramework.UI;
using RenderIt.Extras;
using RenderIt.Managers;
using UnityEngine;

namespace RenderIt.Panels
{
    public partial class MainPanel
    {
        private void CreateExtraTab(UIPanel tab)
        {
            try
            {
                // Scrollable content (too many controls for the panel height).
                UIScrollablePanel panel = UIUtils.CreateScrollablePanel(tab, "ExtraScrollablePanel");
                panel.width = tab.width - 25f;
                panel.height = tab.height;
                panel.relativePosition = new Vector3(0f, 0f);
                panel.autoLayout = true;
                panel.autoLayoutStart = LayoutStart.TopLeft;
                panel.autoLayoutDirection = LayoutDirection.Vertical;
                panel.autoLayoutPadding.left = 5;
                panel.autoLayoutPadding.right = 0;
                panel.autoLayoutPadding.top = 0;
                panel.autoLayoutPadding.bottom = 8;
                panel.scrollWheelDirection = UIOrientation.Vertical;
                panel.builtinKeyNavigation = true;
                panel.clipChildren = true;

                UIScrollbar scrollbar = UIUtils.CreateScrollbar(tab, "ExtraScrollbar");
                scrollbar.width = 20f;
                scrollbar.height = panel.height;
                scrollbar.relativePosition = new Vector3(tab.width - 22f, 0f);
                scrollbar.orientation = UIOrientation.Vertical;
                scrollbar.incrementAmount = 38f;

                UISlicedSprite track = UIUtils.CreateSlicedSprite(scrollbar, "ExtraScrollbarTrack");
                track.width = scrollbar.width;
                track.height = scrollbar.height;
                track.relativePosition = Vector3.zero;
                track.spriteName = "ScrollbarTrack";
                track.fillDirection = UIFillDirection.Vertical;

                UISlicedSprite thumb = UIUtils.CreateSlicedSprite(scrollbar, "ExtraScrollbarThumb");
                thumb.width = scrollbar.width - 6f;
                thumb.relativePosition = new Vector3(3f, 0f);
                thumb.spriteName = "ScrollbarThumb";
                thumb.fillDirection = UIFillDirection.Vertical;

                panel.verticalScrollbar = scrollbar;
                scrollbar.trackObject = track;
                scrollbar.thumbObject = thumb;

                // Mac/Linux or no Direct3D 11: the shaders of these effects cannot run, so say it instead of
                // leaving controls that seem broken (RenderItPlusBundle logs why, once).
                if (!RenderItPlusBundle.Available)
                {
                    UILabel notice = UIUtils.CreateLabel(panel, "ExtraBundleNotice",
                        "Effects of this tab need the Windows (Direct3D 11) shader bundle: not available on this system");
                    notice.width = panel.width - 10f;
                    notice.textColor = new Color32(160, 160, 160, 255);
                    notice.wordWrap = true;     // may take two lines: CreateLabel's fixed 20 px height would cut them
                    notice.autoHeight = true;
                }

                // ---------------- Sky ----------------
                CreateSkySection(panel);
                UIUtils.CreateDivider(panel, "ExtraSkyDivider", _ingameAtlas);

                // ---------------- Vanilla tonemapper ----------------
                UIUtils.CreateTitle(panel, "ExtraVanillaTMTitle", "Vanilla tonemapping").width = panel.width - 10f;
                _tmBright = AddProfileSlider(panel, "ExtraVanillaTMBrightness", "Brightness (x vanilla)",
                    "Multiplies the game tonemapper's 'boost'. Only used while vanilla tonemapping is on.",
                    0.5f, 2f, 0.01f, ProfileManager.Instance.ActiveProfile.VanillaTonemapBrightness, 1f,
                    v => "x" + v.ToString("0.00"), v => ProfileManager.Instance.ActiveProfile.VanillaTonemapBrightness = v);
                _tmGamma = AddProfileSlider(panel, "ExtraVanillaTMGamma", "Gamma (x vanilla)",
                    "Multiplies the game tonemapper's gamma.",
                    0.7f, 1.3f, 0.01f, ProfileManager.Instance.ActiveProfile.VanillaTonemapGamma, 1f,
                    v => "x" + v.ToString("0.00"), v => ProfileManager.Instance.ActiveProfile.VanillaTonemapGamma = v);
                _tmContrast = AddProfileSlider(panel, "ExtraVanillaTMContrast", "Contrast",
                    "0 = as in the game. Positive: stronger toe and shoulder of the curve.",
                    -1f, 1f, 0.01f, ProfileManager.Instance.ActiveProfile.VanillaTonemapContrast, 0f,
                    v => (v > 0 ? "+" : "") + v.ToString("0.00"), v => ProfileManager.Instance.ActiveProfile.VanillaTonemapContrast = v);
                UIUtils.CreateDivider(panel, "ExtraVanillaTMDivider", _ingameAtlas);

                // ---------------- AgX and dithering ----------------
                UIUtils.CreateTitle(panel, "ExtraAgXTitle", "AgX and dithering").width = panel.width - 10f;
                UICheckBox dither = UIUtils.CreateCheckBox(panel, "ExtraDitheringCheckBox", _ingameAtlas, "Dithering", ModConfig.Instance.DitheringEnabled);
                dither.tooltip = "Adds invisible noise (1/255) before the image is reduced to 8 bits: no banding in skies,\n" +
                                 "haze and smooth walls. Needs Color Grading on. Check dark night scenes: if you see grain, turn it off.";
                dither.eventCheckChanged += (component, value) =>
                {
                    ModConfig.Instance.DitheringEnabled = value; ModConfig.Instance.Save(); ProfileManager.Instance.Apply();
                };
                AddSlider(panel, "ExtraAgXSaturation", "AgX saturation",
                    "Choose AgX as the tonemapper in Color Grading. 1 = as designed; AgX is a little\n" +
                    "less saturated than ACES in bright colours, raise it slightly if you prefer.",
                    0.5f, 1.5f, 0.01f, ModConfig.Instance.AgXSaturation, 1f, v => v.ToString("0.00"),
                    v => { ModConfig.Instance.AgXSaturation = v; ProfileManager.Instance.Apply(); });
                AddSlider(panel, "ExtraAgXExposure", "AgX exposure (EV)",
                    "Exposure before AgX. AgX shows mid grey brighter than ACES: about -1 gives the same mid tones\n" +
                    "(highlights then stay a little lower). 0 = no change.",
                    -3f, 3f, 0.05f, ModConfig.Instance.AgXExposure, 0f, v => (v > 0 ? "+" : "") + v.ToString("0.00"),
                    v => { ModConfig.Instance.AgXExposure = v; ProfileManager.Instance.Apply(); });
                AddSlider(panel, "ExtraAgXShadowLift", "AgX shadow lift (% of mid grey)",
                    "Opens the dark shadows that AgX crushes (CS1 shadows are lit only by the sky: very dark and blue).\n" +
                    "Lifts dark values before AgX (pure black and the deepest corners stay black): shadows open and lose the blue\n" +
                    "cast, sunlit walls and sky barely change. 0 = AgX as designed.",
                    0f, 20f, 0.5f, ModConfig.Instance.AgXShadowLift, 0f, v => v.ToString("0.0") + "%",
                    v => { ModConfig.Instance.AgXShadowLift = v; ProfileManager.Instance.Apply(); });
                AddSlider(panel, "ExtraAgXShadowSaturation", "AgX shadow saturation",
                    "0 = the darks are never more saturated than the scene, as with a camera (default). 1 = AgX as designed: its curve,\n" +
                    "applied to each channel, adds saturation in the darks (about 1.1-1.5x from 2 to 6 stops under mid grey).\n" +
                    "Highlights and their path to white do not change.",
                    0f, 1f, 0.05f, ModConfig.Instance.AgXShadowSaturation, 0f, v => v.ToString("0.00"),
                    v => { ModConfig.Instance.AgXShadowSaturation = v; ProfileManager.Instance.Apply(); });
                AddSlider(panel, "ExtraAgXToe", "AgX toe softness",
                    "How the darks reach black. 0 = AgX as designed: a steep toe, everything under ~0.3% of white ends\n" +
                    "in the first 1-2 levels (looks clipped, more so with ambient occlusion). Higher = the darks fade to black\n" +
                    "gradually and keep detail; mid grey gets slightly darker (0.75: about -4%), highlights do not change. Try 0.5-0.75.",
                    0f, 1f, 0.05f, ModConfig.Instance.AgXToeSoftness, 0f, v => v.ToString("0.00"),
                    v => { ModConfig.Instance.AgXToeSoftness = v; ProfileManager.Instance.Apply(); });
                UIUtils.CreateDivider(panel, "ExtraAgXDivider", _ingameAtlas);

                UICheckBox forceAniso = UIUtils.CreateCheckBox(panel, "ExtraForceAnisoCheckBox", _ingameAtlas, "Anisotropic 16x on every texture", ModConfig.Instance.ForceAniso16);
                forceAniso.tooltip = "Unity's global switch: 16x on every texture, also those of other mods (Intersection Marking Tool,\n" +
                                     "Procedural Objects) and textures created later, which the per-category levels never reach.\n" +
                                     "Per-category levels below 16 are raised. Costs a little GPU, nothing on the CPU.\n" +
                                     "A texture without mipmaps still shimmers at a grazing angle: filtering cannot fix that.";
                forceAniso.eventCheckChanged += (component, value) =>
                {
                    ModConfig.Instance.ForceAniso16 = value; ModConfig.Instance.Save(); ProfileManager.Instance.Apply();
                };
                UIUtils.CreateDivider(panel, "ExtraForceAnisoDivider", _ingameAtlas);

                // ---------------- Aerial perspective ----------------
                CreateAerialSection(panel);
                UIUtils.CreateDivider(panel, "ExtraAerialDivider", _ingameAtlas);

                // ---------------- Physical bloom (same order as in the frame: aerial, bloom, local exposure) ----------------
                CreateBloomSection(panel);
                UIUtils.CreateDivider(panel, "ExtraBloomDivider", _ingameAtlas);

                // ---------------- Local exposure ----------------
                CreateLocalExposureSection(panel);
                UIUtils.CreateDivider(panel, "ExtraLocalExposureDivider", _ingameAtlas);

                // ---------------- Local clarity ----------------
                CreateClaritySection(panel);
                UIUtils.CreateDivider(panel, "ExtraClarityDivider", _ingameAtlas);

                // ---------------- Contact shadows ----------------
                CreateContactShadowsSection(panel);
                UIUtils.CreateDivider(panel, "ExtraContactDivider", _ingameAtlas);

                // ---------------- Bounce light ----------------
                CreateBounceLightSection(panel);
                UIUtils.CreateDivider(panel, "ExtraBounceDivider", _ingameAtlas);

                // ---------------- Cubemap ----------------
                UIUtils.CreateTitle(panel, "ExtraCubemapTitle", "Cubemap").width = panel.width - 10f;
                AddCubemapDropDown(panel, "Day", CubemapSlot.Day);
                AddCubemapDropDown(panel, "Night", CubemapSlot.Night);
                AddCubemapDropDown(panel, "Outer space (above the clouds)", CubemapSlot.OuterSpace);
                UIUtils.CreateDivider(panel, "ExtraCubemapDivider", _ingameAtlas);

                // ---------------- Speed ----------------
                UIUtils.CreateTitle(panel, "ExtraSpeedTitle", "Speed").width = panel.width - 10f;

                AddSlider(panel, "ExtraGameSpeed", "Game speed (1 = normal)",
                    "Multiplies the speed of the whole game (Time.timeScale). Right-click: back to 1.\n" +
                    "If not 1 it replaces Play It!'s game speed; at 1 Play It! sets it, if enabled.",
                    0.01f, 3f, 0.01f, ModConfig.Instance.GameSpeed, 1f,
                    v => v.ToString("0.00") + "x",
                    v => { ModConfig.Instance.GameSpeed = v; });

                AddSlider(panel, "ExtraDayTime", "Time of day",
                    "Moves the cycle to this hour and re-applies it on every load. With day/night stopped (-1) it stays there.\n" +
                    "Right-click: don't set (use the time from the save).",
                    -0.5f, 24f, 0.25f, ModConfig.Instance.DayTimeHour < 0f ? -0.5f : ModConfig.Instance.DayTimeHour, -0.5f,
                    v => v < 0f ? "from save" : ((int)v).ToString("00") + ":" + ((int)((v - (int)v) * 60f)).ToString("00"),
                    v =>
                    {
                        ModConfig.Instance.DayTimeHour = v < 0f ? -1f : v;
                        if (v >= 0f) SpeedController.SetDayTimeHour(v);
                    });

                AddSlider(panel, "ExtraDayNightSpeed", "Day/night speed",
                    "0 = as in the game, -1 = time of day stopped, 1-23 = faster cycle. Right-click: back to 0.\n" +
                    "If not 0 it replaces Play It!'s day/night speed; at 0 Play It! sets it, if enabled.",
                    -1f, 23f, 0.5f, ModConfig.Instance.DayNightSpeed, 0f,
                    v => v == 0f ? "game" : v < 0f ? "stopped" : v.ToString("0.0"),
                    v => { ModConfig.Instance.DayNightSpeed = v; });

                // ---------------- Sun and place (sky shader values: no cost) ----------------
                AddSlider(panel, "ExtraSunSize", "Sun size (x theme)",
                    "Size of the sun disc in the sky, as a multiple of the theme's. Right-click: as in the theme.",
                    0.1f, 5f, 0.05f, ModConfig.Instance.SunSizeScale, 1f,
                    v => "x" + v.ToString("0.00"),
                    v => { ModConfig.Instance.SunSizeScale = v; RenderIt.Extras.SunAndPlace.Apply(); });

                UICheckBox glowCheck = UIUtils.CreateCheckBox(panel, "ExtraSunGlowCheckBox", _ingameAtlas,
                    "Set the sun glow (instead of the theme's)", ModConfig.Instance.SunGlowOverride);
                glowCheck.tooltip = "Off = the theme's value.";
                glowCheck.eventCheckChanged += (component, value) =>
                {
                    ModConfig.Instance.SunGlowOverride = value; ModConfig.Instance.Save(); RenderIt.Extras.SunAndPlace.Apply();
                };
                AddSlider(panel, "ExtraSunGlow", "Sun glow (corona)",
                    "How concentrated the glow around the sun is: higher = smaller, sharper corona; lower = wide halo.\n" +
                    "Right-click: the theme's value.",
                    0f, 0.995f, 0.001f, ModConfig.Instance.SunGlow, Mathf.Min(RenderIt.Extras.SunAndPlace.ThemeSunGlow, 0.995f),
                    v => v.ToString("0.000"),
                    v => { ModConfig.Instance.SunGlow = v; RenderIt.Extras.SunAndPlace.Apply(); });

                UICheckBox placeCheck = UIUtils.CreateCheckBox(panel, "ExtraLocationCheckBox", _ingameAtlas,
                    "Set latitude and longitude (instead of the map's)", ModConfig.Instance.LocationOverride);
                placeCheck.tooltip = "Changes the path of the sun (height at noon, sunrise and sunset direction). Off = the map's values.\n" +
                                     "Street and building lights may still follow the game clock, not the sun. Limited to +-80 degrees.\n" +
                                     "Ticked, it replaces the location of Play It! and Theme Mixer; off, theirs is used if they are enabled.";
                placeCheck.eventCheckChanged += (component, value) =>
                {
                    ModConfig.Instance.LocationOverride = value; ModConfig.Instance.Save(); RenderIt.Extras.SunAndPlace.Apply();
                };
                AddSlider(panel, "ExtraLatitude", "Latitude (degrees, north +)",
                    "Milan 45.5, Rome 41.9, London 51.5. Right-click: 45.5.",
                    -80f, 80f, 0.1f, ModConfig.Instance.Latitude, 45.5f,
                    v => v.ToString("0.0"),
                    v => { ModConfig.Instance.Latitude = v; RenderIt.Extras.SunAndPlace.Apply(); });
                AddSlider(panel, "ExtraLongitude", "Longitude (degrees, east +)",
                    "Milan 9.2, Rome 12.5, London -0.1. Right-click: 9.2.",
                    -180f, 180f, 0.1f, ModConfig.Instance.Longitude, 9.2f,
                    v => v.ToString("0.0"),
                    v => { ModConfig.Instance.Longitude = v; RenderIt.Extras.SunAndPlace.Apply(); });

                UIUtils.CreateDivider(panel, "ExtraSpeedDivider", _ingameAtlas);

                // ---------------- Dynamic resolution ----------------
                UIUtils.CreateTitle(panel, "ExtraDRTitle", "Dynamic resolution").width = panel.width - 10f;

                UICheckBox drCheck = UIUtils.CreateCheckBox(panel, "ExtraDRCheckBox", _ingameAtlas, "Enable",
                    ModConfig.Instance.DynamicResolutionEnabled);
                drCheck.tooltip = "At factor 1.00 and 1 row per pixel it only gives ReShade the depth buffer, at almost no cost.\n" +
                                  "The city is rendered into its own buffer with its own depth and copied to the screen.\n" +
                                  "ReShade then finds the depth without 'Copy depth buffer before clear operations'.";
                drCheck.eventCheckChanged += (component, value) =>
                {
                    if (ModConfig.Instance.DynamicResolutionEnabled == value) return;
                    ModConfig.Instance.DynamicResolutionEnabled = value;
                    ModConfig.Instance.Save();
                    SyncDynamicResolution();
                };
                // If it turns itself off (Lumina, camera taken over by another mod) the checkbox follows.
                _drSelfDisabled = () => { if (drCheck != null) drCheck.isChecked = false; };
                DynamicResolution.SelfDisabled = _drSelfDisabled;

                UICheckBox halfCheck = UIUtils.CreateCheckBox(panel, "ExtraDRHalfCheckBox", _ingameAtlas, "16-bit buffer (like Lumina)",
                    ModConfig.Instance.DynamicResolutionHalfFloat);
                halfCheck.tooltip = "Recommended. With the game's HDR camera the scene is rendered straight into the buffer,\n" +
                                    "with its depth. Untick it only to test whether ReShade still finds the depth.";
                halfCheck.eventCheckChanged += (component, value) =>
                {
                    ModConfig.Instance.DynamicResolutionHalfFloat = value;
                    ModConfig.Instance.Save();
                    SyncDynamicResolution();
                };

                // The size as rendered (the GPU's limits may lower the factor and the rows) and the video memory it adds
                Func<float, string> renderSize = v =>
                {
                    int rows = Mathf.Clamp(ModConfig.Instance.DynamicResolutionRows, 1, DynamicResolution.MaxRows);
                    DynamicResolution.Limit(ref v, ref rows);
                    int w = Mathf.RoundToInt(Screen.width * v), h = Mathf.RoundToInt(Screen.height * v) * rows;
                    float gb = DynamicResolution.MemoryGB(w, h) - DynamicResolution.MemoryGB(Screen.width, Screen.height);
                    return w + "x" + h + " " + gb.ToString("+0.0;-0.0;0.0") + " GB";
                };
                // The buffer is recreated when the slider is released, not on every drag step (with the wheel, on every notch).
                AddSlider(panel, "ExtraDRFactor", "Resolution factor",
                    "Below 1 = fewer pixels (more FPS), above 1 = supersampling. Right-click: back to 1.\n" +
                    "The number of GB is an estimate of the video memory added, with every effect on. If it does not fit together with\n" +
                    "the city, the game falls to a few FPS: factor and rows are lowered to what the GPU can hold, but a large city may leave less.\n" +
                    "With the cubic filters any factor works well: 1.5 costs about half of 2.",
                    DynamicResolution.MinFactor, DynamicResolution.MaxFactor, 0.05f, ModConfig.Instance.DynamicResolutionFactor, 1f,
                    renderSize,
                    v => { ModConfig.Instance.DynamicResolutionFactor = v; },
                    v => SyncDynamicResolution());

                Action showSize = () =>
                {
                    UILabel size = panel.Find<UILabel>("ExtraDRFactorNumeral");
                    if (size != null) size.text = renderSize(ModConfig.Instance.DynamicResolutionFactor);
                };

                UILabel rl = UIUtils.CreateLabel(panel, "ExtraDRRowsLabel", "Rows per pixel (steadier horizontal lines)");
                rl.width = panel.width - 10f;
                rl.tooltip = "More rows only, same columns: a 3840x2160 screen with 3 rows is rendered at 3840x6480. They multiply the\n" +
                             "factor: keep it at 1 (1.5 with 3 rows is almost 7 times the pixels).\n" +
                             "Thin lines that are almost horizontal (cornices, beams, far railings) flicker less than with the same\n" +
                             "number of pixels spent on the factor: 3 rows cost 3/4 of factor 2 and are steadier. Vertical lines do not\n" +
                             "gain. Keep FXAA Plus or SMAA on: FXAA and Default smooth vertical lines less, and\n" +
                             "\"No antialiasing at factor 2 or more\" below, if ticked, switches them off from factor 2.\n" +
                             "The game's bloom, depth of field and tilt-shift come out squashed (Physical Bloom does not). ReShade may need its depth\n" +
                             "buffer's aspect ratio check off.";
                UIDropDown rdd = UIUtils.CreateDropDown(panel, "ExtraDRRowsDropDown", _ingameAtlas);
                rdd.items = new[] { "1 (off)", "2", "3", "4" };
                rdd.selectedIndex = Mathf.Clamp(ModConfig.Instance.DynamicResolutionRows, 1, DynamicResolution.MaxRows) - 1;
                rdd.tooltip = rl.tooltip;
                rdd.eventSelectedIndexChanged += (component, index) =>
                {
                    if (index < 0 || index >= DynamicResolution.MaxRows) return;
                    ModConfig.Instance.DynamicResolutionRows = index + 1;
                    ModConfig.Instance.Save();
                    showSize();
                    SyncDynamicResolution();
                };

                UILabel fl = UIUtils.CreateLabel(panel, "ExtraDRFilterLabel", "Filter (factor or rows not 1)");
                fl.width = panel.width - 10f;
                fl.tooltip = "How the big image is reduced to the screen. Every rendered pixel under a screen pixel is weighted,\n" +
                             "at any factor (1.5 works as well as 2), so thin lines (cornices, sills) keep a steady width.\n" +
                             "Sharp: crisp, a faint rim on very hard edges. Balanced: recommended. Soft: least shimmering, a bit softer.\n" +
                             "Bilinear (old): the previous copy, cheapest, flickers more at factors that are not 2 or 4.";
                UIDropDown fdd = UIUtils.CreateDropDown(panel, "ExtraDRFilterDropDown", _ingameAtlas);
                fdd.items = new[] { "Bilinear (old)", "Sharp", "Balanced", "Soft" };
                fdd.selectedIndex = Mathf.Clamp(ModConfig.Instance.DynamicResolutionFilter, 0, 3);
                fdd.tooltip = fl.tooltip;
                fdd.eventSelectedIndexChanged += (component, index) =>
                {
                    if (index < 0 || index > 3) return;
                    ModConfig.Instance.DynamicResolutionFilter = index;
                    ModConfig.Instance.Save();
                    SyncDynamicResolution();
                };

                if (RealGlassScreenSize.Available)
                {
                    UICheckBox glassCheck = UIUtils.CreateCheckBox(panel, "ExtraDRGlassCheckBox", _ingameAtlas,
                        "Real Glass reflections at screen size", ModConfig.Instance.DynamicResolutionGlassAtScreenSize);
                    glassCheck.tooltip = "Recommended. When the city is rendered larger than the screen, the reflections of Real Glass & Water in the glass and\n" +
                                         "in the water keep about the detail they have without dynamic resolution, and take no more video memory: at 4K\n" +
                                         "about 0.5 GB less with 2 rows, 0.9 with 3 rows, 1.6 at factor 1.5 with 2 rows.";
                    glassCheck.eventCheckChanged += (component, value) =>
                    {
                        ModConfig.Instance.DynamicResolutionGlassAtScreenSize = value;
                        ModConfig.Instance.Save();
                        showSize();
                        SyncDynamicResolution();
                    };
                }

                UICheckBox noAACheck = UIUtils.CreateCheckBox(panel, "ExtraDRNoAACheckBox", _ingameAtlas,
                    "No antialiasing at factor 2 or more", ModConfig.Instance.DynamicResolutionNoAA);
                noAACheck.tooltip = "While the factor in use is 2 or more, every antialiasing is switched off (the game's SMAA,\n" +
                                    "FXAA and TAA of PostProcessing, SMAA and FXAA Plus): the supersampling already smooths the edges,\n" +
                                    "and they would work on 4 times the pixels. The profile keeps its AA choice and gets it back below 2.";
                noAACheck.eventCheckChanged += (component, value) =>
                {
                    ModConfig.Instance.DynamicResolutionNoAA = value;
                    ModConfig.Instance.Save();
                };

            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] MainPanel:CreateExtraTab -> Exception: " + e.Message);
            }
        }

        private Action _drSelfDisabled;

        // Panel destroyed: don't leave our callback (and through it the destroyed controls) in the static hook.
        private void ReleaseExtraTab()
        {
            if (_drSelfDisabled != null && DynamicResolution.SelfDisabled == _drSelfDisabled)
            {
                DynamicResolution.SelfDisabled = null;
            }
            _drSelfDisabled = null;
        }

        // ---------------- Aerial perspective ----------------

        // Presets: visibility (km), haze scale height (m), Angstrom exponent, single-scattering albedo.
        private static readonly string[] AerialPresetNames =
        {
            "Choose a preset...",
            "After rain / dry north wind (80 km)",
            "Clear spring day (35 km)",
            "Light haze (15 km)",
            "Heavy summer haze (6 km)",
            "UE5 default (very clean air, ~217 km)"
        };
        private static readonly float[][] AerialPresets =
        {
            null,
            new[] { 80f, 1000f, 1.4f, 0.93f },
            new[] { 35f, 1200f, 1.3f, 0.90f },
            new[] { 15f, 1400f, 1.1f, 0.88f },
            new[] { 6f, 1500f, 0.9f, 0.85f },
            new[] { 217f, 1200f, 0f, 0.90f }
        };

        private void CreateAerialSection(UIComponent panel)
        {
            ModConfig c = ModConfig.Instance;
            UIUtils.CreateTitle(panel, "ExtraAerialTitle", "Aerial perspective").width = panel.width - 10f;

            UICheckBox on = UIUtils.CreateCheckBox(panel, "ExtraAerialCheckBox", _ingameAtlas, "Enable", c.AerialEnabled);
            on.tooltip = "Air and haze between the camera and objects: far away contrast drops and colours shift towards the sky.\n" +
                         "Physically based (Rayleigh + Mie, UE5 coefficients). Consider turning off the game's 3D fog (Fog section).";
            on.eventCheckChanged += (component, value) => { c.AerialEnabled = value; c.Save(); };

            UILabel pl = UIUtils.CreateLabel(panel, "ExtraAerialPresetLabel", "Preset");
            pl.width = panel.width - 10f;
            UIDropDown dd = UIUtils.CreateDropDown(panel, "ExtraAerialPresetDropDown", _ingameAtlas);
            dd.items = AerialPresetNames;
            dd.selectedIndex = 0;

            UISlider vis = AddSlider(panel, "ExtraAerialVisibility", "Visibility (km)",
                "Distance at which a dark object blends into the horizon (meteorological definition, Koschmieder).\n" +
                "Real values: 80+ km after rain, 20-40 km on a clear spring day, 5-10 km in heavy haze.",
                2f, 250f, 0.5f, c.AerialVisibilityKm, 35f, v => v.ToString("0.0") + " km", v => c.AerialVisibilityKm = v);
            UISlider haze = AddSlider(panel, "ExtraAerialHazeHeight", "Haze height (m)",
                "Aerosol scale height: haze density halves about every 0.7 times this value.\n" +
                "In daytime the mixed layer is 1-2 km deep; early in the morning it is lower.",
                100f, 4000f, 50f, c.AerialHazeHeight, 1200f, v => v.ToString("0") + " m", v => c.AerialHazeHeight = v);
            UISlider ang = AddSlider(panel, "ExtraAerialAngstrom", "Haze colour (Angstrom)",
                "0 = grey haze (large droplets, humidity), 1-1.5 = continental aerosol (slightly bluish).",
                0f, 2.5f, 0.05f, c.AerialAngstrom, 1.3f, v => v.ToString("0.00"), v => c.AerialAngstrom = v);
            UISlider alb = AddSlider(panel, "ExtraAerialMieAlbedo", "Haze albedo",
                "How much light the haze scatters instead of absorbing. 0.83-0.95 for typical continental haze; lower = dark smog.",
                0.3f, 1f, 0.01f, c.AerialMieAlbedo, 0.9f, v => v.ToString("0.00"), v => c.AerialMieAlbedo = v);
            AddSlider(panel, "ExtraAerialMieG", "Glow towards the sun (g)",
                "Haze anisotropy: higher = brighter haze when looking towards the sun. UE5: 0.8.",
                0f, 0.95f, 0.01f, c.AerialMieG, 0.8f, v => v.ToString("0.00"), v => c.AerialMieG = v);
            AddSlider(panel, "ExtraAerialAir", "Air density (Rayleigh)",
                "1 = standard air at sea level: the blue of distant mountains.",
                0f, 4f, 0.05f, c.AerialAirDensity, 1f, v => "x" + v.ToString("0.00"), v => c.AerialAirDensity = v);
            AddSlider(panel, "ExtraAerialIntensity", "Intensity",
                "Multiplies the scattered light (like UE's 'Luminance Factor'). 1 = physical, 0 = effect off.",
                0f, 3f, 0.01f, c.AerialIntensity, 1f, v => "x" + v.ToString("0.00"), v => c.AerialIntensity = v);
            AddSlider(panel, "ExtraAerialAmbient", "Skylight in the haze",
                "Weight of the skylight (multiple scattering). Lower it if the haze looks too bright in shaded areas.",
                0f, 3f, 0.01f, c.AerialAmbient, 1f, v => "x" + v.ToString("0.00"), v => c.AerialAmbient = v);
            AddSlider(panel, "ExtraAerialDistanceScale", "Distance scale",
                "Like UE's 'View Distance Scale': >1 makes the city look bigger and farther. 1 = real CS1 scale.",
                0.1f, 10f, 0.05f, c.AerialDistanceScale, 1f, v => "x" + v.ToString("0.00"), v => c.AerialDistanceScale = v);
            AddSlider(panel, "ExtraAerialStart", "Start distance (m)",
                "No haze closer than this distance to the camera.",
                0f, 2000f, 10f, c.AerialStartDistance, 0f, v => v.ToString("0") + " m", v => c.AerialStartDistance = v);
            AddSlider(panel, "ExtraAerialGround", "Ground level (m)",
                "World height where the density is the ground density (CS1 maps usually sit between 40 and 300 m).",
                0f, 1000f, 5f, c.AerialGroundLevel, 0f, v => v.ToString("0") + " m", v => c.AerialGroundLevel = v);

            UICheckBox match = UIUtils.CreateCheckBox(panel, "ExtraAerialMatchSky", _ingameAtlas, "Match the sky colour (automatic)", c.AerialMatchSky);
            match.tooltip = "The haze takes the colour of the game's sky just above the horizon, measured every frame:\n" +
                            "distant terrain fades into the sky you see, whatever wavelengths, haze or exposure the sky uses.\n" +
                            "Visibility and density still work as before; 'Intensity' has no effect while this is on\n" +
                            "(the brightness is taken from the sky).";
            match.eventCheckChanged += (component, value) => { c.AerialMatchSky = value; c.Save(); };

            UICheckBox skyOff = UIUtils.CreateCheckBox(panel, "ExtraAerialSkyUntouched", _ingameAtlas, "Leave the sky untouched", c.AerialSkyUntouched);
            skyOff.tooltip = "No haze on the sky pixels at all (only terrain and buildings get it).\n" +
                             "Without 'Match the sky colour' the map edge may then show a seam against the sky.";
            skyOff.eventCheckChanged += (component, value) => { c.AerialSkyUntouched = value; c.Save(); };

            UICheckBox apFlip = UIUtils.CreateCheckBox(panel, "ExtraAerialFlipY", _ingameAtlas, "Flip Y (if the haze is upside down)", c.AerialFlipY);
            apFlip.tooltip = "Only use it if the haze follows the screen upside down (thicker at the bottom, on nearby ground).";
            apFlip.eventCheckChanged += (component, value) => { c.AerialFlipY = value; c.Save(); };

            UICheckBox edge = UIUtils.CreateCheckBox(panel, "ExtraAerialEdgeCheckBox", _ingameAtlas, "Thicker haze at the map edges", c.AerialEdgeEnabled);
            edge.tooltip = "Hides the end of the map: beyond the start distance from the centre the haze gets thicker.\n" +
                           "Same colour and light as the aerial perspective, so there is no visible 'wall' of fog.";
            edge.eventCheckChanged += (component, value) => { c.AerialEdgeEnabled = value; c.Save(); };
            AddSlider(panel, "ExtraAerialEdgeVis", "Visibility at the edges (km)",
                "Real visibility inside the edge band (normal haze included). 1.5 km = the end of the map fades into the horizon.\n" +
                "It is also added to the sky just above the horizon, so terrain and sky meet without a seam.",
                0.2f, 30f, 0.1f, c.AerialEdgeVisibilityKm, 1.5f, v => v.ToString("0.0") + " km", v => c.AerialEdgeVisibilityKm = v);
            AddSlider(panel, "ExtraAerialEdgeStart", "Band start (m)",
                "Distance from the map centre. CS1 terrain is visible up to 8640 m from the centre even with only 9 or 25 tiles unlocked\n" +
                "(each tile is 1920 m: 25 tiles = 4800 m from the centre). At 6000 the band only covers the never-playable area.",
                1000f, 8640f, 50f, c.AerialEdgeStart, 6000f, v => v.ToString("0") + " m", v => c.AerialEdgeStart = v);
            AddSlider(panel, "ExtraAerialEdgeRamp", "Blend width (m)",
                "Distance over which the edge haze goes from zero to full density.",
                100f, 5000f, 10f, c.AerialEdgeRamp, 2640f, v => v.ToString("0") + " m", v => c.AerialEdgeRamp = v);

            dd.eventSelectedIndexChanged += (component, index) =>
            {
                if (index <= 0 || index >= AerialPresets.Length) return;
                float[] pr = AerialPresets[index];
                vis.value = pr[0]; haze.value = pr[1]; ang.value = pr[2]; alb.value = pr[3];
                c.Save();
            };
        }

        // ---------------- Local exposure ----------------

        private static readonly string[] LocalExposureViews = { "Off", "Split screen (left: without)", "Change (grey = none, dark = pulled down)" };

        private void CreateLocalExposureSection(UIComponent panel)
        {
            ModConfig c = ModConfig.Instance;
            UIUtils.CreateTitle(panel, "ExtraLocalExposureTitle", "Local exposure").width = panel.width - 10f;

            UICheckBox on = UIUtils.CreateCheckBox(panel, "ExtraLocalExposureCheckBox", _ingameAtlas, "Enable", c.LocalExposureEnabled);
            on.tooltip = "Before the tonemapper, large bright areas (facades in the sun) are pulled down as a whole while their\n" +
                         "detail is kept, so the tonemapper no longer flattens plaster and window frames. Mid tones stay as they are.\n" +
                         "Same idea as Unreal Engine 5's Local Exposure. Works with any tonemapper (vanilla, ACES, Neutral, AgX).";
            on.eventCheckChanged += (component, value) => { c.LocalExposureEnabled = value; c.Save(); };

            // Whole image
            AddSlider(panel, "ExtraLocalExposureHighlights", "Highlight contrast",
                "How much bright areas above the start are compressed. 1 = off, 0.6 = recommended, below 0.5 = looks flat.",
                0.3f, 1f, 0.01f, c.LocalExposureHighlightContrast, 0.6f, v => v.ToString("0.00"), v => c.LocalExposureHighlightContrast = v);
            AddSlider(panel, "ExtraLocalExposureHighlightStart", "Highlight start (stops)",
                "Stops above the frame average where compression begins. Lower = also affects brighter mid tones.",
                -1f, 3f, 0.05f, c.LocalExposureHighlightStart, 0.5f, v => (v > 0 ? "+" : "") + v.ToString("0.00"), v => c.LocalExposureHighlightStart = v);
            AddSlider(panel, "ExtraLocalExposureShadows", "Shadow contrast",
                "1 = off. Lower lifts large dark areas anywhere in the image (less contrast between sun and shade);\n" +
                "above 1 deepens them. It does not depend on the distance from the camera.",
                0.5f, 1.5f, 0.01f, c.LocalExposureShadowContrast, 1f, v => v.ToString("0.00"), v => c.LocalExposureShadowContrast = v);
            AddSlider(panel, "ExtraLocalExposureShadowStart", "Shadow start (stops below)",
                "Stops below the frame average where \"Shadow contrast\" begins: 1 = one stop darker than the average.\n" +
                "Higher = only the darkest areas. No effect while Shadow contrast is 1.",
                0f, 3f, 0.05f, c.LocalExposureShadowStart, 1f, v => v.ToString("0.00"), v => c.LocalExposureShadowStart = v);
            AddSlider(panel, "ExtraLocalExposureDetail", "Detail strength",
                "1 = detail kept as it is. Above 1 also adds local contrast (like clarity), in HDR.",
                0.5f, 2f, 0.01f, c.LocalExposureDetail, 1f, v => v.ToString("0.00"), v => c.LocalExposureDetail = v);

            // Highlights near the camera only (street view)
            UIUtils.CreateTitle(panel, "ExtraLocalExposureNearTitle", "Local exposure: highlights up close").width = panel.width - 10f;
            UICheckBox nearOn = UIUtils.CreateCheckBox(panel, "ExtraLocalExposureNearCheckBox", _ingameAtlas,
                "Weaker up close (street view)", c.LocalExposureNearEnabled);
            nearOn.tooltip = "Bright areas near the camera are pulled down less: a sunlit wall right in front of you stays a little\n" +
                             "dazzling, while seen from the air the city keeps the full \"Highlight contrast\". Off = same everywhere.\n" +
                             "Only the highlights: shadows and detail are treated the same at every distance.";
            nearOn.eventCheckChanged += (component, value) => { c.LocalExposureNearEnabled = value; c.Save(); };
            AddSlider(panel, "ExtraLocalExposureNearHighlights", "Highlight contrast up close",
                "Highlight contrast used up to \"Up close until\". 1 = no compression near the camera.",
                0.3f, 1f, 0.01f, c.LocalExposureNearHighlightContrast, 0.85f, v => v.ToString("0.00"), v => c.LocalExposureNearHighlightContrast = v);
            AddSlider(panel, "ExtraLocalExposureNearDistance", "Up close until (m)",
                "Distance from the camera within which the up-close value is used.",
                0f, 1000f, 10f, c.LocalExposureNearDistance, 100f, v => v.ToString("0") + " m", v => c.LocalExposureNearDistance = v);
            AddSlider(panel, "ExtraLocalExposureFarDistance", "Full effect from (m)",
                "From this distance on, \"Highlight contrast\" is used in full; smooth blend in between.",
                50f, 3000f, 10f, c.LocalExposureFarDistance, 500f, v => v.ToString("0") + " m", v => c.LocalExposureFarDistance = v);

            UIUtils.CreateTitle(panel, "ExtraLocalExposureAdvancedTitle", "Local exposure: advanced").width = panel.width - 10f;
            AddSlider(panel, "ExtraLocalExposureRadius", "Radius (px at 1080p)",
                "Size of the smooth base. Larger = whole facades treated as one area. Scales with resolution.",
                8f, 80f, 1f, c.LocalExposureRadius, 48f, v => v.ToString("0") + " px", v => c.LocalExposureRadius = v);
            AddSlider(panel, "ExtraLocalExposureEdge", "Edge threshold (stops)",
                "Brightness steps larger than this are kept as edges (sun/shade, building/sky): no halos.\n" +
                "Lower = fewer halos, but fine detail gets compressed too.",
                0.25f, 3f, 0.05f, c.LocalExposureEdge, 0.7f, v => v.ToString("0.00"), v => c.LocalExposureEdge = v);
            AddSlider(panel, "ExtraLocalExposureAdaptation", "Adaptation time (s)",
                "Smoothing of the frame average, so the effect does not pump while the camera moves.",
                0.05f, 5f, 0.05f, c.LocalExposureAdaptation, 1f, v => v.ToString("0.00") + " s", v => c.LocalExposureAdaptation = v);

            UILabel vl = UIUtils.CreateLabel(panel, "ExtraLocalExposureViewLabel", "Debug view");
            vl.width = panel.width - 10f;
            UIDropDown dd = UIUtils.CreateDropDown(panel, "ExtraLocalExposureViewDropDown", _ingameAtlas);
            dd.items = LocalExposureViews;
            dd.selectedIndex = Mathf.Clamp(c.LocalExposureView, 0, 2);
            dd.eventSelectedIndexChanged += (component, index) => { if (index < 0 || index > 2) return; c.LocalExposureView = index; c.Save(); };
        }

        // ---------------- Local clarity ----------------
        // The controls come from LocalClarityControls (one list, as in the old separate mod); its settings stay in
        // LocalClarity.xml, saved by themselves half a second after each change. They sit in their own container so
        // "Reset to defaults" can rebuild them with the new values.

        private UIPanel _clarityBox;
        private bool _clarityRebuild;

        private void CreateClaritySection(UIComponent panel)
        {
            // The separate mod draws it and owns LocalClarity.xml: these controls would edit settings nothing draws
            // and save over that mod's file
            if (!Loading.BuiltInClarity)
            {
                UIUtils.CreateTitle(panel, "ExtraClarityTitle", "Local clarity").width = panel.width - 10f;
                UILabel off = UIUtils.CreateLabel(panel, "ExtraClarityOffLabel", "The separate Local Clarity mod is enabled and does the local clarity. Disable that mod to use the built-in one.");
                off.width = panel.width - 10f;
                off.wordWrap = true;
                off.autoHeight = true;
                return;
            }
            _clarityBox = UIUtils.CreatePanel(panel, "ExtraClarityBox");
            _clarityBox.width = panel.width - 5f;
            _clarityBox.autoLayout = true;
            _clarityBox.autoLayoutDirection = LayoutDirection.Vertical;
            _clarityBox.autoLayoutPadding = new RectOffset(0, 0, 0, 8);
            _clarityBox.autoFitChildrenVertically = true;
            BuildClarityControls();
        }

        private void BuildClarityControls()
        {
            if (_clarityBox == null) return;
            while (_clarityBox.components.Count > 0)
            {
                UIComponent child = _clarityBox.components[0];
                _clarityBox.RemoveUIComponent(child);
                UnityEngine.Object.Destroy(child.gameObject);
            }
            LocalClarity.LocalClarityControls.Build(new ClaritySink(this, _clarityBox));
        }

        private sealed class ClaritySink : LocalClarity.IClarityControlSink
        {
            private readonly MainPanel _owner;
            private readonly UIComponent _box;
            private int _n;

            public ClaritySink(MainPanel owner, UIComponent box) { _owner = owner; _box = box; }

            private string Name(string kind) { return "ExtraClarity" + kind + (_n++); }

            public void Group(string title)
            {
                // the first group is the effect itself: named as the feature in this panel
                if (title == "Clarity") title = "Local clarity";
                UIUtils.CreateTitle(_box, Name("Title"), title).width = _box.width - 10f;
            }

            public void Check(string text, bool value, Action<bool> set)
            {
                UICheckBox cb = UIUtils.CreateCheckBox(_box, Name("Check"), _owner._ingameAtlas, text, value);
                cb.eventCheckChanged += (component, v) => set(v);
            }

            public void Drop(string text, string[] items, int value, Action<int> set)
            {
                UIUtils.CreateLabel(_box, Name("DropLabel"), text).width = _box.width - 10f;
                UIDropDown dd = UIUtils.CreateDropDown(_box, Name("Drop"), _owner._ingameAtlas);
                dd.items = items;
                dd.selectedIndex = Mathf.Clamp(value, 0, items.Length - 1);
                dd.eventSelectedIndexChanged += (component, index) => { if (index >= 0 && index < items.Length) set(index); };
            }

            public void Slider(string text, float min, float max, float step, float value, string fmt, Action<float> set)
            {
                // right-click on the slider: back to the value it had when the panel was opened. Short label (the row
                // also holds the value and the number field), the full text as tooltip, as for Physical bloom.
                _owner.AddSlider(_box, Name("Slider"), Short(text), text, min, max, step, value, value, v => v.ToString(fmt), set, null, false, false);
            }

            private static string Short(string text)
            {
                int i = text.IndexOf(" (", StringComparison.Ordinal);
                return i > 0 ? text.Substring(0, i) : text;
            }

            public void Button(string text, Action click)
            {
                UIButton b = UIUtils.CreatePanelButton(_box, Name("Button"), _owner._ingameAtlas, text);
                b.width = 160f;
                b.eventClick += (component, eventParam) =>
                {
                    if (eventParam.used) return;
                    eventParam.Use();
                    component.Unfocus();
                    click();
                    _owner._clarityRebuild = true;   // show the new values on the next frame (the button is rebuilt too)
                };
            }
        }

        // ---------------- Physical bloom ----------------
        // Formerly the separate Physical Bloom mod; replaces PostProcessing's bloom. The controls come from
        // PhysicalBloomControls; the settings stay in PhysicalBloom.xml (global, not in the
        // profile), saved by themselves half a second after each change. Own container, so "Swap" and "Reset" can
        // rebuild the controls with the new values.

        private UIPanel _bloomBox;
        private bool _bloomRebuild;

        private void CreateBloomSection(UIComponent panel)
        {
            if (!Loading.BuiltInBloom)
            {
                UIUtils.CreateTitle(panel, "ExtraBloomTitle", "Physical bloom").width = panel.width - 10f;
                UILabel off = UIUtils.CreateLabel(panel, "ExtraBloomOffLabel", "The separate Physical Bloom mod is enabled and does the bloom (BL panel). Disable that mod to use the built-in one.");
                off.width = panel.width - 10f;
                off.wordWrap = true;     // two lines: CreateLabel's fixed 20 px height would cut them
                off.autoHeight = true;
                return;
            }
            _bloomBox = UIUtils.CreatePanel(panel, "ExtraBloomBox");
            _bloomBox.width = panel.width - 5f;
            _bloomBox.autoLayout = true;
            _bloomBox.autoLayoutDirection = LayoutDirection.Vertical;
            _bloomBox.autoLayoutPadding = new RectOffset(0, 0, 0, 8);
            _bloomBox.autoFitChildrenVertically = true;
            BuildBloomControls();
        }

        private void BuildBloomControls()
        {
            if (_bloomBox == null) return;
            while (_bloomBox.components.Count > 0)
            {
                UIComponent child = _bloomBox.components[0];
                _bloomBox.RemoveUIComponent(child);
                UnityEngine.Object.Destroy(child.gameObject);
            }
            PhysicalBloom.PhysicalBloomControls.Build(new BloomSink(this, _bloomBox));
            if (_optionsBloomCheckBox != null) _optionsBloomCheckBox.isChecked = PhysicalBloom.PhysicalBloomSettings.Instance.Enabled;
        }

        private sealed class BloomSink : PhysicalBloom.IBloomControlSink
        {
            private readonly MainPanel _owner;
            private readonly UIComponent _box;
            private int _n;

            public BloomSink(MainPanel owner, UIComponent box) { _owner = owner; _box = box; }

            private string Name(string kind) { return "ExtraBloom" + kind + (_n++); }

            // "Intensity (fraction of light scattered; ...)": the part before the brackets is the label, the whole
            // text the tooltip (the label row also holds the value and the number field)
            private static string Short(string text)
            {
                int i = text.IndexOf(" (", StringComparison.Ordinal);
                return i > 0 ? text.Substring(0, i) : text;
            }

            public void Group(string title)
            {
                // the first group is the effect itself: named as the feature in this panel
                if (title == "Lens bloom") title = "Physical bloom";
                UIUtils.CreateTitle(_box, Name("Title"), title).width = _box.width - 10f;
            }

            public void Check(string text, bool value, Action<bool> set)
            {
                UICheckBox cb = UIUtils.CreateCheckBox(_box, Name("Check"), _owner._ingameAtlas, text, value);
                cb.eventCheckChanged += (component, v) =>
                {
                    set(v);
                    // the Post Processing tab shows the same switch
                    if (text == "Enabled" && _owner._optionsBloomCheckBox != null) _owner._optionsBloomCheckBox.isChecked = v;
                };
            }

            public void Drop(string text, string[] items, int value, Action<int> set)
            {
                UIUtils.CreateLabel(_box, Name("DropLabel"), text).width = _box.width - 10f;
                UIDropDown dd = UIUtils.CreateDropDown(_box, Name("Drop"), _owner._ingameAtlas);
                dd.items = items;
                dd.selectedIndex = Mathf.Clamp(value, 0, items.Length - 1);
                dd.eventSelectedIndexChanged += (component, index) => { if (index >= 0 && index < items.Length) set(index); };
            }

            public void Slider(string text, float min, float max, float step, float value, float def, string fmt, Action<float> set)
            {
                // right-click on the bar: back to the default, which is shown next to it
                _owner.AddSlider(_box, Name("Slider"), Short(text), text, min, max, step, value, def, v => v.ToString(fmt), set, null, true, false);
            }

            public void Button(string text, Action click)
            {
                UIButton b = UIUtils.CreatePanelButton(_box, Name("Button"), _owner._ingameAtlas, text);
                b.width = 300f;
                b.eventClick += (component, eventParam) =>
                {
                    if (eventParam.used) return;
                    eventParam.Use();
                    component.Unfocus();
                    click();
                    _owner._bloomRebuild = true;   // show the new values on the next frame (the button is rebuilt too)
                };
            }
        }

        // ---------------- Contact shadows ----------------

        private void CreateContactShadowsSection(UIComponent panel)
        {
            ModConfig c = ModConfig.Instance;
            UIUtils.CreateTitle(panel, "ExtraSunStepTitle", "Sun shadow stability").width = panel.width - 10f;
            AddSlider(panel, "ExtraSunStep", "Sun step (degrees)",
                "The sun stays still until it has moved by this angle: removes shadow flickering when the camera is still.\n" +
                "0.05 = default. 0 = off: the game's flickering comes back. Don't combine with another mod that also moves or holds the sun.\nRight-click: back to 0.05.",
                0f, 1f, 0.01f, c.SunStepDegrees, 0.05f, v => v <= 0f ? "off" : v.ToString("0.00") + " deg",
                v => c.SunStepDegrees = v);
            UIUtils.CreateDivider(panel, "ExtraSunStepDivider", _ingameAtlas);

            CreateSunShadowsSection(panel);
            UIUtils.CreateDivider(panel, "ExtraSunShadowsDivider", _ingameAtlas);

            CreatePhysicalLightSection(panel);
            UIUtils.CreateDivider(panel, "ExtraPhysicalLightDivider", _ingameAtlas);

            CreateGroundSheenSection(panel);
            UIUtils.CreateDivider(panel, "ExtraGroundSheenDivider", _ingameAtlas);

            UIUtils.CreateTitle(panel, "ExtraContactTitle", "Contact shadows").width = panel.width - 10f;

            UICheckBox on = UIUtils.CreateCheckBox(panel, "ExtraContactCheckBox", _ingameAtlas, "Enable", c.ContactShadowsEnabled);
            on.tooltip = "Small sharp sun shadows where the shadow map is too coarse: bases of buildings, props, trees, cars.\n" +
                         "They only affect direct sunlight (not ambient light), so they complement fine AO.";
            on.eventCheckChanged += (component, value) => { c.ContactShadowsEnabled = value; c.Save(); };

            AddSlider(panel, "ExtraContactStrength", "Strength",
                "1 = full shadow. Right-click: back to 1.",
                0f, 1f, 0.01f, c.ContactShadowsStrength, 1f, v => v.ToString("0.00"), v => c.ContactShadowsStrength = v);
            AddSlider(panel, "ExtraContactTrees", "On trees (x the rest)",
                "Contact shadows on tree foliage, relative to the rest. 0 = none on trees, 1 = same as everywhere.\n" +
                "Trees are detected like in the GTAO (game normals): the threshold is the GTAO 'Tree detection threshold'.\n" +
                "Shadows cast BY trees onto the ground are kept.",
                0f, 1f, 0.01f, c.ContactShadowsTrees, 0f, v => "x" + v.ToString("0.00"), v => c.ContactShadowsTrees = v);
            AddSlider(panel, "ExtraContactLength", "Length up close (m)",
                "How far to search towards the sun. Longer = wider contact shadows but more errors behind objects.",
                0.1f, 10f, 0.05f, c.ContactShadowsLength, 1.5f, v => v.ToString("0.00") + " m", v => c.ContactShadowsLength = v);
            AddSlider(panel, "ExtraContactLengthPerM", "Length per metre",
                "Metres of extra length per metre of distance from the camera (0.004 = +4 m at 1 km).",
                0f, 0.02f, 0.0005f, c.ContactShadowsLengthPerMeter, 0.004f, v => v.ToString("0.0000"), v => c.ContactShadowsLengthPerMeter = v);
            AddSlider(panel, "ExtraContactPixels", "Maximum length (pixels)",
                "Limits cost and errors when the ray gets long on screen. Pixels measured at 1080p:\nthey scale automatically to 4K and dynamic resolution.",
                4f, 256f, 1f, c.ContactShadowsMaxPixels, 64f, v => v.ToString("0") + " px", v => c.ContactShadowsMaxPixels = v);
            AddSlider(panel, "ExtraContactSteps", "Steps",
                "Samples along the ray. 8 = fast, 12 = recommended, 16+ = less noise.",
                4f, 32f, 1f, c.ContactShadowsSteps, 12f, v => v.ToString("0"), v => c.ContactShadowsSteps = v);
            AddSlider(panel, "ExtraContactThickness", "Object thickness (m)",
                "Assumed thickness of what is visible. Too high: shadow halos behind poles and trees.",
                0.05f, 5f, 0.05f, c.ContactShadowsThickness, 0.5f, v => v.ToString("0.00") + " m", v => c.ContactShadowsThickness = v);
            AddSlider(panel, "ExtraContactThicknessPerM", "Thickness per metre",
                "Metres of extra thickness per metre of distance.",
                0f, 0.02f, 0.0005f, c.ContactShadowsThicknessPerMeter, 0.004f, v => v.ToString("0.0000"), v => c.ContactShadowsThicknessPerMeter = v);
            AddSlider(panel, "ExtraContactBias", "Bias with distance",
                "Raise it if dots or stripes of shadow appear on flat surfaces (self-shadowing).",
                0f, 0.01f, 0.0001f, c.ContactShadowsBiasPerMeter, 0.0005f, v => v.ToString("0.0000"), v => c.ContactShadowsBiasPerMeter = v);
            AddSlider(panel, "ExtraContactMaxDist", "Maximum distance (m)",
                "They fade out towards this distance from the camera (last 25%).",
                100f, 8000f, 50f, c.ContactShadowsMaxDistance, 1500f, v => v.ToString("0") + " m", v => c.ContactShadowsMaxDistance = v);

            UICheckBox dbg = UIUtils.CreateCheckBox(panel, "ExtraContactDebug", _ingameAtlas, "Debug: show contact shadows only", c.ContactShadowsDebug);
            dbg.tooltip = "Replaces the sun shadows with the contact shadows alone, for tuning.\nWhile it is on, normal shadows disappear (also at night and in other views).";
            dbg.eventCheckChanged += (component, value) => { c.ContactShadowsDebug = value; c.Save(); };

            UICheckBox flip = UIUtils.CreateCheckBox(panel, "ExtraContactFlipY", _ingameAtlas, "Flip Y (if the shadows point the wrong way)", c.ContactShadowsFlipY);
            flip.tooltip = "Only use it if, in debug view, the shadows don't line up with the objects.";
            flip.eventCheckChanged += (component, value) => { c.ContactShadowsFlipY = value; c.Save(); };
        }

        // ---------------- Bounce light ----------------

        private void CreateBounceLightSection(UIComponent panel)
        {
            ModConfig c = ModConfig.Instance;
            UIUtils.CreateTitle(panel, "ExtraBounceTitle", "Bounce light").width = panel.width - 10f;

            UICheckBox on = UIUtils.CreateCheckBox(panel, "ExtraBounceCheckBox", _ingameAtlas, "Enable", c.BounceLightEnabled);
            on.tooltip = "Light bounced between surfaces (diffuse global illumination, computed from the image): sunlit ground and\n" +
                         "walls light up the shaded surfaces around them and tint them with their colour.\n" +
                         "Where a surface covers the sky, its light takes the place of the ambient light from there, near and\n" +
                         "far (the ambient occlusion only looks nearby). Works alone or with the ambient occlusion, best set to\n" +
                         "'Darken only the ambient light'. While this is on, the occlusion's own estimate\n" +
                         "('Nearby bounced light') is not used and its contrast is 1: the bounce computed here replaces both\n" +
                         "(except on trees with 'AO on trees' below 1, where this effect is off).";
            on.eventCheckChanged += (component, value) => { c.BounceLightEnabled = value; c.Save(); };

            AddSlider(panel, "ExtraBounceIntensity", "Bounced light intensity",
                "How much light the surfaces send back. 1 = a surface reflects what its texture shows. 0.55 (default) =\n" +
                "everyday materials. 0 = none (only the occlusion below is left). Right-click: back to 0.55.",
                0f, BounceLight.MaxIntensity, 0.05f, c.BounceLightIntensity, 0.55f, v => v.ToString("0.00"), v => c.BounceLightIntensity = v);
            AddSlider(panel, "ExtraBounceOcclusion", "Occlusion strength",
                "How dark the surfaces around leave a point by covering the sky's light. 1 (default) = as much as they\n" +
                "cover. Lower = lighter shadows, 0 = none; higher = darker. The bounced light does not change with it.\n" +
                "Right-click: back to 1.",
                0f, BounceLight.MaxOcclusion, 0.05f, c.BounceLightOcclusion, 1f, v => v.ToString("0.00"), v => c.BounceLightOcclusion = v);
            AddSlider(panel, "ExtraBounceMinAmbient", "Minimum ambient light",
                "The share of the ambient light that the most covered places keep, such as the ground under a parked\n" +
                "car, which can otherwise come out plain black. It only lifts what is darker than itself or close\n" +
                "to it; the rest of the occlusion stays as it is. 0 = no minimum. Right-click: back to 0.10.",
                0f, BounceLight.MaxMinAmbient, 0.01f, c.BounceLightMinAmbient, 0.1f, v => v.ToString("0.00"), v => c.BounceLightMinAmbient = v);
            AddSlider(panel, "ExtraBounceGroundColor", "Ground color light",
                "With bounce light on, the light a surface gets from below is the bounce found around it, in place\n" +
                "of the 'Ground' ambient colour. This gives a part of that light back to the ground colour:\n" +
                "in full on surfaces facing down (cornices, balconies), half on walls, none on what faces up.\n" +
                "With a darker ground colour, raise it to darken the undersides (walls half as much).\n" +
                "0 (default) = all bounce, 1 = all ground colour. Right-click: back to 0.",
                0f, 1f, 0.05f, c.BounceLightGroundColor, 0f, v => v.ToString("0.00"), v => c.BounceLightGroundColor = v);
            AddSlider(panel, "ExtraBounceRadius", "Radius (m)",
                "How far a surface can be and still send its light and colour (on screen the search stops at the edge\n" +
                "of the image). A short radius costs a little less and keeps the light near the corners.\n" +
                "Right-click: back to 40.",
                BounceLight.MinRadius, BounceLight.MaxRadius, 5f, c.BounceLightRadius, 40f, v => v.ToString("0"), v => c.BounceLightRadius = v);

            UILabel ql = UIUtils.CreateLabel(panel, "ExtraBounceQualityLabel", "Quality");
            ql.width = panel.width - 10f;
            ql.tooltip = "Directions searched around each point, 12 steps each way. More = less grain, more GPU.\n" +
                         "Low searches half of Medium's directions: as accurate, with more grain, which only the temporal accumulation smooths.";
            UIDropDown dd = UIUtils.CreateDropDown(panel, "ExtraBounceQualityDropDown", _ingameAtlas);
            dd.items = BounceLight.QualityNames;
            dd.selectedIndex = Mathf.Clamp(c.BounceLightQuality, 0, BounceLight.QualityNames.Length - 1);
            dd.eventSelectedIndexChanged += (component, index) =>
            {
                if (index < 0 || index >= BounceLight.QualityNames.Length) return;
                c.BounceLightQuality = index; c.Save();
            };

            UICheckBox half = UIUtils.CreateCheckBox(panel, "ExtraBounceHalfRes", _ingameAtlas, "Half resolution (instead of a quarter)", c.BounceLightHalfResolution);
            half.tooltip = "The bounce is computed on a reduced grid: a quarter of the resolution by default (the light is soft,\n" +
                           "it rarely shows). Half resolution follows small objects better and costs about 4 times as much.";
            half.eventCheckChanged += (component, value) => { c.BounceLightHalfResolution = value; c.Save(); };

            UICheckBox smooth = UIUtils.CreateCheckBox(panel, "ExtraBounceSmooth", _ingameAtlas, "Extra smoothing", c.BounceLightSmooth);
            smooth.tooltip = "A second, wider blur that removes the remaining grain. It never crosses edges or corners.";
            smooth.eventCheckChanged += (component, value) => { c.BounceLightSmooth = value; c.Save(); };

            UICheckBox shapes = UIUtils.CreateCheckBox(panel, "ExtraBounceShapes", _ingameAtlas, "Real building shapes", c.BounceLightShapes);
            shapes.tooltip = "The image only shows the front of things. Off: the depth behind the visible face is a guess, 2 m at most.\n" +
                             "On: the buildings' own low-detail models tell where each building ends, so it hides the light and the sky\n" +
                             "as far as it really reaches (up to 2 km from the camera); a hidden face sends what the faces on screen\n" +
                             "turned the same way send nearby, and the sun only where it is lit. Everything else (trees, vehicles,\n" +
                             "roads, props, procedural objects) keeps the guess.\n" +
                             "The models are prepared on another CPU core; the main thread adds about two draw calls per 256 m\n" +
                             "block of city in view (typically 20-80 blocks). Some extra video memory: the models of the whole city.";
            shapes.eventCheckChanged += (component, value) => { c.BounceLightShapes = value; c.Save(); };

            UICheckBox sunMap = UIUtils.CreateCheckBox(panel, "ExtraBounceSunMap", _ingameAtlas, "Sun's shadow map", c.BounceLightSunMap);
            sunMap.tooltip = "To make the sun's shadows the game also draws the scene as the sun sees it, with what the screen does not\n" +
                             "show: the top of a canopy seen from below, a building beside the screen whose shadow falls into it.\n" +
                             "On: where the screen finds nothing between a surface and the sky, one or three rays per direction are also\n" +
                             "followed through that second view, and what stops them hides the sky and sends light as a hidden surface\n" +
                             "(sunlit or shaded as the map says). Used where the map is finer than half a metre: the closer the camera,\n" +
                             "the further out. No cost on the main thread; on the graphics card one copy of the map per frame\n" +
                             "(16 MB of video memory) and the extra rays (see the quality below). Needs Direct3D 11 and the sun's\n" +
                             "shadows on.";
            sunMap.eventCheckChanged += (component, value) => { c.BounceLightSunMap = value; c.Save(); };

            UILabel sunQl = UIUtils.CreateLabel(panel, "ExtraBounceSunQualityLabel", "Sun's shadow map: quality");
            sunQl.width = panel.width - 10f;
            sunQl.tooltip = "Rays followed through the sun's shadow map and steps of each: one ray per direction towards the sky at Low,\n" +
                            "three at Medium and High.\n" +
                            "The rays are that option's cost on the graphics card: Low reads the map about a fifth as often as High,\n" +
                            "Medium about two thirds. With fewer steps a ray can pass through something thin without noticing: the sky\n" +
                            "stays open there, as with the option off.";
            UIDropDown sunDd = UIUtils.CreateDropDown(panel, "ExtraBounceSunQualityDropDown", _ingameAtlas);
            sunDd.items = BounceLight.SunQualityNames;
            sunDd.selectedIndex = Mathf.Clamp(c.BounceLightSunQuality, 0, BounceLight.SunQualityNames.Length - 1);
            sunDd.eventSelectedIndexChanged += (component, index) =>
            {
                if (index < 0 || index >= BounceLight.SunQualityNames.Length) return;
                c.BounceLightSunQuality = index; c.Save();
            };

            UICheckBox dbg = UIUtils.CreateCheckBox(panel, "ExtraBounceDebug", _ingameAtlas, "Debug: show the bounce light only", c.BounceLightDebug);
            dbg.tooltip = "Shows only the light added by this effect (what a white surface would receive from it), without the scene\n" +
                          "and without the ambient light it takes away.";
            dbg.eventCheckChanged += (component, value) => { c.BounceLightDebug = value; c.Save(); };

            UICheckBox lightDbg = UIUtils.CreateCheckBox(panel, "ExtraBounceDebugLight", _ingameAtlas, "Debug: show all the light on a plain grey scene", c.BounceLightDebugLight);
            lightDbg.tooltip = "The scene as if every surface were the same grey: the sun, the sky, the shadows, this effect's light and, in\n" +
                               "its \"ambient light only\" mode, the ambient occlusion. What the textures are multiplied by, without the\n" +
                               "textures (and without their relief). In place of the debug view above.";
            lightDbg.eventCheckChanged += (component, value) => { c.BounceLightDebugLight = value; c.Save(); };

            UICheckBox sunDbg = UIUtils.CreateCheckBox(panel, "ExtraBounceSunDebug", _ingameAtlas, "Debug: show the sun's shadow map as read", c.BounceLightSunDebug);
            sunDbg.tooltip = "With \"Sun's shadow map\" on: the map as this effect reads it, in place of the image (and of the debug view\n" +
                             "above). Bright where it says the sun arrives, dark where it says shadow: the two must fall on the game's own\n" +
                             "sunlight and shadows. Green: fine texels; towards red: close to the half metre beyond which the map is not\n" +
                             "used; blue: not used there.";
            sunDbg.eventCheckChanged += (component, value) => { c.BounceLightSunDebug = value; c.Save(); };
        }

        // ---------------- Sun shadows (our own shadow pass) ----------------

        private void CreateSunShadowsSection(UIComponent panel)
        {
            ModConfig c = ModConfig.Instance;
            UIUtils.CreateTitle(panel, "ExtraSunShadowsTitle", "Sun shadows").width = panel.width - 10f;

            UICheckBox on = UIUtils.CreateCheckBox(panel, "ExtraSunShadowsCheckBox", _ingameAtlas, "Use the Render It! Plus shadow pass", c.SunShadowsEnabled);
            on.tooltip = "Replaces Unity's sun shadow pass with ours (Direct3D 11). With the options below off it looks like the game.\n" +
                         "Contact shadows (if on) are then computed inside it: cheaper, skipped where the shadow is already full,\n" +
                         "and never darker than the normal shadows. Off = Unity's pass, as before.";
            on.eventCheckChanged += (component, value) => { c.SunShadowsEnabled = value; c.Save(); };

            UICheckBox blend = UIUtils.CreateCheckBox(panel, "ExtraSunShadowsBlend", _ingameAtlas, "Blend between cascades", c.SunShadowsCascadeBlend);
            blend.tooltip = "Hides the line where the shadow map changes resolution (sharper shadows near the camera, coarser further away).\n" +
                            "Costs a second lookup only in the blend band.";
            blend.eventCheckChanged += (component, value) => { c.SunShadowsCascadeBlend = value; c.Save(); };
            AddSlider(panel, "ExtraSunShadowsBlendWidth", "Blend width (% of each cascade)",
                "How wide the blend band is, as a share of each cascade. 10% is usually enough.",
                2f, 50f, 1f, c.SunShadowsBlendWidth * 100f, 10f, v => v.ToString("0") + " %", v => c.SunShadowsBlendWidth = v / 100f);

            UILabel ql = UIUtils.CreateLabel(panel, "ExtraSunShadowsSoftLabel", "Soft shadows (size of the sun)");
            ql.width = panel.width - 10f;
            ql.tooltip = "Shadows sharp where the object touches the ground and softer further away, like the real sun.\n" +
                         "Low / Medium / High = more samples and wider maximum softness (more GPU). Where the softness would be\n" +
                         "smaller than the game's filter, the game's filter is kept.";
            UIDropDown qd = UIUtils.CreateDropDown(panel, "ExtraSunShadowsSoftDropDown", _ingameAtlas);
            qd.items = RenderIt.Extras.SunShadows.QualityNames;
            qd.selectedIndex = Mathf.Clamp(c.SunShadowsSoftQuality, 0, 3);
            qd.eventSelectedIndexChanged += (component, index) => { c.SunShadowsSoftQuality = Mathf.Clamp(index, 0, 3); c.Save(); };
            AddSlider(panel, "ExtraSunShadowsPenumbra", "Softness (x real sun)",
                "1 = the real sun (0.53 degrees wide): the soft edge grows by about 1 cm for every metre between object and\n" +
                "shadow, so at 1 it only shows on long shadows (tall buildings, low sun); elsewhere the game's own filter is\n" +
                "wider and is kept. Higher = softer shadows, as on a hazy day.",
                0.25f, 4f, 0.05f, c.SunShadowsPenumbraScale, 1f, v => "x" + v.ToString("0.00"), v => c.SunShadowsPenumbraScale = v);
        }

        // ---------------- Physical lighting ----------------

        private void CreatePhysicalLightSection(UIComponent panel)
        {
            ModConfig c = ModConfig.Instance;
            UIUtils.CreateTitle(panel, "ExtraPhysicalLightTitle", "Physical lighting").width = panel.width - 10f;

            UICheckBox on = UIUtils.CreateCheckBox(panel, "ExtraPhysicalLightCheckBox", _ingameAtlas, "Use the Render It! Plus lighting pass", c.PhysicalLightEnabled);
            on.tooltip = "Replaces Unity's lighting pass (Direct3D 11): the sun's highlight becomes physical (GGX with Fresnel,\n" +
                         "energy kept, the sun as a 0.53 degree disc, no sparkle from fine normal-map detail). Diffuse light\n" +
                         "and the assets' own normal maps are unchanged. Not together with another mod that replaces it (Light and Shade).";
            on.eventCheckChanged += (component, value) => { c.PhysicalLightEnabled = value; c.Save(); };

            AddSlider(panel, "ExtraPhysicalLightRoughness", "Surface roughness",
                "Buildings, props, vehicles: one roughness for all of them (the game gives the lighting no per-material\n" +
                "value; each asset's specular map only sets how strong its highlight is). Lower = smaller, brighter sun\n" +
                "reflections. 0.35 = the same width as the game's.",
                0.05f, 1f, 0.01f, c.PhysicalLightRoughness, 0.35f, v => v.ToString("0.00"), v => c.PhysicalLightRoughness = v);
            AddSlider(panel, "ExtraPhysicalLightGroundRoughness", "Roads and terrain roughness",
                "Roads, paths, tracks and terrain (the pixels the game itself marks as ground). 0.7 = dry asphalt,\n" +
                "concrete, soil. As the ground gets wet it goes down to 0.35, the width of the game's own highlight there.\n" +
                "The terrain shows a highlight only when wet, most roads too: their specular maps are black.",
                0.05f, 1f, 0.01f, c.PhysicalLightGroundRoughness, 0.7f, v => v.ToString("0.00"), v => c.PhysicalLightGroundRoughness = v);
            AddSlider(panel, "ExtraPhysicalLightStrength", "Highlight strength (x real)",
                "1 = a real dielectric (glass, paint, plaster, asphalt: 4% reflected head-on, more at grazing angles),\n" +
                "on surfaces whose specular map is full.",
                0f, 2f, 0.01f, c.PhysicalLightStrength, 1f, v => "x" + v.ToString("0.00"), v => c.PhysicalLightStrength = v);

            UILabel dl = UIUtils.CreateLabel(panel, "ExtraPhysicalLightDebugLabel", "Debug view");
            dl.width = panel.width - 10f;
            dl.tooltip = "Specular only: the direct diffuse light is removed (ambient and highlights stay).\n" +
                         "Shininess channel: what the game writes for each surface (white = 1, black = 0 on trees).\n" +
                         "Roads and terrain: white where they get their own roughness (black everywhere if not in use:\n" +
                         "dynamic resolution with the game's toolbar visible).";
            UIDropDown dd = UIUtils.CreateDropDown(panel, "ExtraPhysicalLightDebugDropDown", _ingameAtlas);
            dd.items = RenderIt.Extras.PhysicalLight.DebugNames;
            dd.selectedIndex = Mathf.Clamp(c.PhysicalLightDebug, 0, RenderIt.Extras.PhysicalLight.DebugNames.Length - 1);
            dd.eventSelectedIndexChanged += (component, index) => { c.PhysicalLightDebug = index; c.Save(); };
        }

        // ---------------- Sun sheen on asphalt roads ----------------

        private void CreateGroundSheenSection(UIComponent panel)
        {
            ModConfig c = ModConfig.Instance;
            UIUtils.CreateTitle(panel, "ExtraGroundSheenTitle", "Sun sheen on asphalt roads (test)").width = panel.width - 10f;

            UICheckBox on = UIUtils.CreateCheckBox(panel, "ExtraGroundSheenCheckBox", _ingameAtlas, "Enable", c.GroundSheenEnabled);
            on.tooltip = "Dry asphalt shines a little when you look towards the sun. The game cannot show it: the specular maps of the roads\n" +
                         "are black. This adds it to the picture, in direct sun only, with values measured on real roads. It fades out in\n" +
                         "the rain, when the game draws its own. Only on asphalt, that of Ploppable Asphalt included (as props or as Procedural\n" +
                         "Objects): not on terrain, sidewalks, gravel roads, rails or hedges.\n" +
                         "Works with or without \"Physical lighting\". Switched on, it takes a few seconds to cover a large city; a road just\n" +
                         "built can take up to a minute to get it.";
            on.eventCheckChanged += (component, value) => { c.GroundSheenEnabled = value; c.Save(); };

            AddSlider(panel, "ExtraGroundSheenStrength", "Strength",
                "1 = measured dry asphalt. Right-click: back to 1.",
                0f, 2f, 0.01f, c.GroundSheenStrength, 1f, v => "x" + v.ToString("0.00"), v => c.GroundSheenStrength = v);
            AddSlider(panel, "ExtraGroundSheenVariation", "Wheel tracks and patches",
                "Where wheels pass the asphalt is polished and shines more, by the kerb less. From two pictures, one of a lane and one\n" +
                "of plain asphalt, which you can paint again (see the buttons below). 1 = as painted, 0 = the same everywhere.",
                0f, 2f, 0.01f, c.GroundSheenVariation, 1f, v => "x" + v.ToString("0.00"), v => c.GroundSheenVariation = v);
            AddSlider(panel, "ExtraGroundSheenDetail", "Cracks, repairs and stains",
                "The sheen follows the colour of the road as you see it, decals and markings included: weaker on what is darker\n" +
                "than the asphalt around it, a little stronger on what is lighter.\n" +
                "1 = dark marks keep their contrast, more = they stand out, 0 = the sheen covers them.\n" +
                "An assumption, not a measure: a colour does not tell a crack from oil.",
                0f, 2f, 0.01f, c.GroundSheenDetail, 1f, v => "x" + v.ToString("0.00"), v => c.GroundSheenDetail = v);
            AddSlider(panel, "ExtraGroundSheenRoughness", "Roughness",
                "0.80 = measured dry asphalt (0.75 = road class R3, 0.87 = R2, the usual ones for asphalt).\n" +
                "The mean of all roads. Higher = wider and weaker.",
                0.3f, 1f, 0.01f, c.GroundSheenRoughness, 0.8f, v => v.ToString("0.00"), v => c.GroundSheenRoughness = v);
            AddSlider(panel, "ExtraGroundSheenSoften", "Softer with a low sun",
                "0 = as measured: with a low sun in front of you the road shines strongly, as real ones do.\n" +
                "Higher = less of that, a matter of taste. The weak sheen of a high sun changes little.",
                0f, 10f, 0.1f, c.GroundSheenSoften, 0f, v => v.ToString("0.0"), v => c.GroundSheenSoften = v);

            UIButton folder = UIUtils.CreatePanelButton(panel, "ExtraGroundSheenFolderButton", _ingameAtlas, "Open the folder of your pictures");
            folder.width = 280f;
            folder.tooltip = "Makes a folder with copies of the two pictures of worn asphalt, and a text that explains them, and opens it.\n" +
                             "What you paint there is used instead of the mod's own, and stays when the mod is updated.";
            folder.eventClick += (component, e) =>
            {
                string path = RenderIt.Extras.GroundSheenPictures.PrepareOwnFolder();
                if (path != null) ColossalFramework.Utils.OpenInFileBrowser(path);
            };
            UIButton reload = UIUtils.CreatePanelButton(panel, "ExtraGroundSheenReloadButton", _ingameAtlas, "Reload the pictures");
            reload.width = 280f;
            reload.tooltip = "Shows the pictures as they are now in your folder, without leaving the game.";
            reload.eventClick += (component, e) => RenderIt.Extras.GroundSheenPictures.Reload();

            UICheckBox dbg = UIUtils.CreateCheckBox(panel, "ExtraGroundSheenDebug", _ingameAtlas, "Debug: show where it is drawn", c.GroundSheenDebug);
            dbg.tooltip = "With the option on, by day: added in grey on asphalt, lighter where it shines more (wheel tracks), and in dark green\n" +
                          "on the rest of the ground (none there). Buildings, vehicles, trees and the other props must not change.";
            dbg.eventCheckChanged += (component, value) => { c.GroundSheenDebug = value; c.Save(); };
        }

        // ---------------- Sky: presets and simple controls ----------------

        private bool _skyUpdating;
        private UISlider _skyBlue, _skyWarm, _skyHaze, _skyAir, _skyTintR, _skyTintG, _skyTintB;
        private Dictionary<string, UILabel> _skyNumerals;   // the number labels of the sky sliders, by slider name
        private UISlider _tmBright, _tmGamma, _tmContrast;

        private static float SafeRatio(float value, float vanilla)
        {
            if (float.IsNaN(value) || float.IsNaN(vanilla) || Mathf.Abs(vanilla) < 1e-6f) return 1f;
            return value / vanilla;
        }

        private void CreateSkySection(UIComponent panel)
        {
            UIUtils.CreateTitle(panel, "ExtraSkyTitle", "Sky").width = panel.width - 10f;
            SkyPresets.LogVanilla();

            UILabel l = UIUtils.CreateLabel(panel, "ExtraSkyPresetLabel", "Presets (haze levels; wavelengths and air as the game's)");
            l.width = panel.width - 10f;
            UIDropDown presets = UIUtils.CreateDropDown(panel, "ExtraSkyPresetDropDown", _ingameAtlas);
            _skyPresetDropDown = presets;
            presets.items = SkyPresets.Names;
            presets.selectedIndex = -1;
            presets.eventSelectedIndexChanged += (component, index) =>
            {
                if (index < 0 || index >= SkyPresets.All.Length) return;
                SkyPresets.Apply(SkyPresets.All[index], ProfileManager.Instance.ActiveProfile);
                ProfileManager.Instance.Apply();
                RefreshSkyControls();
            };

            float unit = SkyPresets.NmToUnit;
            Profile p = ProfileManager.Instance.ActiveProfile;

            _skyBlue = AddSkySlider(panel, "ExtraSkyBlue", "Blue depth (nm shorter)",
                "How many nm the blue wavelength is shortened (the green by about a third of that), in brackets the wavelength\n" +
                "the sky uses (with the sky tint's shift, as on 'Sky tint: blue').\n" +
                "Positive = bluer, more saturated sky; negative = paler. Not physical (real wavelengths never change):\n" +
                "the presets leave it at 0. For a cleaner, deeper sky lower the haze instead. Right-click: vanilla.",
                -30f, 30f, 1f, (SkyPresets.Vanilla("SkyBlueWaveLength") - p.SkyBlueWaveLength) / unit, 0f,
                v => v == 0f ? "0" : NmShift(v, "SkyBlueWaveLength", ProfileManager.Instance.ActiveProfile.SkyTintB, unit),
                v =>
                {
                    ProfileManager.Instance.ActiveProfile.SkyBlueWaveLength = SkyPresets.Vanilla("SkyBlueWaveLength") - v * unit;
                    ProfileManager.Instance.ActiveProfile.SkyGreenWaveLength = SkyPresets.Vanilla("SkyGreenWaveLength") - 0.35f * v * unit;
                });

            _skyWarm = AddSkySlider(panel, "ExtraSkyWarm", "Horizon warmth (nm shorter)",
                "How many nm the red wavelength is shortened, in brackets the wavelength the sky uses (with the sky tint's\n" +
                "shift, as on 'Sky tint: red'). Positive = warmer horizon, sunrise\n" +
                "and sunset. Not physical (the presets leave it at 0). Right-click: vanilla.",
                -30f, 30f, 1f, (SkyPresets.Vanilla("SkyRedWaveLength") - p.SkyRedWaveLength) / unit, 0f,
                v => v == 0f ? "0" : NmShift(v, "SkyRedWaveLength", ProfileManager.Instance.ActiveProfile.SkyTintR, unit),
                v => { ProfileManager.Instance.ActiveProfile.SkyRedWaveLength = SkyPresets.Vanilla("SkyRedWaveLength") - v * unit; });

            _skyHaze = AddSkySlider(panel, "ExtraSkyHaze", "Haze (Mie, x vanilla)",
                "Suspended particles: white glow around the sun and milky horizon. Right-click: vanilla.",
                0.2f, 4f, 0.05f, SafeRatio(p.SkyMieScattering, SkyPresets.Vanilla("SkyMieScattering")), 1f,
                v => "x" + v.ToString("0.00"),
                v => { ProfileManager.Instance.ActiveProfile.SkyMieScattering = SkyPresets.Vanilla("SkyMieScattering") * v; });

            _skyAir = AddSkySlider(panel, "ExtraSkyAir", "Air density (x vanilla)",
                "Amount of scattering air: higher = deeper sky and redder sunsets. Right-click: vanilla.",
                0.5f, 2f, 0.05f, SafeRatio(p.SkyRayleighScattering, SkyPresets.Vanilla("SkyRayleighScattering")), 1f,
                v => "x" + v.ToString("0.00"),
                v => { ProfileManager.Instance.ActiveProfile.SkyRayleighScattering = SkyPresets.Vanilla("SkyRayleighScattering") * v; });

            // The theme's sky tint (as in Theme Mixer): in the game it shifts each wavelength, it is not a colour filter
            const string tintTip = "The map theme's sky tint, as Theme Mixer shows it. In the game it does not colour the sky: it shifts\n" +
                "this channel's wavelength by +150 nm at 0 to -150 nm at 1 (0.5 = no shift); in brackets the wavelength the\n" +
                "sky really uses. Higher = more of this colour scattered (sky, haze around the sun, ambient colours).\n" +
                "The haze presets set 0.5, so the wavelengths are the real ones; 'Vanilla (game)' gives the theme's back.\n" +
                "Right-click: the theme's value.";
            _skyTintR = AddSkySlider(panel, "ExtraSkyTintR", "Sky tint: red", tintTip,
                0f, 1f, 0.001f, p.SkyTintR, Theme("SkyTintR"),
                v => TintLabel(v, ProfileManager.Instance.ActiveProfile.SkyRedWaveLength, unit),
                v => { ProfileManager.Instance.ActiveProfile.SkyTintR = v; });
            _skyTintG = AddSkySlider(panel, "ExtraSkyTintG", "Sky tint: green", tintTip,
                0f, 1f, 0.001f, p.SkyTintG, Theme("SkyTintG"),
                v => TintLabel(v, ProfileManager.Instance.ActiveProfile.SkyGreenWaveLength, unit),
                v => { ProfileManager.Instance.ActiveProfile.SkyTintG = v; });
            _skyTintB = AddSkySlider(panel, "ExtraSkyTintB", "Sky tint: blue", tintTip,
                0f, 1f, 0.001f, p.SkyTintB, Theme("SkyTintB"),
                v => TintLabel(v, ProfileManager.Instance.ActiveProfile.SkyBlueWaveLength, unit),
                v => { ProfileManager.Instance.ActiveProfile.SkyTintB = v; });
            RefreshSkyNumerals();

            // Sky-only brightness: changes only the sky pixels on screen (Lighting > Exposure, DayNightProperties.m_Exposure,
            // also drives the ambient light of the whole scene).
            ModConfig mc = ModConfig.Instance;
            UICheckBox physSky = UIUtils.CreateCheckBox(panel, "ExtraPhysicalSky", _ingameAtlas, "Physical sky colour", mc.PhysicalSkyColour);
            physSky.tooltip = "The game puts its own tone curve on each colour of the sky separately: blue and green flatten out first,\n" +
                              "so the sky near the horizon turns a washed-out cyan white (grey-cyan once darkened) and the top too deep.\n" +
                              "On: the sky keeps the colours of the game's own light scattering, as linear light for AgX to tone map once\n" +
                              "(about as bright as before). By day only; reflections on water and glass keep the game's sky. Off = the game's sky.";
            physSky.eventCheckChanged += (component, value) => { mc.PhysicalSkyColour = value; mc.Save(); };
            AddSlider(panel, "ExtraSkyOnly", "Sky only brightness (stops)",
                "Darkens (or brightens) ONLY the sky on screen: the light on the city, shadows and ambient do not change.\n" +
                "Unlike Lighting > Exposure, which also changes the light of the whole scene. -1 = half as bright, 0 = off.\n" +
                "Clouds, sun, moon and stars drawn in the sky follow it; reflections on water and glass do not.\n" +
                "With 'Match the sky colour' the far haze follows half of this change (e.g. -1 on the sky = -0.5 on the haze colour).",
                -3f, 1f, 0.05f, mc.SkyOnlyStops, 0f, v => (v > 0 ? "+" : "") + v.ToString("0.00"), v => mc.SkyOnlyStops = v);
            AddSlider(panel, "ExtraSkyOnlyHorizon", "Sky only: keep the horizon (degrees)",
                "The change fades to nothing at the horizon over this angle, so the hazy horizon and the city silhouette\n" +
                "keep their brightness. 0 = the whole sky changes the same.",
                0f, 30f, 0.5f, mc.SkyOnlyHorizonDeg, 5f, v => v.ToString("0.0") + " deg", v => mc.SkyOnlyHorizonDeg = v);
        }

        // The theme's value of a sky setting (0.5 = neutral tint if it was not read)
        private static float Theme(string key)
        {
            float v = SkyPresets.Vanilla(key);
            return float.IsNaN(v) ? 0.5f : v;
        }

        // "0.50 (440 nm)": the tint and the wavelength the sky uses with it (the game's +150 nm .. -150 nm shift)
        private static string TintLabel(float tint, float waveLength, float unit)
        {
            string t = tint.ToString("0.000");
            if (float.IsNaN(waveLength) || float.IsNaN(tint)) return t;
            return t + " (" + (waveLength / unit + 150f - 300f * tint).ToString("0") + " nm)";
        }

        // "+8 (432 nm)": the shift shown on a wavelength slider and the wavelength the sky uses with it (the sky
        // tint's shift included, so it is the same number as on the tint slider of that channel)
        private static string NmShift(float v, string key, float tint, float unit)
        {
            string shift = (v > 0 ? "+" : "") + v.ToString("0");
            float vanilla = SkyPresets.Vanilla(key);
            if (float.IsNaN(vanilla)) return shift;
            float shiftByTint = float.IsNaN(tint) ? 0f : 150f - 300f * tint;
            return shift + " (" + ((vanilla - v * unit) / unit + shiftByTint).ToString("0") + " nm)";
        }

        // The numbers in brackets depend on two sliders each (wavelength and tint): written again after any change
        // of the sky settings, since a slider only redraws its own number when its own value changes.
        private void RefreshSkyNumerals()
        {
            if (_skyNumerals == null) return;
            Profile p = ProfileManager.Instance.ActiveProfile;
            if (p == null) return;
            float unit = SkyPresets.NmToUnit;
            UILabel n;
            // Brackets from the profile's values only (the sliders round to their steps), so the two numbers of a
            // channel are always the same
            if (_skyNumerals.TryGetValue("ExtraSkyBlue", out n) && n != null && _skyBlue != null)
                n.text = Lead(_skyBlue.value) + Effective(p.SkyBlueWaveLength, p.SkyTintB, unit);
            if (_skyNumerals.TryGetValue("ExtraSkyWarm", out n) && n != null && _skyWarm != null)
                n.text = Lead(_skyWarm.value) + Effective(p.SkyRedWaveLength, p.SkyTintR, unit);
            if (_skyNumerals.TryGetValue("ExtraSkyTintR", out n) && n != null && _skyTintR != null)
                n.text = (float.IsNaN(p.SkyTintR) ? _skyTintR.value : p.SkyTintR).ToString("0.000") + Effective(p.SkyRedWaveLength, p.SkyTintR, unit);
            if (_skyNumerals.TryGetValue("ExtraSkyTintG", out n) && n != null && _skyTintG != null)
                n.text = (float.IsNaN(p.SkyTintG) ? _skyTintG.value : p.SkyTintG).ToString("0.000") + Effective(p.SkyGreenWaveLength, p.SkyTintG, unit);
            if (_skyNumerals.TryGetValue("ExtraSkyTintB", out n) && n != null && _skyTintB != null)
                n.text = (float.IsNaN(p.SkyTintB) ? _skyTintB.value : p.SkyTintB).ToString("0.000") + Effective(p.SkyBlueWaveLength, p.SkyTintB, unit);
        }

        private static string Lead(float v)
        {
            return (v > 0 ? "+" : "") + v.ToString("0");
        }

        // " (437 nm)": the wavelength the sky uses (the game's +150 .. -150 nm shift by the tint), or "" if unknown
        private static string Effective(float waveLength, float tint, float unit)
        {
            if (float.IsNaN(waveLength)) return "";
            float shiftByTint = float.IsNaN(tint) ? 0f : 150f - 300f * tint;
            return " (" + (waveLength / unit + shiftByTint).ToString("0") + " nm)";
        }

        private UISlider AddSkySlider(UIComponent panel, string name, string label, string tooltip,
            float min, float max, float step, float value, float resetValue, Func<float, string> format, Action<float> write)
        {
            UISlider s = AddSlider(panel, name, label, tooltip, min, max, step, float.IsNaN(value) ? resetValue : value, resetValue, format,
                v =>
                {
                    if (_skyUpdating) return;
                    write(v);
                    ProfileManager.Instance.Apply();
                    RefreshSkyNumerals();
                    RefreshInheritedFromProfile(ProfileManager.Instance.ActiveProfile, true);   // the Lighting tab's sky sliders
                    ClearSkyPreset();   // no longer that preset; and the same one can be chosen again
                });
            if (_skyNumerals == null) _skyNumerals = new Dictionary<string, UILabel>();
            _skyNumerals[name] = panel.Find<UILabel>(name + "Numeral");
            return s;
        }

        // Slider that writes into the active profile (saved with the profiles).
        private UISlider AddProfileSlider(UIComponent panel, string name, string label, string tooltip,
            float min, float max, float step, float value, float resetValue, Func<float, string> format, Action<float> write)
        {
            return AddSlider(panel, name, label, tooltip, min, max, step, value, resetValue, format,
                v => { if (_skyUpdating) return; write(v); ProfileManager.Instance.Apply(); });
        }

        // Profile change: sync the Extra tab sliders that read the profile.
        private void RefreshExtraFromProfile(Profile p)
        {
            if (p == null) return;
            _skyUpdating = true;
            try
            {
                float unit = SkyPresets.NmToUnit;
                ShowValue(_skyBlue, (SkyPresets.Vanilla("SkyBlueWaveLength") - p.SkyBlueWaveLength) / unit);
                ShowValue(_skyWarm, (SkyPresets.Vanilla("SkyRedWaveLength") - p.SkyRedWaveLength) / unit);
                ShowValue(_skyHaze, SafeRatio(p.SkyMieScattering, SkyPresets.Vanilla("SkyMieScattering")));
                ShowValue(_skyAir, SafeRatio(p.SkyRayleighScattering, SkyPresets.Vanilla("SkyRayleighScattering")));
                ShowValue(_skyTintR, float.IsNaN(p.SkyTintR) ? Theme("SkyTintR") : p.SkyTintR);
                ShowValue(_skyTintG, float.IsNaN(p.SkyTintG) ? Theme("SkyTintG") : p.SkyTintG);
                ShowValue(_skyTintB, float.IsNaN(p.SkyTintB) ? Theme("SkyTintB") : p.SkyTintB);
                ShowValue(_tmBright, p.VanillaTonemapBrightness);
                ShowValue(_tmGamma, p.VanillaTonemapGamma);
                ShowValue(_tmContrast, p.VanillaTonemapContrast);
            }
            finally
            {
                _skyUpdating = false;
            }
            RefreshSkyNumerals();
        }

        // The number of each AddSlider slider, set without writing: the slider raises no event when the new value falls on the
        // step it is already on, and the old number would stay (another profile's, 1.234 instead of 1.23)
        private static void ShowValue(UISlider slider, float value)
        {
            if (slider == null) return;
            slider.value = value;
            Action<float> show = slider.objectUserData as Action<float>;   // set by AddSlider
            if (show != null && !float.IsNaN(value)) show(value);
        }

        // The preset drop-down raises its event only when the index changes: blank it when the sky no longer is that preset.
        private UIDropDown _skyPresetDropDown;

        private void ClearSkyPreset()
        {
            if (_skyPresetDropDown != null && _skyPresetDropDown.selectedIndex != -1) _skyPresetDropDown.selectedIndex = -1;
        }

        // After a preset: sync these sliders and the original ones in the Lighting tab.
        private void RefreshSkyControls()
        {
            Profile p = ProfileManager.Instance.ActiveProfile;
            RefreshExtraFromProfile(p);
            ApplyProfile(p);
        }

        // AO toggled from the GTAO panel or with Alt+Shift+Z: sync the profile checkbox.
        public void SetAmbientOcclusionChecked(bool value)
        {
            if (_optionsAmbientOcclusionCheckBox != null && _optionsAmbientOcclusionCheckBox.isChecked != value)
            {
                _optionsAmbientOcclusionCheckBox.isChecked = value;
            }
        }

        private static void SyncDynamicResolution()
        {
            if (Loading.Host != null)
            {
                DynamicResolution.Sync(Loading.Host);
            }
        }

        private void AddCubemapDropDown(UIComponent panel, string label, CubemapSlot slot)
        {
            string[] codes, labels;
            CubemapReplacer.GetChoices(slot, out codes, out labels);

            UILabel l = UIUtils.CreateLabel(panel, "ExtraCubemap" + slot + "Label", label);
            l.width = panel.width - 10f;

            UIDropDown dd = UIUtils.CreateDropDown(panel, "ExtraCubemap" + slot + "DropDown", _ingameAtlas);
            dd.items = labels;

            string current = slot == CubemapSlot.Day ? ModConfig.Instance.CubemapDay
                           : slot == CubemapSlot.Night ? ModConfig.Instance.CubemapNight
                           : ModConfig.Instance.CubemapOuterSpace;
            dd.selectedIndex = Mathf.Max(0, Array.IndexOf(codes, current));

            dd.eventSelectedIndexChanged += (component, index) =>
            {
                if (index < 0 || index >= codes.Length) return;
                string code = codes[index];
                switch (slot)
                {
                    case CubemapSlot.Day: ModConfig.Instance.CubemapDay = code; break;
                    case CubemapSlot.Night: ModConfig.Instance.CubemapNight = code; break;
                    default: ModConfig.Instance.CubemapOuterSpace = code; break;
                }
                ModConfig.Instance.Save();
                if (CubemapReplacer.Instance != null)
                {
                    CubemapReplacer.Instance.Set(slot, code);
                }
            };
        }

        private UISlider AddSlider(UIComponent panel, string name, string label, string tooltip,
            float min, float max, float step, float value, float resetValue,
            Func<float, string> format, Action<float> onChange, Action<float> onRelease = null, bool showDefault = true, bool saveConfig = true)
        {
            // Number field decimals from the slider step (+1), so 0.0015 doesn't become 0.002.
            int decimals = 1;
            for (float s = step; s < 0.9999f && decimals < 6; s *= 10f) decimals++;
            string numberFormat = "0." + new string('#', decimals);
            UILabel l = UIUtils.CreateLabel(panel, name + "Label", label);
            l.width = panel.width - 10f;
            l.tooltip = tooltip;

            // Readable value (with units) + field to type the exact number.
            UILabel numeral = UIUtils.CreateLabel(l, name + "Numeral", format(value));
            numeral.width = 130f;
            numeral.textAlignment = UIHorizontalAlignment.Right;
            numeral.relativePosition = new Vector3(l.width - numeral.width - 76f, 0f);

            UITextField field = UIUtils.CreateNumberField(l, name + "Field", _ingameAtlas, value.ToString(numberFormat, System.Globalization.CultureInfo.InvariantCulture));
            string initialText = field.text;
            field.relativePosition = new Vector3(l.width - field.width, 0f);
            field.tooltip = "Type the exact value and press Enter (" + min.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                            " .. " + max.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")";

            UISlider slider = UIUtils.CreateSlider(panel, name + "Slider", _ingameAtlas, min, max, step, step, value);
            slider.tooltip = tooltip;

            // Default value shown at the right of the bar (right-click on the bar goes back to it).
            if (showDefault)
            {
                const float defaultWidth = 95f;
                slider.width -= defaultWidth;
                for (int i = 0; i < slider.components.Count; i++)
                {
                    UISlicedSprite track = slider.components[i] as UISlicedSprite;
                    if (track != null) track.width = slider.width;
                }
                string shown = format(resetValue);
                if (shown.Length > 10) shown = resetValue.ToString(numberFormat, System.Globalization.CultureInfo.InvariantCulture);
                UILabel def = UIUtils.CreateLabel(slider, name + "Default", "default " + shown);
                // Not clickable: a click here must not reach the slider (it would jump to the maximum).
                def.isInteractive = false;
                def.textColor = new Color32(160, 160, 160, 255);
                // Sized to its text (measured at once by UILabel), smaller if it would not fit in the 87 px
                // ("default from save" at 0.7 is about 90 px), then right-aligned and centred on the track.
                def.autoSize = true;
                def.textScale = 0.7f;
                if (def.width > defaultWidth - 8f) def.textScale *= (defaultWidth - 8f) / def.width;
                def.relativePosition = new Vector3(slider.width + defaultWidth - def.width, (slider.height - def.height) * 0.5f);
            }

            // Save + onRelease: on mouse release, typed value and mouse wheel. saveConfig false: the value is not in
            // ModConfig, its owner saves it (Physical bloom, Local clarity).
            Action commit = () =>
            {
                if (saveConfig) ModConfig.Instance.Save();
                if (onRelease != null) onRelease(slider.value);
            };

            float exact = value;       // the exact stored value (at creation, then as set by setExact below), until the slider moves
            float raised = float.NaN;  // the value the last change event passed on (setExact checks it)
            string shownText = initialText;   // the text the code last put in the field (focus lost without typing: no write)
            slider.eventValueChanged += (component, v) =>
            {
                exact = float.NaN;
                raised = v;
                numeral.text = format(v);
                if (!field.hasFocus) field.text = shownText = v.ToString(numberFormat, System.Globalization.CultureInfo.InvariantCulture);
                onChange(v);
                // Mouse wheel over the slider: there is no release, so commit here. The wheel is read from Unity's
                // input because UISlider changes its value inside its own wheel handler, before (or without)
                // raising eventMouseWheel.
                if (Input.mouseScrollDelta.y != 0f && MouseOver(slider)) commit();
            };
            // Exact value (typed, or the reset value): the slider step would round it. The step is removed while
            // assigning; if putting the step back rounds the value again, the exact one is passed on afterwards.
            // Whether the exact value reached onChange is told by the events, not by the slider: with an off-step value
            // stored (typed earlier, or loaded) the slider may already sit where the target rounds, and raise nothing.
            Action<float> setExact = target =>
            {
                target = Mathf.Clamp(target, min, max);
                raised = float.NaN;
                float oldStep = slider.stepSize;
                slider.stepSize = 0f;
                slider.value = target;
                slider.stepSize = oldStep;
                if (raised != target)
                {
                    onChange(target);
                    numeral.text = format(target);
                }
                exact = target;
                if (!field.hasFocus) field.text = shownText = target.ToString(numberFormat, System.Globalization.CultureInfo.InvariantCulture);
            };
            Action<float> showNumber = v =>
            {
                exact = v;
                numeral.text = format(v);
                if (!field.hasFocus) field.text = shownText = v.ToString(numberFormat, System.Globalization.CultureInfo.InvariantCulture);
            };
            slider.objectUserData = showNumber;   // for ShowValue
            field.eventTextSubmitted += (component, text) =>
            {
                float typed;
                // Focus lost without typing: the shown (rounded) text is not written back
                if (text != shownText && UIUtils.TryParseNumber(text, out typed))
                {
                    setExact(typed);
                    commit();
                }
                field.text = shownText = (float.IsNaN(exact) ? slider.value : exact).ToString(numberFormat, System.Globalization.CultureInfo.InvariantCulture);
            };
            // Save to disk only on release, not on every drag step.
            slider.eventMouseUp += (component, eventParam) =>
            {
                if (eventParam.buttons.IsFlagSet(UIMouseButton.Right))
                {
                    setExact(resetValue);
                }
                commit();
            };
            return slider;
        }

        // The pointer is on the slider or on its track / thumb sprite (the sprites cover the slider and may be the
        // hovered component themselves).
        private static bool MouseOver(UISlider slider)
        {
            if (slider.containsMouse) return true;
            for (int i = 0; i < slider.components.Count; i++)
            {
                if (slider.components[i].containsMouse) return true;
            }
            return false;
        }
    }
}
