using ColossalFramework;
using ColossalFramework.UI;
using RenderIt.Helpers;
using RenderIt.Managers;
using RenderIt.Panels;
using System;
using UnityEngine;
using UnityEngine.PostProcessing;

namespace RenderIt
{
    public class ModManager : MonoBehaviour
    {
        private bool _initialized;
        private Camera _camera;
        private RenderIt.Extras.SMAAEffect _smaa;
        private RenderIt.Extras.FXAAPlusEffect _fxaaPlus;

        private UITextureAtlas _renderItAtlas;
        private UIPanel _buttonPanel;
        private UIButton _button;

        private MainPanel _mainPanel;

        private FogEffect _fogEffect;
        private DayNightFogEffect _dayNightFogEffect;
        private FogProperties _fogProperties;
        private RenderProperties _renderProperties;

        private PostProcessingBehaviour _postProcessingBehaviour;
        private PostProcessingProfile _ownProfile;   // created here (not the camera's own): destroyed with the level
        private bool _ppTaaOn;                       // PostProcessing's TAA was on at the last UpdateAntialiasing
        private bool _taaMotionVectors;              // the camera's motion vectors were switched on for PostProcessing's TAA
        private bool _addedPostProcessing;           // the PostProcessingBehaviour was added here (not by another mod)
        private AntialiasingModel _antialiasingModel;
        private ColorGradingModel _colorGradingModel;
        private bool? _appliedVanillaBloom;   // last value given to the game's bloom (UpdateVanillaBloom)

        // The profile the appliers below use: the active one, or the game's own values while everything is off
        // (MasterSwitch). The panel keeps editing the active profile; nothing here is saved.
        private Profile P
        {
            get { return MasterSwitch.Off ? VanillaProfile() : ProfileManager.Instance.ActiveProfile; }
        }

        private Profile _vanillaProfile;
        private bool _vanillaFogEnabled = true, _vanillaDayNightFogEnabled = true;

        private static float DefaultFloat(string name, float fallback)
        {
            object o = DefaultManager.Instance.Get(name);
            return o is float ? (float)o : fallback;
        }

        private static int DefaultInt(string name, int fallback)
        {
            object o = DefaultManager.Instance.Get(name);
            return o is int ? (int)o : fallback;
        }

        // Built from the values DefaultManager read when the level started, before this mod changed anything.
        private Profile VanillaProfile()
        {
            if (_vanillaProfile != null) return _vanillaProfile;
            Profile active = ProfileManager.Instance.ActiveProfile;
            Profile v = new Profile();
            v.Name = "Vanilla (Render It! Plus off)";
            v.ShadowType = DefaultInt("ShadowType", active.ShadowType);
            v.ShadowResolution = DefaultInt("ShadowResolution", active.ShadowResolution);
            v.ShadowProjection = DefaultInt("ShadowProjection", active.ShadowProjection);
            v.SunIntensity = DefaultFloat("SunIntensity", active.SunIntensity);
            v.SunShadowStrength = DefaultFloat("SunShadowStrength", active.SunShadowStrength);
            v.MoonIntensity = DefaultFloat("MoonIntensity", active.MoonIntensity);
            v.MoonShadowStrength = DefaultFloat("MoonShadowStrength", active.MoonShadowStrength);
            v.SkyRayleighScattering = DefaultFloat("SkyRayleighScattering", active.SkyRayleighScattering);
            v.SkyMieScattering = DefaultFloat("SkyMieScattering", active.SkyMieScattering);
            v.SkyExposure = DefaultFloat("SkyExposure", active.SkyExposure);
            v.SkyRedWaveLength = DefaultFloat("SkyRedWaveLength", active.SkyRedWaveLength);
            v.SkyGreenWaveLength = DefaultFloat("SkyGreenWaveLength", active.SkyGreenWaveLength);
            v.SkyBlueWaveLength = DefaultFloat("SkyBlueWaveLength", active.SkyBlueWaveLength);
            v.SkyTintR = DefaultFloat("SkyTintR", active.SkyTintR);
            v.SkyTintG = DefaultFloat("SkyTintG", active.SkyTintG);
            v.SkyTintB = DefaultFloat("SkyTintB", active.SkyTintB);
            v.LightColorsEnabled = false;      // off = the game's gradients (UpdateColors)
            v.SkyColorsEnabled = false;
            v.EquatorColorsEnabled = false;
            v.GroundColorsEnabled = false;
            v.FogEnabled = _vanillaFogEnabled;
            v.FogDayNightEnabled = _vanillaDayNightFogEnabled;
            v.FogHeight = DefaultFloat("FogHeight", active.FogHeight);
            v.FogHorizonHeight = DefaultFloat("FogHorizonHeight", active.FogHorizonHeight);
            v.FogDensity = DefaultFloat("FogDensity", active.FogDensity);
            v.FogStart = DefaultFloat("FogStart", active.FogStart);
            v.FogDistance = DefaultFloat("FogDistance", active.FogDistance);
            v.FogEdgeDistance = DefaultFloat("FogEdgeDistance", active.FogEdgeDistance);
            v.FogNoiseContribution = DefaultFloat("FogNoiseContribution", active.FogNoiseContribution);
            v.FogPollutionAmount = DefaultFloat("FogPollutionAmount", active.FogPollutionAmount);
            v.FogColorDecay = DefaultFloat("FogColorDecay", active.FogColorDecay);
            v.FogScattering = DefaultFloat("FogScattering", active.FogScattering);
            // The game's defaults (its AA on, no LUT override), not the options read at start: the game saves the options
            // this mod sets, so from the second session on those are the profile's choices, not the game's.
            v.AntialiasingTechnique = 1;
            v.VanillaBloomEnabled = true;
            v.VanillaTonemappingEnabled = true;
            v.VanillaTonemapBrightness = 1f;
            v.VanillaTonemapGamma = 1f;
            v.VanillaTonemapContrast = 0f;
            v.VanillaColorCorrectionLutEnabled = true;
            v.VanillaColorCorrectionLutName = "None";
            v.AmbientOcclusionEnabled = false;
            v.ColorGradingEnabled = false;
            v.CGAgX = 0;
            _vanillaProfile = v;
            return v;
        }

        static readonly float[] ReapplyTimes = { 3f, 12f };
        private int _reapplyStep;
        private float _startTime;

