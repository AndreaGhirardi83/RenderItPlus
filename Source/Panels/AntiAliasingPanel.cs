using ColossalFramework.UI;
using RenderIt.Managers;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace RenderIt.Panels
{
    public class AntiAliasingPanel : UIPanel
    {
        private UITextureAtlas _ingameAtlas;
        private UILabel _title;
        private UIButton _close;
        private UIDragHandle _dragHandle;
        private UIScrollablePanel _panel;   // scrolls: the Render It! Plus sections do not fit at 1080 p
        private UIScrollbar _scrollbar;

        private UILabel _fxaaTitle;
        private UILabel _fxaaQualityDropDownLabel;
        private UIDropDown _fxaaQualityDropDown;
        private UISprite _fxaaDivider;
        private UILabel _taaTitle;
        private UILabel _taaJitterSpreadSliderLabel;
        private UILabel _taaJitterSpreadSliderNumeral;
        private UISlider _taaJitterSpreadSlider;
        private UILabel _taaStationaryBlendingSliderLabel;
        private UILabel _taaStationaryBlendingSliderNumeral;
        private UISlider _taaStationaryBlendingSlider;
        private UILabel _taaMotionBlendingSliderLabel;
        private UILabel _taaMotionBlendingSliderNumeral;
        private UISlider _taaMotionBlendingSlider;
        private UILabel _taaSharpenSliderLabel;
        private UILabel _taaSharpenSliderNumeral;
        private UISlider _taaSharpenSlider;

        // SMAA and FXAA Plus (Render It! Plus): controls bound to profile fields, refreshed in ApplyProfile
        private readonly List<UIComponent> _plusComponents = new List<UIComponent>();
        private readonly List<KeyValuePair<UISlider, Func<Profile, float>>> _smaaSliders = new List<KeyValuePair<UISlider, Func<Profile, float>>>();
        private UIDropDown _smaaPresetDropDown;
        private readonly List<Action> _fieldRefresh = new List<Action>();   // number fields next to the sliders
        private bool _taaRefreshing;    // TAA sliders being set from the profile: no write-back
        private bool _applyingProfile;  // ApplyProfile is setting the controls: the FXAA and FXAA Plus lists do not write back
        private bool _smaaRefreshing;   // controls being set from code: do not switch to Custom
        private UICheckBox _smaaPredicationCheckBox;
        private UIDropDown _fxaaPlusPresetDropDown;
        private UIDropDown _fxaaPlusQualityDropDown;

        public override void Start()
        {
            base.Start();

            try
            {
                _ingameAtlas = ResourceLoader.GetAtlas("Ingame");

                CreateUI();
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] AntiAliasingPanel:Start -> Exception: " + e.Message);
            }
        }

        public override void OnDestroy()
        {
            base.OnDestroy();

            try
            {
                DestroyGameObject(_title);
                DestroyGameObject(_close);
                DestroyGameObject(_dragHandle);
                DestroyGameObject(_panel);
                DestroyGameObject(_scrollbar);
                DestroyGameObject(_fxaaTitle);
                DestroyGameObject(_fxaaQualityDropDownLabel);
                DestroyGameObject(_fxaaQualityDropDown);
                DestroyGameObject(_fxaaDivider);
                DestroyGameObject(_taaTitle);
                DestroyGameObject(_taaJitterSpreadSliderLabel);
                DestroyGameObject(_taaJitterSpreadSliderNumeral);
                DestroyGameObject(_taaJitterSpreadSlider);
                DestroyGameObject(_taaStationaryBlendingSliderLabel);
                DestroyGameObject(_taaStationaryBlendingSliderNumeral);
                DestroyGameObject(_taaStationaryBlendingSlider);
                DestroyGameObject(_taaMotionBlendingSliderLabel);
                DestroyGameObject(_taaMotionBlendingSliderNumeral);
                DestroyGameObject(_taaMotionBlendingSlider);
                DestroyGameObject(_taaSharpenSliderLabel);
                DestroyGameObject(_taaSharpenSliderNumeral);
                DestroyGameObject(_taaSharpenSlider);
                foreach (UIComponent c in _plusComponents)
                {
                    DestroyGameObject(c);
                }
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] AntiAliasingPanel:OnDestroy -> Exception: " + e.Message);
            }
        }

        private void DestroyGameObject(UIComponent component)
        {
            if (component != null)
            {
                Destroy(component.gameObject);
            }
        }

        public void ApplyProfile(Profile profile)
        {
            try
            {
                if (profile != null && _taaSharpenSlider != null)   // null until CreateUI has run (Start)
                {
                    // A list shows a number it does not have as its nearest entry: shown only, the profile keeps its
                    // value (ModManager and FXAAPlusEffect clamp it where they use it)
                    _applyingProfile = true;
                    _fxaaQualityDropDown.selectedIndex = Mathf.Clamp(profile.FXAAQuality, 0, ModInvariables.FXAAQuality.Length - 1);

                    // The sliders round to their step and clamp to their range: shown only, not written back
                    _taaRefreshing = true;
                    try
                    {
                        _taaJitterSpreadSlider.value = profile.TAAJitterSpread;
                        _taaStationaryBlendingSlider.value = profile.TAAStationaryBlending;
                        _taaMotionBlendingSlider.value = profile.TAAMotionBlending;
                        _taaSharpenSlider.value = profile.TAASharpen;
                    }
                    finally
                    {
                        _taaRefreshing = false;
                    }

                    // a preset always means its values (profiles saved before the presets existed included)
                    RenderIt.Extras.SMAAEffect.ApplyPreset(profile, profile.SMAAPreset);
                    RefreshSMAAControls(profile);   // also every numeral and number field of this panel

                    if (_fxaaPlusPresetDropDown != null)
                    {
                        _fxaaPlusPresetDropDown.selectedIndex = Mathf.Clamp(profile.FXAAPlusPreset, 0, RenderIt.Extras.FXAAPlusEffect.PresetNames.Length - 1);
                        _fxaaPlusQualityDropDown.selectedIndex = Mathf.Clamp(profile.FXAAPlusQuality, 0, RenderIt.Extras.FXAAPlusEffect.QualityNames.Length - 1);
                    }

                }
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] AntiAliasingPanel:ApplyProfile -> Exception: " + e.Message);
            }
            finally
            {
                _applyingProfile = false;
            }
        }

        private void CreateUI()
        {
            try
            {
                backgroundSprite = "MenuPanel2";
                isVisible = false;
                canFocus = true;
                isInteractive = true;
                width = 400f;
                height = 900f;
                relativePosition = new Vector3(Mathf.Floor((GetUIView().fixedWidth - width) / 2f), Mathf.Floor((GetUIView().fixedHeight - height) / 2f));

                _title = UIUtils.CreateMenuPanelTitle(this, _ingameAtlas, "Render It! - Anti-aliasing");
                _title.relativePosition = new Vector3(width / 2f - _title.width / 2f, 15f);

                _close = UIUtils.CreateMenuPanelCloseButton(this, _ingameAtlas);
                _close.relativePosition = new Vector3(width - 37f, 3f);
                _close.eventClick += (component, eventParam) =>
                {
                    if (!eventParam.used)
                    {
                        _close.parent.Hide();

                        eventParam.Use();
                    }
                };

                _dragHandle = UIUtils.CreateMenuPanelDragHandle(this);
                _dragHandle.width = width - 40f;
                _dragHandle.height = 40f;
                _dragHandle.relativePosition = Vector3.zero;

                _panel = UIUtils.CreateScrollablePanel(this, "AntiAliasingPanel");
                _panel.width = width - 45f;
                _panel.height = height - 60f;
                _panel.relativePosition = new Vector3(15f, 50f);
                _panel.scrollWheelDirection = UIOrientation.Vertical;
                _panel.builtinKeyNavigation = true;
                _panel.clipChildren = true;

                _scrollbar = UIUtils.CreateScrollbar(this, "AntiAliasingScrollbar");
                _scrollbar.width = 20f;
                _scrollbar.height = _panel.height;
                _scrollbar.relativePosition = new Vector3(width - 28f, 50f);
                _scrollbar.orientation = UIOrientation.Vertical;
                _scrollbar.incrementAmount = 38f;
                UISlicedSprite track = UIUtils.CreateSlicedSprite(_scrollbar, "AntiAliasingScrollbarTrack");
                track.width = _scrollbar.width;
                track.height = _scrollbar.height;
                track.relativePosition = Vector3.zero;
                track.spriteName = "ScrollbarTrack";
                track.fillDirection = UIFillDirection.Vertical;
                UISlicedSprite thumb = UIUtils.CreateSlicedSprite(_scrollbar, "AntiAliasingScrollbarThumb");
                thumb.width = _scrollbar.width - 6f;
                thumb.relativePosition = new Vector3(3f, 0f);
                thumb.spriteName = "ScrollbarThumb";
                thumb.fillDirection = UIFillDirection.Vertical;
                _panel.verticalScrollbar = _scrollbar;
                _scrollbar.trackObject = track;
                _scrollbar.thumbObject = thumb;

                _panel.autoLayout = true;
                _panel.autoLayoutStart = LayoutStart.TopLeft;
                _panel.autoLayoutDirection = LayoutDirection.Vertical;
                _panel.autoLayoutPadding.left = 5;
                _panel.autoLayoutPadding.right = 0;
                _panel.autoLayoutPadding.top = 0;
                _panel.autoLayoutPadding.bottom = 10;

                _fxaaTitle = UIUtils.CreateTitle(_panel, "FXAATitle", "Fast Approximate Anti-aliasing (FXAA)");
                _fxaaTitle.tooltip = "A fast technique for platforms that don’t support motion vectors. It contains multiple quality presets\nand as such is also suitable as a fallback solution for slower desktop hardware";

                _fxaaQualityDropDownLabel = UIUtils.CreateLabel(_panel, "FXAAQualityDropDownLabel", "Quality");
                _fxaaQualityDropDownLabel.tooltip = "Set the quality to be used which provides a trade-off between performance and edge quality";

                _fxaaQualityDropDown = UIUtils.CreateDropDown(_panel, "FXAAQualityDropDown", _ingameAtlas);
                _fxaaQualityDropDown.items = ModInvariables.FXAAQuality;
                _fxaaQualityDropDown.selectedIndex = Mathf.Clamp(ProfileManager.Instance.ActiveProfile.FXAAQuality, 0, ModInvariables.FXAAQuality.Length - 1);
                _fxaaQualityDropDown.eventSelectedIndexChanged += (component, value) =>
                {
                    if (value != -1 && !_applyingProfile)
                    {
                        ProfileManager.Instance.ActiveProfile.FXAAQuality = value;
                        ProfileManager.Instance.Apply();
                    }
                };

                _fxaaDivider = UIUtils.CreateDivider(_panel, "FXAADivider", _ingameAtlas);

                _taaTitle = UIUtils.CreateTitle(_panel, "TAATitle", "Temporal Anti-aliasing (TAA)");
                _taaTitle.tooltip = "An advanced technique where frames are accumulated over time in a history buffer to be used to smooth edges more effectively.\nIt is substantially better at smoothing edges in motion but requires motion vectors and is more expensive than FXAA.\nIdeal for faster desktop hardware";

                _taaJitterSpreadSliderLabel = UIUtils.CreateLabel(_panel, "TAAJitterSpreadSliderLabel", "Jitter Spread");
                _taaJitterSpreadSliderLabel.tooltip = "Set the diameter (in texels) inside which jitter samples are spread. Smaller values result in crisper\nbut a more aliased output. Larger values result in more stable but blurrier output";

                _taaJitterSpreadSliderNumeral = UIUtils.CreateLabel(_taaJitterSpreadSliderLabel, "TAAJitterSpreadSliderNumeral", ProfileManager.Instance.ActiveProfile.TAAJitterSpread.ToString());
                _taaJitterSpreadSliderNumeral.width = 100f;
                _taaJitterSpreadSliderNumeral.textAlignment = UIHorizontalAlignment.Right;
                _taaJitterSpreadSliderNumeral.relativePosition = new Vector3(_panel.width - _taaJitterSpreadSliderNumeral.width - 10f, 0f);

                _taaJitterSpreadSlider = UIUtils.CreateSlider(_panel, "TAAJitterSpreadSlider", _ingameAtlas, 0.1f, 1f, 0.01f, 0.01f, ProfileManager.Instance.ActiveProfile.TAAJitterSpread);
                _taaJitterSpreadSlider.eventValueChanged += (component, value) =>
                {
                    if (_taaRefreshing) return;
                    _taaJitterSpreadSliderNumeral.text = value.ToString();
                    ProfileManager.Instance.ActiveProfile.TAAJitterSpread = value;
                    ProfileManager.Instance.Apply();
                };
                _taaJitterSpreadSlider.eventMouseUp += (component, eventParam) =>
                {
                    if (eventParam.buttons.IsFlagSet(UIMouseButton.Right))
                    {
                        _taaJitterSpreadSlider.value = 0.75f;
                    }
                };

                _taaStationaryBlendingSliderLabel = UIUtils.CreateLabel(_panel, "TAAStationaryBlendingSliderLabel", "Stationary Blending");
                _taaStationaryBlendingSliderLabel.tooltip = "Set the blend coefficient for stationary fragments. This setting controls the percentage of history sample\nblended into final color for fragments with minimal active motion";

                _taaStationaryBlendingSliderNumeral = UIUtils.CreateLabel(_taaStationaryBlendingSliderLabel, "TAAStationaryBlendingSliderNumeral", ProfileManager.Instance.ActiveProfile.TAAStationaryBlending.ToString());
                _taaStationaryBlendingSliderNumeral.width = 100f;
                _taaStationaryBlendingSliderNumeral.textAlignment = UIHorizontalAlignment.Right;
                _taaStationaryBlendingSliderNumeral.relativePosition = new Vector3(_panel.width - _taaStationaryBlendingSliderNumeral.width - 10f, 0f);

                _taaStationaryBlendingSlider = UIUtils.CreateSlider(_panel, "TAAStationaryBlendingSlider", _ingameAtlas, 0f, 0.99f, 0.01f, 0.01f, ProfileManager.Instance.ActiveProfile.TAAStationaryBlending);
                _taaStationaryBlendingSlider.eventValueChanged += (component, value) =>
                {
                    if (_taaRefreshing) return;
                    _taaStationaryBlendingSliderNumeral.text = value.ToString();
                    ProfileManager.Instance.ActiveProfile.TAAStationaryBlending = value;
                    ProfileManager.Instance.Apply();
                };
                _taaStationaryBlendingSlider.eventMouseUp += (component, eventParam) =>
                {
                    if (eventParam.buttons.IsFlagSet(UIMouseButton.Right))
                    {
                        _taaStationaryBlendingSlider.value = 0.95f;
                    }
                };

                _taaMotionBlendingSliderLabel = UIUtils.CreateLabel(_panel, "TAAMotionBlendingSliderLabel", "Motion Blending");
                _taaMotionBlendingSliderLabel.tooltip = "Set the blending coefficient for moving fragments. This setting controls the percentage of history sample\nblended into the final color for fragments with significant active motion";

                _taaMotionBlendingSliderNumeral = UIUtils.CreateLabel(_taaMotionBlendingSliderLabel, "TAAMotionBlendingSliderNumeral", ProfileManager.Instance.ActiveProfile.TAAMotionBlending.ToString());
                _taaMotionBlendingSliderNumeral.width = 100f;
                _taaMotionBlendingSliderNumeral.textAlignment = UIHorizontalAlignment.Right;
                _taaMotionBlendingSliderNumeral.relativePosition = new Vector3(_panel.width - _taaMotionBlendingSliderNumeral.width - 10f, 0f);

                _taaMotionBlendingSlider = UIUtils.CreateSlider(_panel, "TAAMotionBlendingSlider", _ingameAtlas, 0f, 0.99f, 0.01f, 0.01f, ProfileManager.Instance.ActiveProfile.TAAMotionBlending);
                _taaMotionBlendingSlider.eventValueChanged += (component, value) =>
                {
                    if (_taaRefreshing) return;
                    _taaMotionBlendingSliderNumeral.text = value.ToString();
                    ProfileManager.Instance.ActiveProfile.TAAMotionBlending = value;
                    ProfileManager.Instance.Apply();
                };
                _taaMotionBlendingSlider.eventMouseUp += (component, eventParam) =>
                {
                    if (eventParam.buttons.IsFlagSet(UIMouseButton.Right))
                    {
                        _taaMotionBlendingSlider.value = 0.85f;
                    }
                };

                _taaSharpenSliderLabel = UIUtils.CreateLabel(_panel, "TAASharpenSliderLabel", "Sharpen");
                _taaSharpenSliderLabel.tooltip = "Set the sharpness to alleviate the slight loss of details in high frequency regions";

                _taaSharpenSliderNumeral = UIUtils.CreateLabel(_taaSharpenSliderLabel, "TAASharpenSliderNumeral", ProfileManager.Instance.ActiveProfile.TAASharpen.ToString());
                _taaSharpenSliderNumeral.width = 100f;
                _taaSharpenSliderNumeral.textAlignment = UIHorizontalAlignment.Right;
                _taaSharpenSliderNumeral.relativePosition = new Vector3(_panel.width - _taaSharpenSliderNumeral.width - 10f, 0f);

                _taaSharpenSlider = UIUtils.CreateSlider(_panel, "TAASharpenSlider", _ingameAtlas, 0f, 3f, 0.03f, 0.03f, ProfileManager.Instance.ActiveProfile.TAASharpen);
                _taaSharpenSlider.eventValueChanged += (component, value) =>
                {
                    if (_taaRefreshing) return;
                    _taaSharpenSliderNumeral.text = value.ToString();
                    ProfileManager.Instance.ActiveProfile.TAASharpen = value;
                    ProfileManager.Instance.Apply();
                };
                _taaSharpenSlider.eventMouseUp += (component, eventParam) =>
                {
                    if (eventParam.buttons.IsFlagSet(UIMouseButton.Right))
                    {
                        _taaSharpenSlider.value = 0.3f;
                    }
                };

                CreateFXAAPlusUI();
                CreateSMAAUI();

                // In the scrolling panel the mouse wheel must scroll, not move the slider under the cursor;
                // dividers fit the narrower content.
                foreach (UIComponent child in _panel.components)
                {
                    UISlider s = child as UISlider;
                    if (s != null) s.scrollWheelAmount = 0f;
                    if (child is UISprite && child.name.EndsWith("Divider")) child.width = _panel.width - 10f;
                }

                // A number field for the exact value next to the TAA sliders (the SMAA ones get theirs in AddPlusSlider)
                _fieldRefresh.Add(UIUtils.AttachNumberField(_taaJitterSpreadSlider, _taaJitterSpreadSliderNumeral, _ingameAtlas,
                    () => ProfileManager.Instance.ActiveProfile.TAAJitterSpread, v => { ProfileManager.Instance.ActiveProfile.TAAJitterSpread = v; ProfileManager.Instance.Apply(); }, () => 0.75f));
                _fieldRefresh.Add(UIUtils.AttachNumberField(_taaStationaryBlendingSlider, _taaStationaryBlendingSliderNumeral, _ingameAtlas,
                    () => ProfileManager.Instance.ActiveProfile.TAAStationaryBlending, v => { ProfileManager.Instance.ActiveProfile.TAAStationaryBlending = v; ProfileManager.Instance.Apply(); }, () => 0.95f));
                _fieldRefresh.Add(UIUtils.AttachNumberField(_taaMotionBlendingSlider, _taaMotionBlendingSliderNumeral, _ingameAtlas,
                    () => ProfileManager.Instance.ActiveProfile.TAAMotionBlending, v => { ProfileManager.Instance.ActiveProfile.TAAMotionBlending = v; ProfileManager.Instance.Apply(); }, () => 0.85f));
                _fieldRefresh.Add(UIUtils.AttachNumberField(_taaSharpenSlider, _taaSharpenSliderNumeral, _ingameAtlas,
                    () => ProfileManager.Instance.ActiveProfile.TAASharpen, v => { ProfileManager.Instance.ActiveProfile.TAASharpen = v; ProfileManager.Instance.Apply(); }, () => 0.3f));

                // Show the active profile whenever the panel opens (some profile changes do not refresh it).
                eventVisibilityChanged += (component, visible) =>
                {
                    if (visible) ApplyProfile(ProfileManager.Instance.ActiveProfile);
                };
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] AntiAliasingPanel:CreateUI -> Exception: " + e.Message);
            }
        }

        private void CreateFXAAPlusUI()
        {
            _plusComponents.Add(UIUtils.CreateDivider(_panel, "FXAAPlusDivider", _ingameAtlas));

            UILabel title = UIUtils.CreateTitle(_panel, "FXAAPlusTitle", "FXAA Plus (Render It! Plus)");
            title.tooltip = "The FXAA above with true colour luma, crisp near the camera and soft far away (Sharpness).\n" +
                            "Choose \"FXAA Plus (Render It! Plus)\" as the anti-aliasing technique.";
            _plusComponents.Add(title);

            UILabel qualityLabel = UIUtils.CreateLabel(_panel, "FXAAPlusQualityLabel", "Quality");
            qualityLabel.tooltip = "How many edges are found, with the same threshold numbers as the FXAA above. Extreme Quality: the most edges.";
            _plusComponents.Add(qualityLabel);
            _fxaaPlusQualityDropDown = UIUtils.CreateDropDown(_panel, "FXAAPlusQuality", _ingameAtlas);
            _fxaaPlusQualityDropDown.items = RenderIt.Extras.FXAAPlusEffect.QualityNames;
            _fxaaPlusQualityDropDown.selectedIndex = Mathf.Clamp(ProfileManager.Instance.ActiveProfile.FXAAPlusQuality, 0, RenderIt.Extras.FXAAPlusEffect.QualityNames.Length - 1);
            _fxaaPlusQualityDropDown.eventSelectedIndexChanged += (component, value) =>
            {
                if (value == -1 || _applyingProfile) return;
                ProfileManager.Instance.ActiveProfile.FXAAPlusQuality = value;
                ProfileManager.Instance.Apply();
            };
            _plusComponents.Add(_fxaaPlusQualityDropDown);

            UILabel presetLabel = UIUtils.CreateLabel(_panel, "FXAAPlusPresetLabel", "Sharpness");
            presetLabel.tooltip = "How much fine detail is blurred, near the camera and far away.\n" +
                                  "Sharp: crispest. Balanced: far away like the FXAA above.\n" +
                                  "Soft: softer near the camera too. Uniform: the same everywhere, like the FXAA above.";
            _plusComponents.Add(presetLabel);
            _fxaaPlusPresetDropDown = UIUtils.CreateDropDown(_panel, "FXAAPlusPreset", _ingameAtlas);
            _fxaaPlusPresetDropDown.items = RenderIt.Extras.FXAAPlusEffect.PresetNames;
            _fxaaPlusPresetDropDown.selectedIndex = Mathf.Clamp(ProfileManager.Instance.ActiveProfile.FXAAPlusPreset, 0, RenderIt.Extras.FXAAPlusEffect.PresetNames.Length - 1);
            _fxaaPlusPresetDropDown.eventSelectedIndexChanged += (component, value) =>
            {
                if (value == -1 || _applyingProfile) return;
                ProfileManager.Instance.ActiveProfile.FXAAPlusPreset = value;
                ProfileManager.Instance.Apply();
            };
            _plusComponents.Add(_fxaaPlusPresetDropDown);
        }

        private void CreateSMAAUI()
        {
            _plusComponents.Add(UIUtils.CreateDivider(_panel, "SMAADivider", _ingameAtlas));

            UILabel title = UIUtils.CreateTitle(_panel, "SMAATitle", "SMAA (Render It! Plus)");
            title.tooltip = "Enhanced subpixel morphological anti-aliasing (original SMAA, Jimenez et al., MIT), \"Ultra\" searches.\n" +
                            "Purely spatial: no jitter and no history, so no shimmer or ghosting from it. Sharper than FXAA:\n" +
                            "it blends only along the edges it finds. Choose \"SMAA (Render It! Plus)\" as the anti-aliasing technique.";
            _plusComponents.Add(title);

            RenderIt.Extras.SMAAEffect.ApplyPreset(ProfileManager.Instance.ActiveProfile, ProfileManager.Instance.ActiveProfile.SMAAPreset);

            UILabel presetLabel = UIUtils.CreateLabel(_panel, "SMAAPresetLabel", "Preset");
            presetLabel.tooltip = "Sharp: only strong edges, textures almost untouched. Balanced: in between.\n" +
                                  "Smooth: the most edges, softens some texture detail. Custom: your slider values.\n" +
                                  "Moving any control below switches to Custom.";
            _plusComponents.Add(presetLabel);
            _smaaPresetDropDown = UIUtils.CreateDropDown(_panel, "SMAAPreset", _ingameAtlas);
            _smaaPresetDropDown.items = RenderIt.Extras.SMAAEffect.PresetNames;
            _smaaPresetDropDown.selectedIndex = Mathf.Clamp(ProfileManager.Instance.ActiveProfile.SMAAPreset, 0, RenderIt.Extras.SMAAEffect.PresetCustom);
            _smaaPresetDropDown.eventSelectedIndexChanged += (component, value) =>
            {
                if (value == -1 || _smaaRefreshing) return;
                Profile profile = ProfileManager.Instance.ActiveProfile;
                if (value == RenderIt.Extras.SMAAEffect.PresetCustom) profile.SMAAPreset = value;
                else RenderIt.Extras.SMAAEffect.ApplyPreset(profile, value);
                RefreshSMAAControls(profile);
                ProfileManager.Instance.Apply();
            };
            _plusComponents.Add(_smaaPresetDropDown);

            AddPlusSlider("SMAAThreshold", "Threshold",
                "Contrast needed to call it an edge. Lower = more edges smoothed (and more texture detail softened).\n" +
                "With depth predication the real threshold is Predication Scale times this away from geometry edges. Ultra: 0.05",
                RenderIt.Extras.SMAAEffect.ThresholdMin, RenderIt.Extras.SMAAEffect.ThresholdMax, 0.005f, 0.05f, p => p.SMAAThreshold, (p, v) => p.SMAAThreshold = v);
            AddPlusSlider("SMAASearchSteps", "Search Steps",
                "How far along an edge SMAA looks for its end (long, nearly horizontal edges such as roofs and roads). Ultra: 32",
                4f, 112f, 1f, 32f, p => p.SMAASearchSteps, (p, v) => p.SMAASearchSteps = v);
            AddPlusSlider("SMAADiagonalSteps", "Diagonal Search Steps",
                "The same for diagonal edges. Ultra: 16",
                1f, 20f, 1f, 16f, p => p.SMAADiagonalSteps, (p, v) => p.SMAADiagonalSteps = v);
            AddPlusSlider("SMAACornerRounding", "Corner Rounding",
                "How much sharp corners are smoothed (%). Lower keeps building corners crisp. Ultra: 25",
                0f, 100f, 1f, 25f, p => p.SMAACornerRounding, (p, v) => p.SMAACornerRounding = v);

            _smaaPredicationCheckBox = UIUtils.CreateCheckBox(_panel, "SMAAPredication", _ingameAtlas, "Depth predication",
                ProfileManager.Instance.ActiveProfile.SMAAPredication);
            _smaaPredicationCheckBox.tooltip = "Uses the depth to lower the threshold on geometry edges and raise it elsewhere:\n" +
                                               "silhouettes smoothed better, textures left sharper";
            _smaaPredicationCheckBox.eventCheckChanged += (component, value) =>
            {
                if (_smaaRefreshing) return;
                ProfileManager.Instance.ActiveProfile.SMAAPredication = value;
                SwitchSMAAToCustom();
                ProfileManager.Instance.Apply();
            };
            _plusComponents.Add(_smaaPredicationCheckBox);

            AddPlusSlider("SMAADepthThreshold", "Depth Threshold",
                "Depth jump that counts as a geometry edge (log2 of the distance: 0.1 = 7%, 0.3 = 23%). Used by depth predication",
                RenderIt.Extras.SMAAEffect.DepthThresholdMin, RenderIt.Extras.SMAAEffect.DepthThresholdMax, 0.01f, 0.1f, p => p.SMAADepthThreshold, (p, v) => p.SMAADepthThreshold = v);
            AddPlusSlider("SMAAPredicationScale", "Predication Scale",
                "Threshold multiplier away from geometry edges (higher = textures left sharper)",
                1f, 5f, 0.1f, 2f, p => p.SMAAPredicationScale, (p, v) => p.SMAAPredicationScale = v);
            AddPlusSlider("SMAAPredicationStrength", "Predication Strength",
                "How much the threshold is lowered on geometry edges",
                0f, 1f, 0.05f, 0.4f, p => p.SMAAPredicationStrength, (p, v) => p.SMAAPredicationStrength = v);
        }

        // Shows the profile's SMAA values in the controls without switching the preset to Custom.
        private void RefreshSMAAControls(Profile profile)
        {
            _smaaRefreshing = true;
            try
            {
                foreach (KeyValuePair<UISlider, Func<Profile, float>> kv in _smaaSliders)
                {
                    kv.Key.value = kv.Value(profile);
                }
                if (_smaaPredicationCheckBox != null) _smaaPredicationCheckBox.isChecked = profile.SMAAPredication;
                if (_smaaPresetDropDown != null) _smaaPresetDropDown.selectedIndex = Mathf.Clamp(profile.SMAAPreset, 0, RenderIt.Extras.SMAAEffect.PresetCustom);
            }
            finally
            {
                _smaaRefreshing = false;
            }
            // Also where a slider did not move: a typed value (0.051) sits on the same step as the preset's (0.05)
            for (int i = 0; i < _fieldRefresh.Count; i++) _fieldRefresh[i]();
        }

        private void SwitchSMAAToCustom()
        {
            Profile profile = ProfileManager.Instance.ActiveProfile;
            if (profile.SMAAPreset == RenderIt.Extras.SMAAEffect.PresetCustom) return;
            profile.SMAAPreset = RenderIt.Extras.SMAAEffect.PresetCustom;
            if (_smaaPresetDropDown != null)
            {
                _smaaRefreshing = true;
                _smaaPresetDropDown.selectedIndex = RenderIt.Extras.SMAAEffect.PresetCustom;
                _smaaRefreshing = false;
            }
        }

        private void AddPlusSlider(string name, string text, string tooltip, float min, float max, float step, float reset,
                                      Func<Profile, float> get, Action<Profile, float> set)
        {
            float value = get(ProfileManager.Instance.ActiveProfile);
            UILabel label = UIUtils.CreateLabel(_panel, name + "Label", text);
            label.tooltip = tooltip;
            UILabel numeral = UIUtils.CreateLabel(label, name + "Numeral", value.ToString());
            numeral.width = 100f;
            numeral.textAlignment = UIHorizontalAlignment.Right;
            numeral.relativePosition = new Vector3(_panel.width - numeral.width - 10f, 0f);

            UISlider slider = UIUtils.CreateSlider(_panel, name + "Slider", _ingameAtlas, min, max, step, 0f, value);
            slider.eventValueChanged += (component, v) =>
            {
                numeral.text = v.ToString();
                if (_smaaRefreshing) return;
                set(ProfileManager.Instance.ActiveProfile, v);
                SwitchSMAAToCustom();
                ProfileManager.Instance.Apply();
            };
            slider.eventMouseUp += (component, eventParam) =>
            {
                if (eventParam.buttons.IsFlagSet(UIMouseButton.Right))
                {
                    slider.value = reset;
                }
            };
            _fieldRefresh.Add(UIUtils.AttachNumberField(slider, numeral, _ingameAtlas, () => get(ProfileManager.Instance.ActiveProfile), v =>
            {
                set(ProfileManager.Instance.ActiveProfile, v);
                SwitchSMAAToCustom();
                ProfileManager.Instance.Apply();
            }, () => reset));
            _plusComponents.Add(label);   // the numeral and the number field are its children
            _plusComponents.Add(slider);
            _smaaSliders.Add(new KeyValuePair<UISlider, Func<Profile, float>>(slider, get));
        }
    }
}
