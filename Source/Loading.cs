using ColossalFramework.UI;
using ICities;
using System;
using UnityEngine;
using RenderIt.Helpers;
using RenderIt.Managers;
using RenderIt.Panels;

namespace RenderIt
{

    public class Loading : LoadingExtensionBase
    {
        private GameObject _modManagerGameObject;
        private Camera _cityCamera;

        // Object hosting ModManager and the Extra features (no GameObject.Find by name).
        public static GameObject Host { get; private set; }
        // Physical Bloom is built in for this level (false when the separate mod does the job or the camera is missing)
        public static bool BuiltInBloom { get; private set; }
        public static bool BuiltInClarity { get; private set; }   // false while the separate Local Clarity mod does the job
        // True from OnLevelLoaded to OnLevelUnloading of a city being played (new or saved game, scenario started).
        // In the asset, map, theme and scenario editors the mod does nothing: the Harmony postfixes check this too.
        public static bool InGame { get; private set; }
        private GameObject _mainPanelGameObject;
        private GameObject _importExportPanelGameObject;
        private GameObject _colorsPanelGameObject;
        private GameObject _antiAliasingPanelGameObject;
        private GameObject _colorGradingPanelGameObject;

        // Cities being played only. LoadScenario (like NewScenarioFromGame/Map and UpdateScenarioFrom*) opens the
        // scenario editor; a scenario is played through NewGameFromScenario, and its saves load as LoadGame.
        private static bool IsGameMode(LoadMode mode)
        {
            return mode == LoadMode.NewGame || mode == LoadMode.LoadGame || mode == LoadMode.NewGameFromScenario;
        }

        // A level starts loading: the patches on the other mods must be in place before their own OnLevelLoaded.
        public override void OnCreated(ILoading loading)
        {
            base.OnCreated(loading);
            Patcher.Sync();
        }

