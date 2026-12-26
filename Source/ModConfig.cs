using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace RenderIt
{
    [ConfigurationPath("RenderItPlusConfig.xml")]
    public class ModConfig
    {
        // Runtime flag (set by Save, read by ModManager): not written to the XML.
        [System.Xml.Serialization.XmlIgnore]
        public bool ConfigUpdated { get; set; }
        public bool ShowButton { get; set; } = true;
        public float ButtonPositionX { get; set; } = 0f;
        public float ButtonPositionY { get; set; } = 0f;
        public bool ShowPanel { get; set; } = true;
        public float PanelPositionX { get; set; } = 0f;
        public float PanelPositionY { get; set; } = 0f;
        public bool AutomaticColorCorrectionOverride { get; set; } = true;
        public bool KeymappingsEnabled { get; set; } = false;
        public int KeymappingsNextProfile { get; set; } = 0;
        public int KeymappingsPreviousProfile { get; set; } = 0;
        public List<Profile> Profiles { get; set; } = new List<Profile> { };

        // --- Render It! Plus: added features ---

        // The list of mods (OtherMods.OverriddenKey) whose on-screen message was hidden with "Don't show again"
        public string HiddenPriorityNotice { get; set; } = "";

        // Cubemaps (pack codes from CubemapReplacements.xml, "vanilla" = the game's own)
        public string CubemapDay { get; set; } = "vanilla";
        public string CubemapNight { get; set; } = "vanilla";
        public string CubemapOuterSpace { get; set; } = "vanilla";

        // Speed: 1 = normal (Time.timeScale). Day/night: 0 = as in the game, -1 = stopped, >0 = own speed.
        public float GameSpeed { get; set; } = 1f;
        public float DayNightSpeed { get; set; } = 0f;
        // Time of day to set (0-24); -1 = don't touch.
        public float DayTimeHour { get; set; } = -1f;
        // Sun and location (Extras/SunAndPlace.cs): size = x the theme's, glow and place optional overrides.
        public float SunSizeScale { get; set; } = 1f;
        public bool SunGlowOverride { get; set; } = false;
        public float SunGlow { get; set; } = 0.9f;
        public bool LocationOverride { get; set; } = false;
        public float Latitude { get; set; } = 45.5f;      // Milan
        public float Longitude { get; set; } = 9.2f;

        // Dynamic resolution. At factor 1 and 1 row per pixel it only gives ReShade a dedicated depth buffer.
        public bool DynamicResolutionEnabled { get; set; } = false;
        public bool DitheringEnabled { get; set; } = false;       // PostProcessing v1 dithering, with our noise textures (test at night first)
        public float AgXSaturation { get; set; } = 1f;            // extra saturation for AgX (1 = as designed)
        public float AgXExposure { get; set; } = 0f;              // EV before AgX (about -1 matches ACES mid grey)
        public float AgXToeSoftness { get; set; } = 0f;           // 0 = as designed (steep toe), 1 = darks reach black gradually
        public float AgXShadowLift { get; set; } = 0f;            // % of mid grey added before AgX (opens crushed shadows)
        public float AgXShadowSaturation { get; set; } = 0f;      // 0 = darks never more saturated than the scene (like a camera), 1 = AgX toe as designed
        public bool ForceAniso16 { get; set; } = false;          // anisotropic 16x on every texture (other mods too, e.g. IMT)
        public float DynamicResolutionFactor { get; set; } = 1f;
        // Rows of pixels per column, on top of the factor: 1 = square pixels, 2 to 4 = steadier horizontal lines.
        public int DynamicResolutionRows { get; set; } = 1;
        // 16-bit float like Lumina (see DynamicResolution.cs); 8-bit to be tested with ReShade.
        public bool DynamicResolutionHalfFloat { get; set; } = true;
        // Resolve filter when the factor or the rows are not 1: 0 = bilinear (old), 1 = sharp (Catmull-Rom),
        // 2 = balanced (Mitchell), 3 = soft (B-spline). See Resolve.shader.
        public int DynamicResolutionFilter { get; set; } = 2;
        // Real Glass & Water's reflections as large as the screen when the city is rendered larger (RealGlassScreenSize.cs).
        public bool DynamicResolutionGlassAtScreenSize { get; set; } = true;
        // While the factor in use is 2 or more: every antialiasing off (game's SMAA, PPv1 FXAA/TAA, SMAA, FXAA Plus).
        public bool DynamicResolutionNoAA { get; set; } = false;

        // Sun step in degrees: the sun is held until it has moved by at least this angle
        // (removes shadow flickering with a still camera). 0.05 = default (also for a file saved before the element
        // existed); 0 = off, the game's flickering.
        public float SunStepDegrees { get; set; } = 0.05f;

        // Aerial perspective (physical model, see Extras/AerialPerspective.cs and README).
        public bool AerialEnabled { get; set; } = false;
        public float AerialVisibilityKm { get; set; } = 35f;     // meteorological visibility: clear spring day
        public float AerialHazeHeight { get; set; } = 1200f;     // m, aerosol scale height (mixed layer)
        public float AerialAngstrom { get; set; } = 1.3f;        // haze colour: 0 = grey, 1.3 = continental aerosol
        public float AerialMieAlbedo { get; set; } = 0.9f;       // 0.83-0.95 for typical continental haze
        public float AerialMieG { get; set; } = 0.8f;            // anisotropy (UE5 / Hillaire: 0.8)
        public float AerialAirDensity { get; set; } = 1f;        // x standard sea-level Rayleigh
        public float AerialDistanceScale { get; set; } = 1f;     // like UE's "Aerial Perspective View Distance Scale"
        public float AerialIntensity { get; set; } = 1f;         // like UE's "Sky and Aerial Perspective Luminance Factor"
        public float AerialAmbient { get; set; } = 1f;           // skylight weight (multiple scattering)
        public float AerialStartDistance { get; set; } = 0f;     // m
        public float AerialGroundLevel { get; set; } = 0f;       // world height where density equals ground density
        // Thicker haze at the map edges (CS1: 17.28 km square, edge 8640 m from the centre).
        public bool AerialEdgeEnabled { get; set; } = true;
        public float AerialEdgeVisibilityKm { get; set; } = 1.5f;   // visibility inside the edge band
        public float AerialEdgeStart { get; set; } = 6000f;       // m from the centre (max of |x| and |z|)
        public float AerialEdgeRamp { get; set; } = 2640f;        // m to reach full density

        // Local exposure (HDR, before the tonemapper; see Extras/LocalExposure.cs).
        public bool LocalExposureEnabled { get; set; } = false;
        public float LocalExposureHighlightContrast { get; set; } = 0.6f;   // 1 = off, lower = facades in the sun pulled down more
        public float LocalExposureHighlightStart { get; set; } = 0.5f;      // stops above the frame average
        public float LocalExposureShadowContrast { get; set; } = 1f;        // 1 = off, lower = shadows lifted
        public float LocalExposureShadowStart { get; set; } = 1f;           // stops below the frame average
        public float LocalExposureDetail { get; set; } = 1f;                // detail strength (1 = kept as it is)
        public float LocalExposureRadius { get; set; } = 48f;               // px at 1080p
        public float LocalExposureEdge { get; set; } = 0.7f;                // stops: steps larger than this are edges
        public float LocalExposureAdaptation { get; set; } = 1f;            // s, smoothing of the frame average
        public int LocalExposureView { get; set; } = 0;                     // 0 off, 1 split screen, 2 change
        public bool LocalExposureNearEnabled { get; set; } = false;         // weaker highlight compression near the camera (street view)
        public float LocalExposureNearHighlightContrast { get; set; } = 0.85f; // highlight contrast up to NearDistance
        public float LocalExposureNearDistance { get; set; } = 100f;        // m from the camera: up-close value up to here
        public float LocalExposureFarDistance { get; set; } = 500f;         // m: full "Highlight contrast" from here on

        // Our own sun shadow pass (replaces Unity's screen-space shadow collector). Everything off by default.
        public bool SunShadowsEnabled { get; set; } = false;
        public bool SunShadowsCascadeBlend { get; set; } = false;
        public float SunShadowsBlendWidth { get; set; } = 0.1f;          // fraction of each cascade
        public int SunShadowsSoftQuality { get; set; } = 0;              // 0 off, 1 low, 2 medium, 3 high
        public float SunShadowsPenumbraScale { get; set; } = 1f;         // x the real sun's angular size
        // Physical lighting (Extras/PhysicalLight.cs): GGX sun highlight in place of Unity's lighting pass.
        public bool PhysicalLightEnabled { get; set; } = false;
        public float PhysicalLightRoughness { get; set; } = 0.35f;       // every surface but roads and terrain; 0.35 = the game's lobe width
        public float PhysicalLightGroundRoughness { get; set; } = 0.7f;  // roads and terrain (dry asphalt, concrete, soil)
        public float PhysicalLightStrength { get; set; } = 1f;           // x a real dielectric's highlight (F0 0.04)
        public int PhysicalLightDebug { get; set; } = 0;                 // 0 off, 1 specular only, 2 shininess channel, 3 roads and terrain

        // The sun's sheen on dry asphalt roads (Extras/GroundSheen.cs), added to the picture: no specular map needed.
        public bool GroundSheenEnabled { get; set; } = false;
        public float GroundSheenStrength { get; set; } = 1f;
        public float GroundSheenRoughness { get; set; } = 0.8f; // measured dry asphalt (0.78-0.81)
        public float GroundSheenSoften { get; set; } = 0f;     // 0 = as measured; k: never brighter than a matt surface of reflectance 1/k
        public float GroundSheenVariation { get; set; } = 1f;  // wheel tracks (1 = as measured) and soft patches; 0 = the same everywhere
        public float GroundSheenDetail { get; set; } = 1f;     // how much the sheen follows the colour of the road; 1 = its marks keep their contrast
        public bool GroundSheenDebug { get; set; } = false;

        // Contact shadows (short depth ray march towards the sun, multiplies the shadow mask).
        public bool ContactShadowsEnabled { get; set; } = false;
        public float ContactShadowsStrength { get; set; } = 1f;
        public float ContactShadowsTrees { get; set; } = 0f;               // strength on trees relative to the rest
        public float ContactShadowsLength { get; set; } = 1.5f;            // m up close
        public float ContactShadowsLengthPerMeter { get; set; } = 0.004f;  // extra m per m of distance
        public float ContactShadowsMaxPixels { get; set; } = 64f;           // at 1080p, scaled with the height
        public float ContactShadowsSteps { get; set; } = 12f;
        public float ContactShadowsThickness { get; set; } = 0.5f;         // m
        public float ContactShadowsThicknessPerMeter { get; set; } = 0.004f;
        public float ContactShadowsBiasPerMeter { get; set; } = 0.0005f;  // + depth slope in the shader
        public float ContactShadowsMaxDistance { get; set; } = 1500f;     // m, they fade out beyond
        public bool ContactShadowsDebug { get; set; } = false;
        public bool ContactShadowsFlipY { get; set; } = false;

        // Bounce light (screen-space diffuse global illumination, see Extras/BounceLight.cs).
        public bool BounceLightEnabled { get; set; } = false;
        // 1 = a surface reflects what its texture shows; the game's textures are about twice as bright as real materials
        public float BounceLightIntensity { get; set; } = 0.55f;
        // How dark the covered sky leaves a surface: the share of the ambient light, as a part of what the surface gets
        // with nothing around it, raised to this (1 = as found, 0 = nothing covered)
        public float BounceLightOcclusion { get; set; } = 1f;
        // The part of that light that the most covered places keep (the ground under a parked car); 0 = no minimum
        public float BounceLightMinAmbient { get; set; } = 0.1f;
        // How much of the light from under the horizon is the game's ground colour instead of the bounce found (0 = all
        // bounce): a control of look for undersides
        public float BounceLightGroundColor { get; set; } = 0f;
        public float BounceLightRadius { get; set; } = 40f;            // m: how far a surface can be and still send light
        public int BounceLightQuality { get; set; } = 1;               // 0 low, 1 medium, 2 high
        public bool BounceLightHalfResolution { get; set; } = false;   // traced at 1/2 instead of 1/4 of the resolution
        public bool BounceLightSmooth { get; set; } = true;            // second, wider blur
        // Real depth of the buildings (their low-detail models) instead of the one estimated from the screen (2 m at most)
        public bool BounceLightShapes { get; set; } = false;
        // Rays through the sun's shadow map: what hides the sky where the screen does not show it
        public bool BounceLightSunMap { get; set; } = false;
        public int BounceLightSunQuality { get; set; } = 1;            // those rays and their steps: 0 low, 1 medium, 2 high
        public bool BounceLightDebug { get; set; } = false;
        // Shows all the light (sun, sky, bounce, occlusion) on a plain grey scene
        public bool BounceLightDebugLight { get; set; } = false;
        public bool BounceLightSunDebug { get; set; } = false;         // shows the sun's shadow map as the effect reads it
        public bool AerialFlipY { get; set; } = false;
        public bool AerialMatchSky { get; set; } = true;      // haze colour follows the game's sky at the horizon
        public bool AerialSkyUntouched { get; set; } = false; // no haze at all on sky pixels
        // Sky-only brightness (stops, 0 = off): multiplies only the sky pixels, the light on the city is unchanged.
        public float SkyOnlyStops { get; set; } = 0f;
        public float SkyOnlyHorizonDeg { get; set; } = 5f;      // fades to no change at the horizon over this angle
        // Takes the game's per-channel tone curve off the sky pixels (AerialPerspective.shader, pass 2): linear sky light in
        // the ratios of the game's own scattering, tone mapped once by AgX. Off = the game's sky as it draws it.
        public bool PhysicalSkyColour { get; set; } = true;

        private static ModConfig instance;

        public static ModConfig Instance
        {
            get
            {
                if (instance == null)
                {
                    Configuration<ModConfig>.RecoverInterruptedSave();
                    // Before the import below: a file copied from the original Render It! is a new configuration.
                    bool ownFile = File.Exists("RenderItPlusConfig.xml");
                    ShippedDefaults.SeedOnce();
                    // First start: the shipped settings (Defaults folder) if the mod has them, with the original
                    // Render It!'s profiles added; otherwise the original's file is copied as before.
                    bool shipped = !ownFile && ShippedDefaults.SeedConfig();
                    if (!shipped) ImportRenderItProfilesOnce();
                    instance = Configuration<ModConfig>.Load();
                    if (shipped) ShippedDefaults.AddRenderItProfiles(instance);
                }

                return instance;
            }
        }

        public void Save()
        {
            Configuration<ModConfig>.Save();
            ConfigUpdated = true;
        }

        // On first start, copy the original Render It! configuration (and so its profiles).
        private static void ImportRenderItProfilesOnce()
        {
            try
            {
                if (!File.Exists("RenderItPlusConfig.xml") && File.Exists("RenderItConfig.xml"))
                {
                    File.Copy("RenderItConfig.xml", "RenderItPlusConfig.xml");
                    Debug.Log("[Render It! Plus] Profiles imported from RenderItConfig.xml");
                }
            }
            catch (System.Exception e)
            {
                Debug.Log("[Render It! Plus] Profile import failed: " + e.Message);
            }
        }
    }
}
