using ColossalFramework;
using ColossalFramework.PlatformServices;
using ColossalFramework.UI;
using RenderIt.Managers;
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace RenderIt.Panels
{
    public class ImportExportPanel : UIPanel
    {
        private MainPanel _mainPanel;

        private UITextureAtlas _ingameAtlas;
        private UILabel _title;
        private UIButton _close;
        private UIDragHandle _dragHandle;
        private UITextField _textField;
        private UIButton _copyButton;
        private UIDropDown _fileDropDown;
        private UIButton _importButton;
        private UIButton _saveButton;

        private List<string> _filePaths;
        private List<string> _fileNames;

        public override void Start()
        {
            base.Start();

            try
            {
                if (_mainPanel == null)
                {
                    _mainPanel = GameObject.Find("RenderItPlusMainPanel")?.GetComponent<MainPanel>();
                }

                _ingameAtlas = ResourceLoader.GetAtlas("Ingame");

                _filePaths = new List<string>();
                _fileNames = new List<string>();

                CreateUI();
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] ImportExportPanel:Start -> Exception: " + e.Message);
            }
        }

        public override void Update()
        {
            base.Update();

            try
            {
                // Only while the panel is open: Update also runs while it is hidden, and Ctrl+V is used elsewhere in the game.
                if (isVisible && _textField != null && Input.GetKeyDown(KeyCode.V) && (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)))
                {
                    _textField.text = Clipboard.text;
                }
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] ImportExportPanel:Update -> Exception: " + e.Message);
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
                DestroyGameObject(_textField);
                DestroyGameObject(_copyButton);
                DestroyGameObject(_fileDropDown);
                DestroyGameObject(_importButton);
                DestroyGameObject(_saveButton);
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] ImportExportPanel:OnDestroy -> Exception: " + e.Message);
            }
        }

        private void DestroyGameObject(UIComponent component)
        {
            if (component != null)
            {
                Destroy(component.gameObject);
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
                width = 750f;
                height = 650f;
                relativePosition = new Vector3(Mathf.Floor((GetUIView().fixedWidth - width) / 2f), Mathf.Floor((GetUIView().fixedHeight - height) / 2f));

                _title = UIUtils.CreateMenuPanelTitle(this, _ingameAtlas, "Render It! - Import/Export");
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

                _textField = UIUtils.CreateMultilineTextField(this, "TextField", _ingameAtlas, "");

                _textField.maxLength = 60000;
                _textField.width = width - 20f;
                _textField.height = height - 120f;
                _textField.relativePosition = new Vector3(10f, 60f);

                _copyButton = UIUtils.CreatePanelButton(this, "CopyButton", _ingameAtlas, "Copy");
                _copyButton.tooltip = "Click to copy YAML to or from clipboard";
                _copyButton.relativePosition = new Vector3(10f, height - 50f);
                _copyButton.eventClick += (component, eventParam) =>
                {
                    if (!eventParam.used)
                    {
                        if (_textField.text.Length > 0)
                        {
                            Clipboard.text = _textField.text;
                        }
                        else
                        {
                            _textField.text = Clipboard.text;
                        }

                        eventParam.Use();
                    }
                };

                _fileDropDown = UIUtils.CreateDropDown(this, "FileDropDown", _ingameAtlas);
                _fileDropDown.tooltip = "Select file on your disk drive";
                _fileDropDown.width = width / 2f;
                _fileDropDown.relativePosition = new Vector3(width / 2f - _fileDropDown.width / 2f, height - 50f);
                _fileDropDown.eventSelectedIndexChanged += (component, value) =>
                {
                    if (value != -1 && value < _filePaths.Count)
                    {
                        try
                        {
                            if (File.Exists(_filePaths[value]))
                            {
                                _textField.text = File.ReadAllText(_filePaths[value]);
                            }
                        }
                        catch (Exception e)
                        {
                            Debug.Log("[Render It! Plus] ImportExportPanel: cannot read " + _filePaths[value] + " -> " + e.Message);
                        }
                    }
                };

                _importButton = UIUtils.CreatePanelButton(this, "ImportButton", _ingameAtlas, "Import");
                _importButton.tooltip = "Click to import profile from YAML-format";
                _importButton.relativePosition = new Vector3(width - _importButton.width - 10f, height - 50f);
                _importButton.eventClick += (component, eventParam) =>
                {
                    if (!eventParam.used)
                    {
                        Profile profile = GetProfileFromYaml(_textField.text);

                        if (profile != null)
                        {
                            ProfileManager.Instance.AllProfiles.Add(profile);
                            ProfileManager.Instance.ActiveProfile = profile;
                            if (_mainPanel != null)
                            {
                                _mainPanel.ForceActiveProfile();
                            }
                        }
                        else
                        {
                            ConfirmPanel.ShowModal("Import was unsuccessful", "One or more errors were found in YAML-format. Do you want to try again?", (comp, ret) =>
                            {
                                if (ret == 0)
                                {
                                    Hide();
                                }
                            });
                        }

                        eventParam.Use();
                    }
                };

                _saveButton = UIUtils.CreatePanelButton(this, "SaveButton", _ingameAtlas, "Save");
                _saveButton.tooltip = "Click to save profile to file on your disk drive";
                _saveButton.relativePosition = new Vector3(width - _importButton.width - 10f, height - 50f);
                _saveButton.eventClick += (component, eventParam) =>
                {
                    if (!eventParam.used)
                    {
                        try
                        {
                            if (!Directory.Exists("Profiles"))
                            {
                                Directory.CreateDirectory("Profiles");
                            }

                            string fileName = string.Join("", (ProfileManager.Instance.ActiveProfile.Name ?? "").Split(Path.GetInvalidFileNameChars()));
                            if (fileName.Length == 0) fileName = "Unnamed";

                            File.WriteAllText($"Profiles{Path.DirectorySeparatorChar}{fileName}.renderit", _textField.text);
                        }
                        catch (Exception e)
                        {
                            Debug.Log("[Render It! Plus] ImportExportPanel: cannot save the profile file -> " + e.Message);
                        }

                        eventParam.Use();
                    }
                };
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] ImportExportPanel:CreateUI -> Exception: " + e.Message);
            }
        }

        public void SetMode(bool importing)
        {
            try
            {
                if (importing)
                {
                    _title.text = "Render It! - Import";
                    _title.relativePosition = new Vector3(width / 2f - _title.width / 2f, 15f);
                    _textField.text = "";

                    _filePaths.Clear();
                    _fileNames.Clear();

                    AddProfileFiles("Profiles");

                    try
                    {
                        foreach (PublishedFileId publishedFileId in PlatformService.workshop.GetSubscribedItems())
                        {
                            AddProfileFiles(PlatformService.workshop.GetSubscribedItemPath(publishedFileId));
                        }
                    }
                    catch (Exception e)
                    {
                        Debug.Log("[Render It! Plus] ImportExportPanel: no Workshop profiles -> " + e.Message);
                    }

                    // Deselect first: the index is usually 0 again, and without a change the first file would not
                    // be loaded into the (just emptied) text field when the panel is opened a second time.
                    _fileDropDown.selectedIndex = -1;
                    _fileDropDown.items = _fileNames.ToArray();
                    _fileDropDown.selectedIndex = _fileNames.Count > 0 ? 0 : -1;

                    _fileDropDown.isVisible = true;
                    _importButton.isVisible = true;
                    _saveButton.isVisible = false;
                }
                else
                {
                    _title.text = "Render It! - Export";
                    _title.relativePosition = new Vector3(width / 2f - _title.width / 2f, 15f);
                    _textField.text = GetYamlFromProfile(ProfileManager.Instance.ActiveProfile);

                    _fileDropDown.isVisible = false;
                    _importButton.isVisible = false;
                    _saveButton.isVisible = true;
                }
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] ImportExportPanel:SetMode -> Exception: " + e.Message);
            }
        }

        // A folder that cannot be read is skipped: the profiles of the others stay in the list
        private void AddProfileFiles(string folder)
        {
            try
            {
                if (folder == null || !Directory.Exists(folder)) return;
                foreach (string filePath in Directory.GetFiles(folder, "*.renderit", SearchOption.AllDirectories))
                {
                    _filePaths.Add(filePath);
                    _fileNames.Add(Path.GetFileName(filePath).Replace(".renderit", ""));
                }
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] ImportExportPanel: cannot read " + folder + " -> " + e.Message);
            }
        }

        private string GetYamlFromProfile(Profile profile)
        {
            string yaml = string.Empty;

            try
            {
                ISerializer serializer = new SerializerBuilder()
                    .WithNamingConvention(CamelCaseNamingConvention.Instance)
                    .Build();

                yaml = serializer.Serialize(profile);
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] ImportExportPanel:GetYamlFromProfile -> Exception: " + e.Message);
            }

            return yaml;
        }

        private Profile GetProfileFromYaml(string yaml)
        {
            Profile profile = null;

            try
            {
                IDeserializer deserializer = new DeserializerBuilder()
                    .IgnoreUnmatchedProperties()
                    .WithNamingConvention(CamelCaseNamingConvention.Instance)
                    .Build();

                profile = deserializer.Deserialize<Profile>(yaml);

                if (profile != null)
                {
                    profile.ReplaceNulls();   // empty YAML values: no name, no colour list
                }
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] ImportExportPanel:GetProfileFromYaml -> Exception: " + e.Message);
            }

            return profile;
        }
    }
}