        public override void OnLevelLoaded(LoadMode mode)
        {
            InGame = false;
            Patcher.Sync();
            bool city = IsGameMode(mode);
            if (city && OtherMods.Blocked)
            {
                // Relight, Lumina and the original Render It! have priority: nothing of this mod runs.
                Debug.LogWarning("[Render It! Plus] Not active: " + OtherMods.BlockingNames + " enabled, which does the same job and has priority");
                NoticePanel.Show("Render It! Plus", OtherMods.BlockedMessage, null);
                return;
            }
            InGame = city;
            if (!InGame)
            {
                // Editors: no effects, panels or profile (it would be applied over the theme or map being edited).
                Debug.Log("[Render It! Plus] " + mode + ": editor, Render It! Plus stays off (it works only in a city being played)");
                return;
            }

            MasterSwitch.ResetForNewLevel();   // "everything off" of the previous city does not carry over

            try
            {
                RenderIt.Helpers.TextureHelper.Invalidate();   // new level: new prefab textures
                FeatureManager.Instance.Initialize();          // mods may have been enabled or disabled since the last level
                // Mods that do the same job (README, "Other mods"): a warning in the log.
                if (StandaloneModEnabled("GTAO"))
                {
                    Debug.LogWarning("[Render It! Plus] The separate GTAO mod is enabled: ambient occlusion is drawn twice. Disable or remove that mod.");
                }
                _modManagerGameObject = new GameObject("RenderItPlusModManager");
                Host = _modManagerGameObject;
                _modManagerGameObject.AddComponent<ModManager>();
                _modManagerGameObject.AddComponent<RenderIt.Extras.SpeedController>();
                _modManagerGameObject.AddComponent<RenderIt.Extras.CubemapReplacer>();
                _modManagerGameObject.AddComponent<RenderIt.Extras.SunStepController>();
                if (OtherMods.AnyOverridden)
                {
                    _modManagerGameObject.AddComponent<RenderIt.Extras.OtherModsGuard>();
                }
                RenderIt.Extras.DynamicResolution.Sync(_modManagerGameObject);

                // Everything below goes on the camera that renders the city (not Camera.main): the effects use its
                // OnPreCull / OnPostRender / OnRenderImage.
                _cityCamera = CameraUtils.GetCityCamera();
                AddToCityCamera<GTAO.GTAOBehaviour>();
                AddToCityCamera<RenderIt.Extras.ContactShadows>();
                AddToCityCamera<RenderIt.Extras.BounceLight>();
                AddToCityCamera<RenderIt.Extras.MarkingPaint>();
                AddToCityCamera<RenderIt.Extras.SunShadows>();
                AddToCityCamera<RenderIt.Extras.PhysicalLight>();
                AddToCityCamera<RenderIt.Extras.GroundSheen>();
                AddToCityCamera<RenderIt.Extras.AerialPerspective>();
                // Local exposure: after the aerial perspective (it keeps itself last at BeforeImageEffects)
                AddToCityCamera<RenderIt.Extras.LocalExposure>();
                // Physical Bloom (formerly the separate mod; replaces PostProcessing's bloom, which stays off): at
                // BeforeImageEffects after the aerial perspective and before local exposure (it keeps that order by
                // itself). Settings stay in PhysicalBloom.xml, shared with the old mod, so its values carry over. If the
                // old separate mod is still enabled it does the job and the built-in one stays off (two copies would
                // draw the bloom twice and write the same file).
                bool standaloneBloom = StandaloneModEnabled("PhysicalBloom");
                BuiltInBloom = false;
                if (standaloneBloom)
                {
                    Debug.LogWarning("[Render It! Plus] The separate Physical Bloom mod is enabled: built-in bloom off. Disable or remove that mod.");
                }
                if (!standaloneBloom && _cityCamera != null && _cityCamera.GetComponent<PhysicalBloom.PhysicalBloomBehaviour>() == null)
                {
                    PhysicalBloom.PhysicalBloomModule.ShaderSource = () =>
                        RenderIt.Extras.RenderItPlusBundle.LoadShader("Assets/RenderItPlus/PhysicalBloom/PhysicalBloom.shader");
                    PhysicalBloom.PhysicalBloomBehaviour bloom = _cityCamera.gameObject.AddComponent<PhysicalBloom.PhysicalBloomBehaviour>();
                    bloom.enabled = !MasterSwitch.Off;
                    BuiltInBloom = true;
                }
                // Local clarity (formerly the separate Local Clarity mod): the last image effect of the city camera,
                // after PostProcessing, SMAA and FXAA Plus (it keeps itself last). Settings stay in LocalClarity.xml.
                // If the old separate mod is still enabled it does the job (two copies would fight to be last and
                // write the same LocalClarity.xml): the built-in one stays off.
                bool standaloneClarity = StandaloneModEnabled("LocalClarity");
                BuiltInClarity = !standaloneClarity;
                if (standaloneClarity)
                {
                    Debug.LogWarning("[Render It! Plus] The separate Local Clarity mod is enabled: built-in local clarity off. Disable or remove that mod.");
                }
                if (!standaloneClarity && _cityCamera != null && _cityCamera.GetComponent<LocalClarity.LocalClarityBehaviour>() == null)
                {
                    LocalClarity.LocalClarityModule.ShaderSource = name =>
                        name == LocalClarity.LocalClarityModule.ClarityShaderName
                            ? RenderIt.Extras.RenderItPlusBundle.LoadShader("Assets/RenderItPlus/LocalClarity/LocalClarity.shader") : null;
                    LocalClarity.LocalClarityModule.Suspended = () => MasterSwitch.Off;
                    _cityCamera.gameObject.AddComponent<LocalClarity.LocalClarityBehaviour>();
                }
                Debug.Log("[Render It! Plus] City camera: " + (_cityCamera != null ? _cityCamera.name : "not found") +
                          ", Camera.main: " + (Camera.main != null ? Camera.main.name : "none"));

                UIView uiView = UnityEngine.Object.FindObjectOfType<UIView>();
                if (uiView != null)
                {
                    _mainPanelGameObject = new GameObject("RenderItPlusMainPanel");
                    _mainPanelGameObject.transform.parent = uiView.transform;
                    _mainPanelGameObject.AddComponent<MainPanel>();

                    _importExportPanelGameObject = new GameObject("RenderItPlusImportExportPanel");
                    _importExportPanelGameObject.transform.parent = uiView.transform;
                    _importExportPanelGameObject.AddComponent<ImportExportPanel>();

                    _colorsPanelGameObject = new GameObject("RenderItPlusColorsPanel");
                    _colorsPanelGameObject.transform.parent = uiView.transform;
                    _colorsPanelGameObject.AddComponent<ColorsPanel>();

                    _antiAliasingPanelGameObject = new GameObject("RenderItPlusAntiAliasingPanel");
                    _antiAliasingPanelGameObject.transform.parent = uiView.transform;
                    _antiAliasingPanelGameObject.AddComponent<AntiAliasingPanel>();

                    _colorGradingPanelGameObject = new GameObject("RenderItPlusColorGradingPanel");
                    _colorGradingPanelGameObject.transform.parent = uiView.transform;
                    _colorGradingPanelGameObject.AddComponent<ColorGradingPanel>();
                }

                if (OtherMods.AnyOverridden)
                {
                    string key = OtherMods.OverriddenKey;
                    Debug.Log("[Render It! Plus] Has priority over: " + key);
                    if (ModConfig.Instance.HiddenPriorityNotice != key)
                    {
                        NoticePanel.Show("Render It! Plus", OtherMods.OverriddenMessage, () =>
                        {
                            ModConfig.Instance.HiddenPriorityNotice = key;
                            ModConfig.Instance.Save();
                        });
                    }
                }
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] Loading:OnLevelLoaded -> Exception: " + e.Message);
            }
        }