        public void Start()
        {
            RenderIt.Extras.DynamicResolution.FactorChanged += OnDynamicResolutionFactorChanged;
            try
            {
                _startTime = Time.realtimeSinceStartup;
                ProfileManager.Instance.Apply();   // first application right away
                DefaultManager.Instance.Initialize();

                if (_camera == null)
                {
                    // The city is rendered by the CameraController camera. With dynamic resolution
                    // Camera.main may be a copy-only camera.
                    _camera = CameraUtils.GetCityCamera();
                }

                if (_mainPanel == null)
                {
                    _mainPanel = GameObject.Find("RenderItPlusMainPanel")?.GetComponent<MainPanel>();
                }

                if (ModConfig.Instance.ButtonPositionX == 0f && ModConfig.Instance.ButtonPositionY == 0f)
                {
                    ModProperties.Instance.ResetButtonPosition();
                }

                AssetManager.Instance.AssetBundle = AssetBundleUtils.LoadAssetBundle("renderit");

                _fogEffect = FindObjectOfType<FogEffect>();
                _dayNightFogEffect = FindObjectOfType<DayNightFogEffect>();
                _fogProperties = FindObjectOfType<FogProperties>();
                _renderProperties = FindObjectOfType<RenderProperties>();
                // Read before the first profile is applied (that happens in Update): the game's own fog, restored
                // verbatim while everything is off (the profile formulas would only approximate it).
                if (_fogEffect != null) _vanillaFogEnabled = _fogEffect.enabled;
                if (_dayNightFogEffect != null) _vanillaDayNightFogEnabled = _dayNightFogEffect.enabled;
                SnapshotVanillaFog();
                _vanillaProfile = null;

                _postProcessingBehaviour = _camera.gameObject?.GetComponent<PostProcessingBehaviour>();
                if (_postProcessingBehaviour == null)
                {
                    _postProcessingBehaviour = _camera.gameObject?.AddComponent<PostProcessingBehaviour>();
                    _addedPostProcessing = _postProcessingBehaviour != null;
                    _ownProfile = ScriptableObject.CreateInstance<PostProcessingProfile>();
                    _postProcessingBehaviour.profile = _ownProfile;
                }
                else if (_postProcessingBehaviour.profile == null)
                {
                    // Another mod's component with no profile: every Update* below would throw on it. It gets this
                    // mod's own, taken back in OnDestroy.
                    _ownProfile = ScriptableObject.CreateInstance<PostProcessingProfile>();
                    _postProcessingBehaviour.profile = _ownProfile;
                }
                _postProcessingBehaviour.enabled = true;

                // SMAA: added after PostProcessingBehaviour so it is the last image effect (final LDR image).
                _smaa = _camera.gameObject.GetComponent<RenderIt.Extras.SMAAEffect>();
                if (_smaa == null)
                {
                    _smaa = _camera.gameObject.AddComponent<RenderIt.Extras.SMAAEffect>();
                }
                _smaa.enabled = false;   // switched on by UpdateAntialiasing
                _fxaaPlus = _camera.gameObject.GetComponent<RenderIt.Extras.FXAAPlusEffect>();
                if (_fxaaPlus == null)
                {
                    _fxaaPlus = _camera.gameObject.AddComponent<RenderIt.Extras.FXAAPlusEffect>();
                }
                _fxaaPlus.enabled = false;

                _antialiasingModel = new AntialiasingModel();
                _colorGradingModel = new ColorGradingModel();

                _renderItAtlas = LoadResources();

                if (Singleton<InfoManager>.exists)
                {
                    Singleton<InfoManager>.instance.EventInfoModeChanged += InfoManagerEventInfoModeChanged;
                }

                CreateUI();
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] ModManager:Start -> Exception: " + e.Message);
            }
        }

        public void Update()
        {
            try
            {
                if (!_initialized || ModConfig.Instance.ConfigUpdated)
                {
                    UpdateUI();
                    if (_mainPanel != null) _mainPanel.ForceUpdateUI();

                    _initialized = true;
                    ModConfig.Instance.ConfigUpdated = false;
                }

                // Button dragged with the right mouse button (CreateUI): saved when the mouse button is released.
                if (_buttonMoved && !Input.GetMouseButton(1))
                {
                    _buttonMoved = false;
                    ModConfig.Instance.Save();
                }

                // "Everything off" for before/after comparisons (also the switch at the top left of the panel).
                if (Input.GetKeyDown(KeyCode.R) && (Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt)) &&
                    (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)))
                {
                    MasterSwitch.Toggle();
                }

                // Dynamic resolution at factor 2+ with "no AA": re-pick the AA only when the state flips (factor,
                // option or master switch changed), not every frame.
                if (NoAAForDR() != _aaOffForDR) UpdateAntialiasing();

                // PostProcessing v1 waiting to be switched off (SyncPostProcessing): one compare per frame otherwise
                if (_ppOffFrame >= 0) SyncPostProcessing();

                // Single source of truth for AO: if GTAO was toggled from its panel or with Alt+Shift+Z,
                // the active profile and its checkbox follow (otherwise the next update would revert it).
                Profile activeProfile = ProfileManager.Instance.ActiveProfile;
                if (activeProfile != null && !MasterSwitch.Off && !ProfileManager.Instance.IsActiveProfileUpdated &&
                    GTAO.GTAOSettings.Instance.Enabled != activeProfile.AmbientOcclusionEnabled)
                {
                    activeProfile.AmbientOcclusionEnabled = GTAO.GTAOSettings.Instance.Enabled;
                    if (_mainPanel != null) _mainPanel.SetAmbientOcclusionChecked(activeProfile.AmbientOcclusionEnabled);
                }

                // The game (or another mod) can overwrite the sun, sky and colour gradients after the level has
                // loaded, so the profile was only really visible after touching a control. Apply it again 3 s and
                // 12 s after load (game time paused or not), then never again.
                if (_reapplyStep < ReapplyTimes.Length && Time.realtimeSinceStartup - _startTime >= ReapplyTimes[_reapplyStep])
                {
                    _reapplyStep++;
                    ProfileManager.Instance.Apply();
                }

                if (ProfileManager.Instance.IsActiveProfileUpdated)
                {
                    UpdateLighting();
                    UpdateColors();
                    UpdateTextures();
                    UpdateEnvironment();
                    UpdateAntialiasing();
                    UpdateVanillaBloom();
                    UpdateVanillaToneMapping();
                    UpdateVanillaColorCorrectionLut();
                    UpdateAmbientOcclusion();
                    UpdateBloom();
                    UpdateColorGrading();

                    ProfileManager.Instance.IsActiveProfileUpdated = false;
                }
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] ModManager:Update -> Exception: " + e.Message);
            }
        }

        // Quitting the game straight from a city: same autosave as leaving the city.
        public void OnApplicationQuit()
        {
            try
            {
                ProfileManager.Instance.AutoSave();
                ModConfig.Instance.Save();
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] ModManager:OnApplicationQuit -> Exception: " + e.Message);
            }
        }

        public void OnDestroy()
        {
            RenderIt.Extras.DynamicResolution.FactorChanged -= OnDynamicResolutionFactorChanged;
            try
            {
                if (Singleton<InfoManager>.exists)
                {
                    Singleton<InfoManager>.instance.EventInfoModeChanged -= InfoManagerEventInfoModeChanged;
                }

                SetPostProcessingOffPending(false);   // unsubscribes from Camera.onPostRender
                // QualitySettings are global to the process: give the menu and the editors the game's shadow settings back
                object st = DefaultManager.Instance.Get("ShadowType"), sr = DefaultManager.Instance.Get("ShadowResolution"),
                       sp = DefaultManager.Instance.Get("ShadowProjection");
                if (st is int) QualitySettings.shadows = (ShadowQuality)(int)st;
                if (sr is int) QualitySettings.shadowResolution = (ShadowResolution)(int)sr;
                if (sp is int) QualitySettings.shadowProjection = (ShadowProjection)(int)sp;
                if (_taaMotionVectors && _camera != null) _camera.depthTextureMode &= ~DepthTextureMode.MotionVectors;
                _taaMotionVectors = false;

                if (_smaa != null)
                {
                    Destroy(_smaa);
                }
                if (_fxaaPlus != null)
                {
                    Destroy(_fxaaPlus);
                }

                // Only the component (the GameObject is the game's city camera), and only if it was added here: one
                // added by another mod stays.
                if (_addedPostProcessing && _postProcessingBehaviour != null)
                {
                    Destroy(_postProcessingBehaviour);
                }
                if (_ownProfile != null)
                {
                    // On another mod's component (Start): left without a profile, as it was found
                    if (!_addedPostProcessing && _postProcessingBehaviour != null && _postProcessingBehaviour.profile == _ownProfile)
                    {
                        // Disabled first, with the profile still set: PostProcessing releases its resources (grading LUT,
                        // TAA history) in OnDisable only when it has a profile
                        bool wasEnabled = _postProcessingBehaviour.enabled;
                        _postProcessingBehaviour.enabled = false;
                        _postProcessingBehaviour.profile = null;
                        _postProcessingBehaviour.enabled = wasEnabled;
                    }
                    Destroy(_ownProfile);
                }
                if (_button != null)
                {
                    Destroy(_button.gameObject);
                }
                if (_buttonPanel != null)
                {
                    Destroy(_buttonPanel.gameObject);
                }
                if (_renderItAtlas != null)
                {
                    // The atlas owns its packed texture, its material (a copy of the game's) and the icon loaded from
                    // the assembly. The OptionBase* sprites added to it are the game's textures: not touched.
                    UITextureAtlas.SpriteInfo icon = _renderItAtlas["renderit"];
                    if (icon != null && icon.texture != null)
                    {
                        Destroy(icon.texture);
                    }
                    Material atlasMaterial = _renderItAtlas.material;
                    if (atlasMaterial != null)
                    {
                        if (atlasMaterial.mainTexture != null)
                        {
                            Destroy(atlasMaterial.mainTexture);
                        }
                        Destroy(atlasMaterial);
                    }
                    Destroy(_renderItAtlas);
                }

                AssetBundleUtils.UnloadAndDestroyAssetBundle(AssetManager.Instance.AssetBundle);
                AssetManager.Instance.AssetBundle = null;
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] ModManager:OnDestroy -> Exception: " + e.Message);
            }
        }

        private void InfoManagerEventInfoModeChanged(InfoManager.InfoMode mode, InfoManager.SubInfoMode subMode)
        {
            _infoView = mode != InfoManager.InfoMode.None;
            SyncPostProcessing();   // on in the info views (see SyncPostProcessing); the None branch below syncs again
            if (mode == InfoManager.InfoMode.None)
            {
                UpdateVanillaBloom();
                UpdateVanillaToneMapping();
                UpdateVanillaColorCorrectionLut();
                UpdateAmbientOcclusion();
                UpdateBloom();
                UpdateColorGrading();
            }
        }

        private UITextureAtlas LoadResources()
        {
            try
            {
                if (_renderItAtlas == null)
                {
                    string[] spriteNames = new string[]
                    {
                        "renderit"
                    };

                    _renderItAtlas = ResourceLoader.CreateTextureAtlas("RenderItPlusAtlas", spriteNames, "RenderIt.Icons.");

                    UITextureAtlas defaultAtlas = ResourceLoader.GetAtlas("Ingame");
                    Texture2D[] textures = new Texture2D[]
                    {
                        defaultAtlas["OptionBase"].texture,
                        defaultAtlas["OptionBaseFocused"].texture,
                        defaultAtlas["OptionBaseHovered"].texture,
                        defaultAtlas["OptionBasePressed"].texture,
                        defaultAtlas["OptionBaseDisabled"].texture
                    };

                    ResourceLoader.AddTexturesInAtlas(_renderItAtlas, textures);
                }

                return _renderItAtlas;
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] ModManager:LoadResources -> Exception: " + e.Message);
                return null;
            }
        }

        private bool _buttonMoved;

        private void CreateUI()
        {
            try
            {
                _buttonPanel = UIUtils.CreatePanel("RenderItPlusButtonPanel");
                _buttonPanel.zOrder = 25;
                _buttonPanel.size = new Vector2(36f, 36f);
                _buttonPanel.eventMouseMove += (component, eventParam) =>
                {
                    if (eventParam.buttons.IsFlagSet(UIMouseButton.Right))
                    {
                        var ratio = UIView.GetAView().ratio;
                        component.position = new Vector3(component.position.x + (eventParam.moveDelta.x * ratio), component.position.y + (eventParam.moveDelta.y * ratio), component.position.z);

                        // Written to the file once, when the button is released (Update), not on every mouse move.
                        ModConfig.Instance.ButtonPositionX = component.absolutePosition.x;
                        ModConfig.Instance.ButtonPositionY = component.absolutePosition.y;
                        _buttonMoved = true;
                    }
                };

                _button = UIUtils.CreateButton(_buttonPanel, "RenderItPlusButton", _renderItAtlas, "renderit");
                _button.tooltip = "Render It!";
                _button.size = new Vector2(36f, 36f);
                _button.relativePosition = new Vector3(0f, 0f);
                _button.eventClick += (component, eventParam) =>
                {
                    if (!eventParam.used)
                    {
                        if (_mainPanel != null)
                        {
                            if (_mainPanel.isVisible)
                            {
                                ModConfig.Instance.ShowPanel = false;
                                _mainPanel.Hide();   // saves everything (autosave)
                            }
                            else
                            {
                                _mainPanel.Show();
                                ModConfig.Instance.ShowPanel = true;
                                ModConfig.Instance.Save();
                            }
                        }

                        eventParam.Use();
                    }
                };
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] ModManager:CreateUI -> Exception: " + e.Message);
            }
        }

        private void UpdateUI()
        {
            try
            {
                _buttonPanel.isVisible = ModConfig.Instance.ShowButton;
                _buttonPanel.absolutePosition = new Vector3(ModConfig.Instance.ButtonPositionX, ModConfig.Instance.ButtonPositionY);
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] ModManager:UpdateUI -> Exception: " + e.Message);
            }
        }

        private void UpdateLighting()
        {
            try
            {
                QualitySettings.shadows = (ShadowQuality)P.ShadowType;
                QualitySettings.shadowResolution = (ShadowResolution)P.ShadowResolution;
                QualitySettings.shadowProjection = (ShadowProjection)P.ShadowProjection;

                DayNightProperties.instance.m_SunIntensity = P.SunIntensity;
                DayNightProperties.instance.sunLightSource.shadowStrength = P.SunShadowStrength;
                DayNightProperties.instance.m_MoonIntensity = P.MoonIntensity;
                DayNightProperties.instance.moonLightSource.shadowStrength = P.MoonShadowStrength;

                DayNightProperties.instance.m_RayleighScattering = P.SkyRayleighScattering;
                DayNightProperties.instance.m_MieScattering = P.SkyMieScattering;
                DayNightProperties.instance.m_Exposure = P.SkyExposure;
                if (!float.IsNaN(P.SkyTintR) && !float.IsNaN(P.SkyTintG) && !float.IsNaN(P.SkyTintB))
                    DayNightProperties.instance.m_SkyTint = new Color(P.SkyTintR, P.SkyTintG, P.SkyTintB, DayNightProperties.instance.m_SkyTint.a);

                DayNightProperties.instance.m_WaveLengths = new Vector3(P.SkyRedWaveLength, P.SkyGreenWaveLength, P.SkyBlueWaveLength);
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] ModManager:UpdateLighting -> Exception: " + e.Message);
            }
            // Own try: a failure above must not skip it (it also restores the theme's values with the master switch OFF).
            try
            {
                RenderIt.Extras.SunAndPlace.Apply();
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] ModManager:UpdateLighting -> Exception: " + e.Message);
            }
        }

        // Called by OtherModsGuard: another mod wrote values that are set here (Theme Mixer: sky, sun, location; Play It!:
        // location; Cubemap Replacer: fog heights; Fog Controller: fog). True if something had to be put back.
        internal bool RestoreOverwrittenValues()
        {
            try
            {
                // Not applied yet, or about to be applied again
                if (!_initialized || ProfileManager.Instance.IsActiveProfileUpdated) return false;

                bool restored = false;
                Profile p = P;
                DayNightProperties d = DayNightProperties.instance;
                if (OtherMods.ThemeMixer != null && d != null && SkyOverwritten(d, p))
                {
                    // With everything off that mod's values are the city's own ones
                    Profile v = VanillaProfile();
                    v.SkyRayleighScattering = Newer(d.m_RayleighScattering, p.SkyRayleighScattering, v.SkyRayleighScattering);
                    v.SkyMieScattering = Newer(d.m_MieScattering, p.SkyMieScattering, v.SkyMieScattering);
                    v.SkyExposure = Newer(d.m_Exposure, p.SkyExposure, v.SkyExposure);
                    v.SkyTintR = Newer(d.m_SkyTint.r, p.SkyTintR, v.SkyTintR);
                    v.SkyTintG = Newer(d.m_SkyTint.g, p.SkyTintG, v.SkyTintG);
                    v.SkyTintB = Newer(d.m_SkyTint.b, p.SkyTintB, v.SkyTintB);
                    UpdateLighting();
                    restored = true;
                }
                if (RenderIt.Extras.SunAndPlace.Overwritten())
                {
                    RenderIt.Extras.SunAndPlace.Apply();   // takes the new values as the theme's, writes the ones set here
                    restored = true;
                }
                if ((OtherMods.FogController != null || OtherMods.CubemapReplacer != null) && !MasterSwitch.Off &&
                    FeatureManager.Instance.IsAvailable(FeatureManager.Feature.Fog) && FogOverwritten(p))
                {
                    UpdateEnvironment();
                    restored = true;
                }
                return restored;
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] ModManager:RestoreOverwrittenValues -> Exception: " + e.Message);
                return false;
            }
        }

        // Equals and not ==: a NaN in the profile must not count as a change on every check
        private static float Newer(float current, float written, float previous)
        {
            return current.Equals(written) ? previous : current;
        }

        private static bool SkyOverwritten(DayNightProperties d, Profile p)
        {
            bool tint = !float.IsNaN(p.SkyTintR) && !float.IsNaN(p.SkyTintG) && !float.IsNaN(p.SkyTintB);   // as in UpdateLighting
            return !d.m_RayleighScattering.Equals(p.SkyRayleighScattering) || !d.m_MieScattering.Equals(p.SkyMieScattering) ||
                   !d.m_Exposure.Equals(p.SkyExposure) ||
                   (tint && (!d.m_SkyTint.r.Equals(p.SkyTintR) || !d.m_SkyTint.g.Equals(p.SkyTintG) || !d.m_SkyTint.b.Equals(p.SkyTintB)));
        }

        // The fields UpdateEnvironment writes
        private bool FogOverwritten(Profile p)
        {
            bool edge = p.FogEdgeDistance < 3800f, volume = p.FogDistance > 0f;
            FogEffect f = _fogEffect;
            if (f != null && (f.enabled != p.FogEnabled || f.m_edgeFog != edge || f.m_UseVolumeFog != volume ||
                !f.m_FogHeight.Equals(p.FogHeight) || !f.m_3DFogStart.Equals(p.FogStart) || !f.m_3DFogDistance.Equals(p.FogDistance) ||
                !f.m_edgeFogDistance.Equals(p.FogEdgeDistance))) return true;
            if (_dayNightFogEffect != null && _dayNightFogEffect.enabled != p.FogDayNightEnabled) return true;
            FogProperties g = _fogProperties;
            if (g != null && (g.m_edgeFog != edge || !g.m_FogHeight.Equals(p.FogHeight) || !g.m_HorizonHeight.Equals(p.FogHorizonHeight) ||
                !g.m_FogDensity.Equals(p.FogDensity) || !g.m_FoggyFogDensity.Equals(p.FogDensity) ||
                !g.m_FogStart.Equals(p.FogStart) || !g.m_FoggyFogStart.Equals(p.FogStart) ||
                !g.m_FogDistance.Equals(p.FogDistance) || !g.m_EdgeFogDistance.Equals(p.FogEdgeDistance) ||
                !g.m_NoiseContribution.Equals(p.FogNoiseContribution) || !g.m_FoggyNoiseContribution.Equals(p.FogNoiseContribution) ||
                !g.m_PollutionAmount.Equals(p.FogPollutionAmount) || !g.m_ColorDecay.Equals(p.FogColorDecay) ||
                !g.m_Scattering.Equals(p.FogScattering))) return true;
            RenderProperties r = _renderProperties;
            return r != null && (r.m_useVolumeFog != volume || !r.m_fogHeight.Equals(p.FogHeight) ||
                !r.m_volumeFogDensity.Equals(p.FogDensity) || !r.m_volumeFogStart.Equals(p.FogStart) ||
                !r.m_volumeFogDistance.Equals((float)(p.FogDistance / 4.2f)) || !r.m_edgeFogDistance.Equals(p.FogEdgeDistance) ||
                !r.m_pollutionFogIntensity.Equals((float)(p.FogPollutionAmount * 8f)));
        }

        private void UpdateColors()
        {
            try
            {
                if (FeatureManager.Instance.IsAvailable(FeatureManager.Feature.LightColors))
                {
                    Profile p = P;
                    DayNightProperties properties = DayNightProperties.instance;
                    ApplyGradient(properties.m_LightColor, p.LightColorsEnabled, p.LightColors, "LightColors");
                    ApplyGradient(properties.m_AmbientColor.skyColor, p.SkyColorsEnabled, p.SkyColors, "SkyColors");
                    ApplyGradient(properties.m_AmbientColor.equatorColor, p.EquatorColorsEnabled, p.EquatorColors, "EquatorColors");
                    ApplyGradient(properties.m_AmbientColor.groundColor, p.GroundColorsEnabled, p.GroundColors, "GroundColors");
                }
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] ModManager:UpdateColors -> Exception: " + e.Message);
            }
        }

        // The profile's colours when enabled, otherwise the game's own (read by DefaultManager when the level started).
        // A missing list or default leaves the gradient as it is.
        private static void ApplyGradient(Gradient gradient, bool enabled, System.Collections.Generic.List<Profile.TimedColor> colors, string defaultName)
        {
            GradientColorKey[] keys = enabled
                ? ColorsHelper.ConvertToGradientColorKeyArray(colors)
                : DefaultManager.Instance.Get(defaultName) as GradientColorKey[];

            if (keys != null && keys.Length > 0)
            {
                gradient.colorKeys = keys;
            }
        }

        private void UpdateTextures()
        {
            try
            {
                TextureHelper.UpdateAll();   // does nothing unless a texture setting changed
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] ModManager:UpdateTextures -> Exception: " + e.Message);
            }
        }

        // The game's fog fields, exactly as they were before the first profile was applied.
        private bool _fogSnapshot;
        private bool _vfEdge, _vfVolume, _vpEdge, _vrVolume;
        private float _vfHeight, _vf3DStart, _vf3DDistance, _vfEdgeDistance;
        private float _vpHeight, _vpHorizon, _vpDensity, _vpFoggyDensity, _vpStart, _vpFoggyStart, _vpDistance, _vpEdgeDistance,
                      _vpNoise, _vpFoggyNoise, _vpPollution, _vpDecay, _vpScattering;
        private float _vrHeight, _vrDensity, _vrStart, _vrDistance, _vrEdgeDistance, _vrPollution;

        private void SnapshotVanillaFog()
        {
            if (_fogEffect != null)
            {
                _vfEdge = _fogEffect.m_edgeFog; _vfVolume = _fogEffect.m_UseVolumeFog; _vfHeight = _fogEffect.m_FogHeight;
                _vf3DStart = _fogEffect.m_3DFogStart; _vf3DDistance = _fogEffect.m_3DFogDistance; _vfEdgeDistance = _fogEffect.m_edgeFogDistance;
            }
            if (_fogProperties != null)
            {
                _vpEdge = _fogProperties.m_edgeFog; _vpHeight = _fogProperties.m_FogHeight; _vpHorizon = _fogProperties.m_HorizonHeight;
                _vpDensity = _fogProperties.m_FogDensity; _vpFoggyDensity = _fogProperties.m_FoggyFogDensity;
                _vpStart = _fogProperties.m_FogStart; _vpFoggyStart = _fogProperties.m_FoggyFogStart;
                _vpDistance = _fogProperties.m_FogDistance; _vpEdgeDistance = _fogProperties.m_EdgeFogDistance;
                _vpNoise = _fogProperties.m_NoiseContribution; _vpFoggyNoise = _fogProperties.m_FoggyNoiseContribution;
                _vpPollution = _fogProperties.m_PollutionAmount; _vpDecay = _fogProperties.m_ColorDecay; _vpScattering = _fogProperties.m_Scattering;
            }
            if (_renderProperties != null)
            {
                _vrVolume = _renderProperties.m_useVolumeFog; _vrHeight = _renderProperties.m_fogHeight;
                _vrDensity = _renderProperties.m_volumeFogDensity; _vrStart = _renderProperties.m_volumeFogStart;
                _vrDistance = _renderProperties.m_volumeFogDistance; _vrEdgeDistance = _renderProperties.m_edgeFogDistance;
                _vrPollution = _renderProperties.m_pollutionFogIntensity;
            }
            _fogSnapshot = true;
        }

        private void RestoreVanillaFog()
        {
            if (_fogEffect != null)
            {
                _fogEffect.enabled = _vanillaFogEnabled;
                _fogEffect.m_edgeFog = _vfEdge; _fogEffect.m_UseVolumeFog = _vfVolume; _fogEffect.m_FogHeight = _vfHeight;
                _fogEffect.m_3DFogStart = _vf3DStart; _fogEffect.m_3DFogDistance = _vf3DDistance; _fogEffect.m_edgeFogDistance = _vfEdgeDistance;
            }
            if (_dayNightFogEffect != null) _dayNightFogEffect.enabled = _vanillaDayNightFogEnabled;
            if (_fogProperties != null)
            {
                _fogProperties.m_edgeFog = _vpEdge; _fogProperties.m_FogHeight = _vpHeight; _fogProperties.m_HorizonHeight = _vpHorizon;
                _fogProperties.m_FogDensity = _vpDensity; _fogProperties.m_FoggyFogDensity = _vpFoggyDensity;
                _fogProperties.m_FogStart = _vpStart; _fogProperties.m_FoggyFogStart = _vpFoggyStart;
                _fogProperties.m_FogDistance = _vpDistance; _fogProperties.m_EdgeFogDistance = _vpEdgeDistance;
                _fogProperties.m_NoiseContribution = _vpNoise; _fogProperties.m_FoggyNoiseContribution = _vpFoggyNoise;
                _fogProperties.m_PollutionAmount = _vpPollution; _fogProperties.m_ColorDecay = _vpDecay; _fogProperties.m_Scattering = _vpScattering;
            }
            if (_renderProperties != null)
            {
                _renderProperties.m_useVolumeFog = _vrVolume; _renderProperties.m_fogHeight = _vrHeight;
                _renderProperties.m_volumeFogDensity = _vrDensity; _renderProperties.m_volumeFogStart = _vrStart;
                _renderProperties.m_volumeFogDistance = _vrDistance; _renderProperties.m_edgeFogDistance = _vrEdgeDistance;
                _renderProperties.m_pollutionFogIntensity = _vrPollution;
            }
        }

        private void UpdateEnvironment()
        {
            try
            {
                // Only while this mod owns the fog: with a fog mod enabled the fog is never touched, on or off
                if (FeatureManager.Instance.IsAvailable(FeatureManager.Feature.Fog))
                {
                    if (MasterSwitch.Off && _fogSnapshot)
                    {
                        RestoreVanillaFog();
                        return;
                    }
                    if (_fogEffect != null)
                    {
                        _fogEffect.enabled = P.FogEnabled;
                        _fogEffect.m_edgeFog = P.FogEdgeDistance < 3800f;
                        _fogEffect.m_UseVolumeFog = P.FogDistance > 0f;
                        _fogEffect.m_FogHeight = P.FogHeight;
                        _fogEffect.m_3DFogStart = P.FogStart;
                        _fogEffect.m_3DFogDistance = P.FogDistance;
                        _fogEffect.m_edgeFogDistance = P.FogEdgeDistance;
                    }

                    if (_dayNightFogEffect != null)
                    {
                        _dayNightFogEffect.enabled = P.FogDayNightEnabled;
                    }

                    if (_fogProperties != null)
                    {
                        _fogProperties.m_edgeFog = P.FogEdgeDistance < 3800f;
                        _fogProperties.m_FogHeight = P.FogHeight;
                        _fogProperties.m_HorizonHeight = P.FogHorizonHeight;
                        _fogProperties.m_FogDensity = P.FogDensity;
                        _fogProperties.m_FoggyFogDensity = P.FogDensity;
                        _fogProperties.m_FogStart = P.FogStart;
                        _fogProperties.m_FoggyFogStart = P.FogStart;
                        _fogProperties.m_FogDistance = P.FogDistance;
                        _fogProperties.m_EdgeFogDistance = P.FogEdgeDistance;
                        _fogProperties.m_NoiseContribution = P.FogNoiseContribution;
                        _fogProperties.m_FoggyNoiseContribution = P.FogNoiseContribution;
                        _fogProperties.m_PollutionAmount = P.FogPollutionAmount;
                        _fogProperties.m_ColorDecay = P.FogColorDecay;
                        _fogProperties.m_Scattering = P.FogScattering;
                    }

                    if (_renderProperties != null)
                    {
                        _renderProperties.m_useVolumeFog = P.FogDistance > 0f;
                        _renderProperties.m_fogHeight = P.FogHeight;
                        _renderProperties.m_volumeFogDensity = P.FogDensity;
                        _renderProperties.m_volumeFogStart = P.FogStart;
                        _renderProperties.m_volumeFogDistance = P.FogDistance / 4.2f;
                        _renderProperties.m_edgeFogDistance = P.FogEdgeDistance;
                        _renderProperties.m_pollutionFogIntensity = P.FogPollutionAmount * 8f;
                    }
                }
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] ModManager:UpdateEnvironment -> Exception: " + e.Message);
            }
        }

        private bool _aaOffForDR;

        private void OnDynamicResolutionFactorChanged()
        {
            if (NoAAForDR() != _aaOffForDR) UpdateAntialiasing();   // same frame as the switch, no frame without AA
        }

        private static bool NoAAForDR()
        {
            return ModConfig.Instance.DynamicResolutionNoAA && !MasterSwitch.Off && RenderIt.Extras.DynamicResolution.SupersamplingAtLeast2;
        }

        // Mathf.Clamp lets NaN through (an imported or hand-edited value): the default is used instead
        private static float SafeClamp(float v, float min, float max, float fallback)
        {
            return float.IsNaN(v) ? fallback : Mathf.Clamp(v, min, max);
        }

        private void UpdateAntialiasing()
        {
            _aaOffForDR = NoAAForDR();   // first, outside the try: a failure below must not make Update retry every frame
            try
            {
                AntialiasingModel.Settings settings = _antialiasingModel.settings;

                // Our own techniques fall back to the game's AA if their shader could not be loaded.
                int technique = P.AntialiasingTechnique;
                if ((technique == RenderIt.Extras.SMAAEffect.Technique && (_smaa == null || !_smaa.Ready)) ||
                    (technique == RenderIt.Extras.FXAAPlusEffect.Technique && (_fxaaPlus == null || !_fxaaPlus.Ready)))
                {
                    technique = 1;
                }
                // Dynamic resolution at 2 or more (option): no antialiasing at all, the supersampling already does it.
                if (_aaOffForDR) technique = 0;

                switch (technique)
                {
                    case 0:
                        _antialiasingModel.enabled = false;
                        GameOptionsHelper.SetAntialiasingInOptionsGraphicsPanel(false);
                        break;
                    case 1:
                        _antialiasingModel.enabled = false;
                        GameOptionsHelper.SetAntialiasingInOptionsGraphicsPanel(true);
                        break;
                    case 2:
                        settings.method = AntialiasingModel.Method.Fxaa;
                        // 0-4: PostProcessing indexes its preset tables with it while it draws (an imported or
                        // hand-edited profile with another number broke the image on every frame). The profile keeps its value.
                        AntialiasingModel.FxaaPreset preset = (AntialiasingModel.FxaaPreset)Mathf.Clamp(P.FXAAQuality, 0, 4);
                        settings.fxaaSettings.preset = preset;
                        _antialiasingModel.settings = settings;
                        _antialiasingModel.enabled = true;
                        GameOptionsHelper.SetAntialiasingInOptionsGraphicsPanel(false);
                        break;
                    case 3:
                        settings.method = AntialiasingModel.Method.Taa;
                        // PostProcessing's own ranges (the sliders'): it does not check them (a blending of 1 or more never
                        // lets go of the history). The profile keeps its values.
                        settings.taaSettings.jitterSpread = SafeClamp(P.TAAJitterSpread, 0.1f, 1f, 0.75f);
                        settings.taaSettings.sharpen = SafeClamp(P.TAASharpen, 0f, 3f, 0.3f);
                        settings.taaSettings.stationaryBlending = SafeClamp(P.TAAStationaryBlending, 0f, 0.99f, 0.95f);
                        settings.taaSettings.motionBlending = SafeClamp(P.TAAMotionBlending, 0f, 0.99f, 0.85f);
                        _antialiasingModel.settings = settings;
                        _antialiasingModel.enabled = true;
                        GameOptionsHelper.SetAntialiasingInOptionsGraphicsPanel(false);
                        break;
                    case RenderIt.Extras.SMAAEffect.Technique:
                    case RenderIt.Extras.FXAAPlusEffect.Technique:
                        // SMAA, FXAA Plus: our own image effects after PostProcessing v1 (Extras/); PPv1 AA and the game's AA off
                        _antialiasingModel.enabled = false;
                        GameOptionsHelper.SetAntialiasingInOptionsGraphicsPanel(false);
                        break;
                    default:
                        _antialiasingModel.enabled = false;
                        GameOptionsHelper.SetAntialiasingInOptionsGraphicsPanel(true);
                        break;
                }

                if (_smaa != null)
                {
                    if (!MasterSwitch.Off) _smaa.Configure(P);   // also normalises the SMAA preset of the profile
                    _smaa.enabled = technique == RenderIt.Extras.SMAAEffect.Technique;
                }
                if (_fxaaPlus != null)
                {
                    if (!MasterSwitch.Off) _fxaaPlus.Configure(P);
                    _fxaaPlus.enabled = technique == RenderIt.Extras.FXAAPlusEffect.Technique;
                }

                _postProcessingBehaviour.profile.antialiasing.settings = _antialiasingModel.settings;
                _postProcessingBehaviour.profile.antialiasing.enabled = _antialiasingModel.enabled;

                // PostProcessing's TAA asks the camera for motion vectors and never takes them back: after one use the
                // camera would keep drawing them (a full-screen pass and a texture) with any other anti-aliasing.
                // Taken back here when TAA stops, unless they were already on before it (another mod's).
                bool taa = _antialiasingModel.enabled && _antialiasingModel.settings.method == AntialiasingModel.Method.Taa;
                // TAA -> PostProcessing's FXAA: the two share one model that stays on, so PostProcessing never switches
                // its TAA off and keeps TAA's full-resolution history. Switching the component off and on releases it
                // (its OnDisable reaches every component of an enabled model) and rebuilds FXAA and the grading before
                // the next frame is drawn: no frame without anti-aliasing.
                if (_ppTaaOn && !taa && _antialiasingModel.enabled && _addedPostProcessing &&
                    _postProcessingBehaviour != null && _postProcessingBehaviour.enabled)
                {
                    _postProcessingBehaviour.enabled = false;
                    _postProcessingBehaviour.enabled = true;
                }
                _ppTaaOn = taa;
                if (taa && !_taaMotionVectors && _camera != null &&
                    (_camera.depthTextureMode & DepthTextureMode.MotionVectors) == 0)
                    _taaMotionVectors = true;
                else if (!taa && _taaMotionVectors)
                {
                    if (_camera != null) _camera.depthTextureMode &= ~DepthTextureMode.MotionVectors;
                    _taaMotionVectors = false;
                }
                SyncPostProcessing();
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] ModManager:UpdateAntialiasing -> Exception: " + e.Message);
            }
        }

        private void UpdateVanillaBloom()
        {
            try
            {
                UnityStandardAssets.ImageEffects.Bloom vanillaBloom = _camera.gameObject?.GetComponent<UnityStandardAssets.ImageEffects.Bloom>();

                if (vanillaBloom != null)
                {
                    bool on = P.VanillaBloomEnabled;
                    // Physical Bloom keeps the game's bloom off while it runs and gives it back as it found it, so it may
                    // still remember "on" from an earlier profile (or from "Everything off"). When the profile turns it
                    // off, off and on again: it gives it back now and finds it off at its next LateUpdate. Only on that
                    // change (it re-attaches its buffer), not at every Apply.
                    if (!on && _appliedVanillaBloom != false)
                    {
                        PhysicalBloom.PhysicalBloomBehaviour physicalBloom = _camera.GetComponent<PhysicalBloom.PhysicalBloomBehaviour>();
                        if (physicalBloom != null && physicalBloom.enabled) { physicalBloom.enabled = false; physicalBloom.enabled = true; }
                    }
                    _appliedVanillaBloom = on;
                    vanillaBloom.enabled = on;
                }
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] ModManager:UpdateVanillaBloom -> Exception: " + e.Message);
            }
        }

        private void UpdateVanillaToneMapping()
        {
            try
            {
                ToneMapping vanillaToneMapping = _camera.gameObject?.GetComponent<ToneMapping>();

                if (vanillaToneMapping != null)
                {
                    // Two tonemappers in a row (vanilla + Color Grading's) give grey whites and
                    // crushed contrast: if Color Grading has a tonemapper, the vanilla one is turned off.
                    Profile p = P;
                    // Same reading of the values as UpdateColorGrading (AgX when CGAgX > 0, else the clamped tonemapper)
                    bool gradingTonemaps = p.ColorGradingEnabled &&
                        (p.CGAgX > 0 ? RenderIt.Extras.AgXTonemapper.Available : Mathf.Clamp(p.CGTonemapper, 0, 2) != 0);
                    // AgX chosen but not available here (no Direct3D 11, patch failed): the game's tonemapper stands in for
                    // it, also in a profile that has it off (the shipped one). With neither the light above 1 is just cut off.
                    bool agxMissing = p.ColorGradingEnabled && p.CGAgX > 0 && !gradingTonemaps;
                    vanillaToneMapping.enabled = (p.VanillaTonemappingEnabled || agxMissing) && !gradingTonemaps;
                    ApplyVanillaTonemapTweaks(vanillaToneMapping, p);
                }
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] ModManager:UpdateVanillaToneMapping -> Exception: " + e.Message);
            }
        }

        // Original vanilla tonemapper values, read once: adjustments are always relative to these.
        private bool _tonemapDefaultsRead;
        private float _tmBoost, _tmGamma, _tmA, _tmB, _tmD;

        private void ApplyVanillaTonemapTweaks(ToneMapping tm, Profile p)
        {
            if (!_tonemapDefaultsRead)
            {
                _tmBoost = tm.m_ToneMappingBoostFactor;
                _tmGamma = tm.m_ToneMappingGamma;
                _tmA = tm.m_ToneMappingParamsFilmic.A;
                _tmB = tm.m_ToneMappingParamsFilmic.B;
                _tmD = tm.m_ToneMappingParamsFilmic.D;
                _tonemapDefaultsRead = true;
                Debug.Log("[Render It! Plus] Vanilla tonemapper: boost " + _tmBoost + ", gamma " + _tmGamma +
                          ", filmic A " + _tmA + " B " + _tmB + " D " + _tmD);
            }

            // Brightness and gamma: multipliers. Contrast (-1..1): stronger shoulder (A) and toe (D) of the
            // filmic curve, shorter linear section (B). Our own formula, to be tuned in game.
            float c = Mathf.Clamp(p.VanillaTonemapContrast, -1f, 1f);
            tm.m_ToneMappingBoostFactor = _tmBoost * Mathf.Max(0.05f, p.VanillaTonemapBrightness);
            tm.m_ToneMappingGamma = _tmGamma * Mathf.Max(0.05f, p.VanillaTonemapGamma);
            tm.m_ToneMappingParamsFilmic.A = _tmA * (1f + 0.35f * c);
            tm.m_ToneMappingParamsFilmic.B = _tmB * (1f - 0.25f * c);
            tm.m_ToneMappingParamsFilmic.D = _tmD * (1f + 0.35f * c);
        }

        private void UpdateVanillaColorCorrectionLut()
        {
            try
            {
                ColorCorrectionLut vanillaColorCorrectionLut = _camera.gameObject?.GetComponent<ColorCorrectionLut>();

                if (vanillaColorCorrectionLut != null)
                {
                    vanillaColorCorrectionLut.enabled = P.VanillaColorCorrectionLutEnabled;

                    if (ModConfig.Instance.AutomaticColorCorrectionOverride)
                    {
                        int indexOfSelectedColorCorrectionLut = LutManager.Instance.IndexOf(P.VanillaColorCorrectionLutName);

                        if (GameOptionsHelper.GetColorCorrectionOverrideInOptionsGraphicsPanel() != indexOfSelectedColorCorrectionLut)
                        {
                            GameOptionsHelper.SetColorCorrectionOverrideInOptionsGraphicsPanel(indexOfSelectedColorCorrectionLut);
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] ModManager:UpdateVanillaColorCorrectionLut -> Exception: " + e.Message);
            }
        }

        private void UpdateAmbientOcclusion()
        {
            try
            {
                // PostProcessing v1 AO is no longer used: GTAO replaces it (component on the city camera).
                _postProcessingBehaviour.profile.ambientOcclusion.enabled = false;

                bool enabled = P.AmbientOcclusionEnabled;
                var gtao = GTAO.GTAOSettings.Instance;
                if (gtao.Enabled != enabled)
                {
                    gtao.Enabled = enabled;
                    if (!MasterSwitch.Off) gtao.Save();   // OFF changes nothing on disk
                    GTAO.GTAOPanelHost.SyncEnabled(enabled);
                }
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] ModManager:UpdateAmbientOcclusion -> Exception: " + e.Message);
            }
        }

        // PostProcessing's bloom is replaced by Physical Bloom (Source/Bloom, its own settings in PhysicalBloom.xml):
        // always off here. The old profile fields (BloomEnabled, BloomIntensity...) were removed: older profile files
        // still load (XmlSerializer and the YAML import ignore unknown elements).
        private void UpdateBloom()
        {
            try
            {
                _postProcessingBehaviour.profile.bloom.enabled = false;
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] ModManager:UpdateBloom -> Exception: " + e.Message);
            }
        }

        // PostProcessing v1 costs a full-screen pass every frame even when none of its effects is on (a plain copy of
        // the image, plus its own setup on the main thread before and after the city is drawn). This mod uses it only
        // for its anti-aliasing (FXAA, TAA) and the colour grading (with AgX and the dithering); its AO and bloom are
        // always off. With both off the component is disabled: Unity then skips it entirely. Kept on, as before, when
        // the game's tonemapper is off too, and in the info views (where the game may switch its tonemapper off):
        // its copy to 8 bits is then what clips the untonemapped light above 1 before SMAA, FXAA Plus and Local
        // Clarity. With the game's tonemapper on (ColossalFramework.ToneMapping, which does not mark itself
        // [ImageEffectTransformsToLDR]) those effects receive the same tonemapped values in a half-float buffer, as
        // they do in the game without this mod: only the rounding differs. Only the one added here: one that another
        // mod added stays as it is.
        // On at once; off only after the city camera has rendered once more: PostProcessing's own OnPreCull first sees
        // the models switched off and releases what they hold (TAA's full-resolution history, the grading's LUT),
        // which its OnDisable skips for models already off. A change and its undo in the same profile apply never
        // switch it off and on.
        private int _ppOffFrame = -1;     // frame from which the camera must render before the switch-off (-1: none pending)
        private int _ppRenderedFrame = -1;

        private void OnCameraPostRender(Camera cam)
        {
            if (cam == _camera) _ppRenderedFrame = Time.frameCount;
        }

        private void SetPostProcessingOffPending(bool pending)
        {
            if (pending == (_ppOffFrame >= 0)) return;
            if (pending)
            {
                _ppOffFrame = Time.frameCount;
                _ppRenderedFrame = -1;
                Camera.onPostRender += OnCameraPostRender;   // only while a switch-off is pending
            }
            else
            {
                _ppOffFrame = -1;
                Camera.onPostRender -= OnCameraPostRender;
            }
        }

        private bool _infoView;           // an info view is open (from the game's event, which gives the new mode)

        private void SyncPostProcessing()
        {
            if (!_addedPostProcessing || _postProcessingBehaviour == null) { SetPostProcessingOffPending(false); return; }
            PostProcessingProfile profile = _postProcessingBehaviour.profile;
            Profile p = P;
            bool needed = profile == null || profile.antialiasing.enabled || profile.colorGrading.enabled ||
                          (p != null && !p.VanillaTonemappingEnabled) || _infoView;
            if (needed)
            {
                SetPostProcessingOffPending(false);
                if (!_postProcessingBehaviour.enabled) _postProcessingBehaviour.enabled = true;
                return;
            }
            if (!_postProcessingBehaviour.enabled) { SetPostProcessingOffPending(false); return; }
            if (_ppOffFrame < 0) { SetPostProcessingOffPending(true); return; }   // let it render once with its models off
            // The city camera has rendered since (another mod may switch it off for a while: until then it costs
            // nothing, so wait)
            if (_ppRenderedFrame >= _ppOffFrame)
            {
                SetPostProcessingOffPending(false);
                _postProcessingBehaviour.enabled = false;
            }
        }

        private void UpdateColorGrading()
        {
            try
            {
                ColorGradingModel.Settings settings = _colorGradingModel.settings;

                if (P.ColorGradingEnabled)
                {
                    settings.basic.postExposure = P.CGPostExposure;
                    settings.basic.temperature = P.CGTemperature;
                    settings.basic.tint = P.CGTint;
                    settings.basic.hueShift = P.CGHueShift;
                    settings.basic.saturation = P.CGSaturation;
                    settings.basic.contrast = P.CGContrast;
                    // AgX (CGAgX 1; old profiles with 2 = the removed Punchy look also get AgX): PostProcessing's tonemapper off, AgX baked into the LUT (Extras/AgXTonemapper.cs)
                    int agx = Mathf.Clamp(P.CGAgX, 0, 1);
                    RenderIt.Extras.AgXTonemapper.Mode = agx;
                    settings.tonemapping.tonemapper = agx != 0 ? ColorGradingModel.Tonemapper.None
                        : (ColorGradingModel.Tonemapper)Mathf.Clamp(P.CGTonemapper, 0, 2);
                    settings.tonemapping.neutralBlackIn = P.CGNeutralBlackIn;
                    settings.tonemapping.neutralWhiteIn = P.CGNeutralWhiteIn;
                    settings.tonemapping.neutralBlackOut = P.CGNeutralBlackOut;
                    settings.tonemapping.neutralWhiteOut = P.CGNeutralWhiteOut;
                    settings.tonemapping.neutralWhiteLevel = P.CGNeutralWhiteLevel;
                    settings.tonemapping.neutralWhiteClip = P.CGNeutralWhiteClip;
                    settings.channelMixer.red = new Vector3(P.CGChannelMixerRedRed, P.CGChannelMixerRedGreen, P.CGChannelMixerRedBlue);
                    settings.channelMixer.green = new Vector3(P.CGChannelMixerGreenRed, P.CGChannelMixerGreenGreen, P.CGChannelMixerGreenBlue);
                    settings.channelMixer.blue = new Vector3(P.CGChannelMixerBlueRed, P.CGChannelMixerBlueGreen, P.CGChannelMixerBlueBlue);
                    _colorGradingModel.settings = settings;
                    _colorGradingModel.enabled = true;
                }
                else
                {
                    _colorGradingModel.enabled = false;
                    RenderIt.Extras.AgXTonemapper.Mode = 0;
                }

                _postProcessingBehaviour.profile.colorGrading.settings = _colorGradingModel.settings;
                _postProcessingBehaviour.profile.colorGrading.enabled = _colorGradingModel.enabled;
                // Dithering (8-bit banding in skies and smooth walls). Only with colour grading on: on its own it
                // would switch on PostProcessing's full-screen uber pass just for the noise.
                RenderIt.Extras.AgXTonemapper.SetDithering(_postProcessingBehaviour.profile,
                    ModConfig.Instance.DitheringEnabled && P.ColorGradingEnabled);
                SyncPostProcessing();
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] ModManager:UpdateColorGrading -> Exception: " + e.Message);
            }
        }
    }
}