        private void AddToCityCamera<T>() where T : Component
        {
            if (_cityCamera != null && _cityCamera.GetComponent<T>() == null)
            {
                _cityCamera.gameObject.AddComponent<T>();
            }
        }

        private void DestroyOnCityCamera<T>() where T : Component
        {
            T component = _cityCamera.GetComponent<T>();
            if (component != null)
            {
                UnityEngine.Object.Destroy(component);
            }
        }

        private static void DestroyGameObject(ref GameObject gameObject)
        {
            if (gameObject != null)
            {
                UnityEngine.Object.Destroy(gameObject);
            }
            gameObject = null;
        }

        // A separate mod (by assembly name) that is enabled in the Content Manager
        public static bool StandaloneModEnabled(string assemblyName)
        {
            try
            {
                foreach (ColossalFramework.Plugins.PluginManager.PluginInfo p in ColossalFramework.Plugins.PluginManager.instance.GetPluginsInfo())
                {
                    if (p == null || !p.isEnabled || p.userModInstance == null) continue;
                    if (p.userModInstance.GetType().Assembly.GetName().Name == assemblyName) return true;
                }
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] Plugin check failed: " + e.Message);
            }
            return false;
        }

        public override void OnLevelUnloading()
        {
            NoticePanel.Close();

            // Editors, or a mod with priority: OnLevelLoaded created nothing and changed nothing, so there is nothing to save or destroy.
            if (!InGame) return;
            InGame = false;

            try
            {
                // Autosave of the profiles (as if Save were clicked) and of the other settings, including values
                // changed with the wheel or keyboard (sliders save on mouse release).
                ProfileManager.Instance.AutoSave();
                ModConfig.Instance.Save();
                RenderIt.Extras.SunAndPlace.Forget();
                Host = null;

                GTAO.GTAOPanelHost.Destroy();
                RenderIt.Helpers.TextureHelper.Shutdown();

                if (_cityCamera != null)
                {
                    DestroyOnCityCamera<GTAO.GTAOBehaviour>();
                    DestroyOnCityCamera<RenderIt.Extras.ContactShadows>();
                    DestroyOnCityCamera<RenderIt.Extras.BounceLight>();
                    DestroyOnCityCamera<RenderIt.Extras.MarkingPaint>();
                    DestroyOnCityCamera<RenderIt.Extras.SunShadows>();   // gives Unity's shadow collector back
                    DestroyOnCityCamera<RenderIt.Extras.PhysicalLight>();   // gives Unity's lighting pass back
                    DestroyOnCityCamera<RenderIt.Extras.GroundSheen>();
                    DestroyOnCityCamera<RenderIt.Extras.AerialPerspective>();
                    DestroyOnCityCamera<LocalClarity.LocalClarityBehaviour>();
                    DestroyOnCityCamera<RenderIt.Extras.LocalExposure>();
                    DestroyOnCityCamera<PhysicalBloom.PhysicalBloomBehaviour>();
                    _cityCamera = null;
                }

                DestroyGameObject(ref _colorsPanelGameObject);
                DestroyGameObject(ref _antiAliasingPanelGameObject);
                DestroyGameObject(ref _colorGradingPanelGameObject);
                DestroyGameObject(ref _importExportPanelGameObject);
                DestroyGameObject(ref _mainPanelGameObject);
                DestroyGameObject(ref _modManagerGameObject);
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] Loading:OnLevelUnloading -> Exception: " + e.Message);
            }
        }
    }
}
