using ColossalFramework;
using ColossalFramework.UI;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace RenderIt
{
    public class UIUtils
    {
        // Fonts by name: every label, checkbox, drop-down and text field asks for one (several hundred calls while the
        // panels are built), and each lookup used to scan every loaded UIFont (Resources.FindObjectsOfTypeAll).
        private static readonly Dictionary<string, UIFont> _fonts = new Dictionary<string, UIFont>();

        public static UIFont GetUIFont(string name)
        {
            UIFont cached;

            // "!= null" is Unity's check: a font destroyed in the meantime is looked up again.
            if (_fonts.TryGetValue(name, out cached) && cached != null)
            {
                return cached;
            }

            UIFont[] fonts = Resources.FindObjectsOfTypeAll<UIFont>();

            foreach (UIFont font in fonts)
            {
                if (font.name.CompareTo(name) == 0)
                {
                    _fonts[name] = font;

                    return font;
                }
            }

            return null;
        }

        public static UIPanel CreatePanel(string name)
        {
            UIPanel panel = UIView.GetAView()?.AddUIComponent(typeof(UIPanel)) as UIPanel;
            panel.name = name;

            return panel;
        }

        public static UIPanel CreatePanel(UIComponent parent, string name)
        {
            UIPanel panel = parent.AddUIComponent<UIPanel>();
            panel.name = name;

            return panel;
        }

        public static UIScrollablePanel CreateScrollablePanel(UIComponent parent, string name)
        {
            UIScrollablePanel scrollablePanel = parent.AddUIComponent<UIScrollablePanel>();
            scrollablePanel.name = name;

            return scrollablePanel;
        }

        public static UIScrollbar CreateScrollbar(UIComponent parent, string name)
        {
            UIScrollbar scrollbar = parent.AddUIComponent<UIScrollbar>();
            scrollbar.name = name;

            return scrollbar;
        }

        public static UISlicedSprite CreateSlicedSprite(UIComponent parent, string name)
        {
            UISlicedSprite slicedSprite = parent.AddUIComponent<UISlicedSprite>();
            slicedSprite.name = name;

            return slicedSprite;
        }

        public static UILabel CreateTitle(UIComponent parent, string name, string text)
        {
            UILabel label = parent.AddUIComponent<UILabel>();
            label.font = GetUIFont("OpenSans-Bold");
            label.name = name;
            label.text = text;
            label.autoSize = false;
            label.height = 20f;
            label.verticalAlignment = UIVerticalAlignment.Middle;
            label.relativePosition = new Vector3(0f, 0f);

            return label;
        }

        public static UILabel CreateLabel(UIComponent parent, string name, string text)
        {
            UILabel label = parent.AddUIComponent<UILabel>();
            label.name = name;
            label.font = GetUIFont("OpenSans-Regular");
            label.textScale = 0.875f;
            label.text = text;
            label.autoSize = false;
            label.height = 20f;
            label.verticalAlignment = UIVerticalAlignment.Middle;
            label.relativePosition = new Vector3(0f, 0f);

            return label;
        }

        public static UISprite CreateDivider(UIComponent parent, string name, UITextureAtlas atlas)
        {
            UISprite sprite = parent.AddUIComponent<UISprite>();
            sprite.name = name;
            sprite.atlas = atlas;
            sprite.spriteName = "ContentManagerItemBackground";
            sprite.height = 15f;
            sprite.width = parent.width;
            sprite.relativePosition = new Vector3(0f, 0f);

            return sprite;
        }

        public static UITextField CreateTextField(UIComponent parent, string name, UITextureAtlas atlas, string text)
        {
            UITextField textField = parent.AddUIComponent<UITextField>();
            textField.name = name;
            textField.atlas = atlas;
            textField.font = GetUIFont("OpenSans-Regular");
            textField.textScale = 0.875f;
            textField.height = 32f;
            textField.width = parent.width - 10f;
            textField.relativePosition = new Vector3(0f, 0f);

            textField.normalBgSprite = "OptionsDropboxListbox";
            textField.hoveredBgSprite = "OptionsDropboxListboxHovered";
            textField.focusedBgSprite = "OptionsDropboxListboxFocused";
            textField.disabledBgSprite = "OptionsDropboxListboxDisabled";
            textField.selectionSprite = "EmptySprite";

            textField.foregroundSpriteMode = UIForegroundSpriteMode.Stretch;
            textField.horizontalAlignment = UIHorizontalAlignment.Left;
            textField.verticalAlignment = UIVerticalAlignment.Middle;

            textField.padding = new RectOffset(10, 5, 10, 5);

            textField.builtinKeyNavigation = true;
            textField.text = text;

            return textField;
        }

        // Small number field next to the sliders (Render It! Plus).
        public static UITextField CreateNumberField(UIComponent parent, string name, UITextureAtlas atlas, string text)
        {
            UITextField textField = CreateTextField(parent, name, atlas, text);
            textField.height = 20f;
            textField.width = 70f;
            textField.padding = new RectOffset(4, 4, 3, 3);
            textField.horizontalAlignment = UIHorizontalAlignment.Right;
            textField.numericalOnly = false;
            textField.submitOnFocusLost = true;
            textField.selectOnFocus = true;
            return textField;
        }

        public static bool TryParseNumber(string text, out float value)
        {
            text = (text ?? "").Trim().Replace(',', '.').TrimStart('x', 'X');
            // "NaN" / "Infinity" parse as floats but survive Mathf.Clamp: never a value
            return float.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value) &&
                   !float.IsNaN(value) && !float.IsInfinity(value);
        }

        // A number field for the exact value next to a slider whose value label ("numeral") is a child of its title
        // label, as in the panels inherited from the original Render It!. get = the stored value; write = store an
        // exact value as the slider's own handler would. Typing sets the slider without its step (UISlider rounds to
        // it); if putting the step back rounds again, the exact value is written afterwards. Returns the refresh to
        // call when the stored value changes without the slider moving (profile switch onto the same slider step).
        // reset (optional): the right-click value. The panel's own reset moves the slider, which does nothing when the
        // stored value is off the slider's step but rounds to the same position: the exact reset value is then written here.
        public static Action AttachNumberField(UISlider slider, UILabel numeral, UITextureAtlas atlas, Func<float> get, Action<float> write,
                                               Func<float> reset = null)
        {
            int decimals = 1;
            for (float st = slider.stepSize; st < 0.9999f && decimals < 7; st *= 10f) decimals++;
            string format = "0." + new string('#', decimals);
            Func<float, string> text = v => v.ToString(format, System.Globalization.CultureInfo.InvariantCulture);
            UITextField field = CreateNumberField(numeral.parent, numeral.name + "Field", atlas, text(get()));
            field.relativePosition = new Vector3(numeral.relativePosition.x + numeral.width - field.width, numeral.relativePosition.y);
            numeral.relativePosition = new Vector3(numeral.relativePosition.x - field.width - 6f, numeral.relativePosition.y);
            field.tooltip = "Type the exact value and press Enter (" + slider.minValue.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                            " .. " + slider.maxValue.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")";
            slider.eventValueChanged += (component, value) =>
            {
                if (!field.hasFocus) field.text = text(get());
            };
            field.eventTextSubmitted += (component, typedText) =>
            {
                float typed;
                // Focus lost without typing (the text still shows the stored value): nothing written, not even rounded
                if (typedText != text(get()) && TryParseNumber(typedText, out typed))
                {
                    typed = Mathf.Clamp(typed, slider.minValue, slider.maxValue);
                    float oldStep = slider.stepSize;
                    slider.stepSize = 0f;
                    slider.value = typed;
                    slider.stepSize = oldStep;
                    if (get() != typed)
                    {
                        write(typed);
                        numeral.text = get().ToString();
                    }
                }
                field.text = text(get());
            };
            if (reset != null)
            {
                // Registered after the panel's own right-click handler: runs once that one has moved the slider
                slider.eventMouseUp += (component, eventParam) =>
                {
                    if (!eventParam.buttons.IsFlagSet(UIMouseButton.Right)) return;
                    float r = reset();
                    if (get() != r)
                    {
                        write(r);
                        numeral.text = get().ToString();
                    }
                    if (!field.hasFocus) field.text = text(get());
                };
            }
            return () =>
            {
                numeral.text = get().ToString();
                if (!field.hasFocus) field.text = text(get());
            };
        }

        public static UITextField CreateMultilineTextField(UIComponent parent, string name, UITextureAtlas atlas, string text)
        {
            UITextField textField = parent.AddUIComponent<UITextField>();
            textField.name = name;
            textField.atlas = atlas;
            textField.font = GetUIFont("OpenSans-Regular");
            textField.textScale = 0.875f;
            textField.height = 100f;
            textField.width = parent.width - 10f;
            textField.relativePosition = new Vector3(0f, 0f);

            textField.normalBgSprite = "OptionsDropboxListbox";
            textField.hoveredBgSprite = "OptionsDropboxListboxHovered";
            textField.focusedBgSprite = "OptionsDropboxListboxFocused";
            textField.disabledBgSprite = "OptionsDropboxListboxDisabled";
            textField.selectionSprite = "EmptySprite";

            textField.foregroundSpriteMode = UIForegroundSpriteMode.Stretch;
            textField.horizontalAlignment = UIHorizontalAlignment.Left;
            textField.verticalAlignment = UIVerticalAlignment.Top;

            textField.padding = new RectOffset(10, 5, 10, 5);

            textField.multiline = true;
            textField.selectOnFocus = true;
            textField.builtinKeyNavigation = true;
            textField.text = text;

            return textField;
        }

        public static UIDropDown CreateDropDown(UIComponent parent, string name, UITextureAtlas atlas)
        {
            UIDropDown dropDown = parent.AddUIComponent<UIDropDown>();
            dropDown.name = name;
            dropDown.atlas = atlas;
            dropDown.font = GetUIFont("OpenSans-Regular");
            dropDown.textScale = 0.875f;
            dropDown.height = 32f;
            dropDown.width = parent.width - 10f;
            dropDown.relativePosition = new Vector3(0f, 0f);

            dropDown.listBackground = "OptionsDropboxListbox";
            dropDown.listHeight = 200;
            dropDown.listPosition = UIDropDown.PopupListPosition.Automatic;

            dropDown.itemHeight = 24;
            dropDown.itemHover = "ListItemHover";
            dropDown.itemHighlight = "ListItemHighlight";

            dropDown.normalBgSprite = "OptionsDropbox";
            dropDown.hoveredBgSprite = "OptionsDropboxHovered";
            dropDown.focusedBgSprite = "OptionsDropboxFocused";
            dropDown.disabledBgSprite = "OptionsDropboxDisabled";

            dropDown.foregroundSpriteMode = UIForegroundSpriteMode.Stretch;
            dropDown.horizontalAlignment = UIHorizontalAlignment.Center;
            dropDown.verticalAlignment = UIVerticalAlignment.Middle;

            dropDown.itemPadding = new RectOffset(5, 5, 5, 5);
            dropDown.listPadding = new RectOffset(5, 5, 5, 5);
            dropDown.textFieldPadding = new RectOffset(10, 5, 10, 5);

            dropDown.popupColor = new Color32(255, 255, 255, 255);
            dropDown.popupTextColor = new Color32(170, 170, 170, 255);

            dropDown.builtinKeyNavigation = true;

            UIButton button = dropDown.AddUIComponent<UIButton>();
            button.height = dropDown.height;
            button.width = dropDown.width;
            button.relativePosition = new Vector3(0f, 0f);

            dropDown.triggerButton = button;

            dropDown.eventSizeChanged += (component, value) =>
            {
                dropDown.listWidth = (int)value.x;
                button.size = value;
            };

            return dropDown;
        }

        public static UICheckBox CreateCheckBox(UIComponent parent, string name, UITextureAtlas atlas, string text, bool state)
        {
            UICheckBox checkBox = parent.AddUIComponent<UICheckBox>();
            checkBox.name = name;
            checkBox.height = 16f;
            checkBox.width = parent.width - 10f;

            checkBox.builtinKeyNavigation = true;

            UISprite uncheckedSprite = checkBox.AddUIComponent<UISprite>();
            uncheckedSprite.atlas = atlas;
            uncheckedSprite.spriteName = "check-unchecked";
            uncheckedSprite.size = new Vector2(16f, 16f);
            uncheckedSprite.relativePosition = Vector3.zero;

            UISprite checkedSprite = checkBox.AddUIComponent<UISprite>();
            checkedSprite.atlas = atlas;
            checkedSprite.spriteName = "check-checked";
            checkedSprite.size = new Vector2(16f, 16f);
            checkedSprite.relativePosition = Vector3.zero;

            checkBox.label = checkBox.AddUIComponent<UILabel>();
            checkBox.label.font = GetUIFont("OpenSans-Regular");
            checkBox.label.textScale = 0.875f;
            checkBox.label.verticalAlignment = UIVerticalAlignment.Middle;
            checkBox.label.height = 30f;
            checkBox.label.relativePosition = new Vector3(25f, 2f);
            checkBox.label.text = text;

            checkBox.checkedBoxObject = checkedSprite;
            checkBox.isChecked = state;

            return checkBox;
        }

        public static UISlider CreateSlider(UIComponent parent, string name, UITextureAtlas atlas, float min, float max, float step, float scrollWheel, float defaultValue)
        {
            UISlider slider = parent.AddUIComponent<UISlider>();
            slider.name = name;
            slider.atlas = atlas;
            slider.height = 10f;
            slider.width = parent.width - 10f;
            slider.relativePosition = new Vector3(0f, 0f);

            slider.builtinKeyNavigation = true;

            UISlicedSprite slicedSprite = slider.AddUIComponent<UISlicedSprite>();
            slicedSprite.atlas = atlas;
            slicedSprite.spriteName = "ScrollbarTrack";
            slicedSprite.height = slider.height;
            slicedSprite.width = slider.width;
            slicedSprite.relativePosition = new Vector3(0f, 0f);

            UISprite thumbSprite = slider.AddUIComponent<UISprite>();
            thumbSprite.atlas = atlas;
            thumbSprite.spriteName = "ScrollbarThumb";
            thumbSprite.height = 20f;
            thumbSprite.width = 10f;
            thumbSprite.relativePosition = new Vector3(0f, -5f);

            slider.maxValue = max;
            slider.minValue = min;
            slider.stepSize = step;
            slider.scrollWheelAmount = scrollWheel;
            slider.thumbObject = thumbSprite;
            slider.value = defaultValue;

            slider.eventSizeChanged += (component, value) =>
            {
                slicedSprite.width = slicedSprite.parent.width;
            };

            return slider;
        }

        public static UIButton CreatePanelButton(UIComponent parent, string name, UITextureAtlas atlas, string text)
        {
            UIButton button = parent.AddUIComponent<UIButton>();
            button.name = name;
            button.atlas = atlas;

            button.text = text;
            button.textScale = 0.875f;
            button.size = new Vector2(80f, 32f);

            button.normalBgSprite = "ButtonMenu";

            button.hoveredTextColor = new Color32(7, 132, 255, 255);
            button.pressedTextColor = new Color32(30, 30, 44, 255);

            return button;
        }

        public static UIButton CreateButton(UIComponent parent, string name, UITextureAtlas atlas, string spriteName)
        {
            UIButton button = parent.AddUIComponent<UIButton>();
            button.name = name;
            button.atlas = atlas;

            button.normalBgSprite = "OptionBase";
            button.hoveredBgSprite = "OptionBaseHovered";
            button.pressedBgSprite = "OptionBasePressed";
            button.disabledBgSprite = "OptionBaseDisabled";

            button.foregroundSpriteMode = UIForegroundSpriteMode.Stretch;
            button.normalFgSprite = spriteName;
            button.hoveredFgSprite = spriteName;
            button.pressedFgSprite = spriteName;
            button.disabledFgSprite = spriteName;

            return button;
        }

        public static UILabel CreateMenuPanelTitle(UIComponent parent, UITextureAtlas atlas, string title)
        {
            UILabel label = parent.AddUIComponent<UILabel>();
            label.name = "Title";
            label.atlas = atlas;
            label.zOrder = 1;
            label.text = title;
            label.textAlignment = UIHorizontalAlignment.Center;

            return label;
        }

        public static UIButton CreateMenuPanelCloseButton(UIComponent parent, UITextureAtlas atlas)
        {
            UIButton button = parent.AddUIComponent<UIButton>();
            button.name = "CloseButton";
            button.atlas = atlas;
            button.zOrder = 1;

            button.normalBgSprite = "buttonclose";
            button.hoveredBgSprite = "buttonclosehover";
            button.pressedBgSprite = "buttonclosepressed";

            return button;
        }

        public static UIDragHandle CreateMenuPanelDragHandle(UIComponent parent)
        {
            UIDragHandle dragHandle = parent.AddUIComponent<UIDragHandle>();
            dragHandle.name = "DragHandle";
            dragHandle.zOrder = 2;

            dragHandle.target = parent;

            return dragHandle;
        }

        public static UITabstrip CreateTabStrip(UIComponent parent, UITextureAtlas atlas)
        {
            UITabstrip tabstrip = parent.AddUIComponent<UITabstrip>();
            tabstrip.name = "TabStrip";
            tabstrip.atlas = atlas;
            tabstrip.clipChildren = true;

            return tabstrip;
        }

        public static UITabContainer CreateTabContainer(UIComponent parent, UITextureAtlas atlas)
        {
            UITabContainer tabContainer = parent.AddUIComponent<UITabContainer>();
            tabContainer.name = "TabContainer";
            tabContainer.atlas = atlas;

            return tabContainer;
        }

        public static UIButton CreateTabButton(UIComponent parent, UITextureAtlas atlas)
        {
            UIButton button = parent.AddUIComponent<UIButton>();
            button.name = "TabButton";
            button.atlas = atlas;

            button.height = 26f;
            button.width = 120f;

            button.textHorizontalAlignment = UIHorizontalAlignment.Center;
            button.textVerticalAlignment = UIVerticalAlignment.Middle;

            button.normalBgSprite = "GenericTab";
            button.disabledBgSprite = "GenericTabDisabled";
            button.focusedBgSprite = "GenericTabFocused";
            button.hoveredBgSprite = "GenericTabHovered";
            button.pressedBgSprite = "GenericTabPressed";

            button.textColor = new Color32(255, 255, 255, 255);
            button.disabledTextColor = new Color32(111, 111, 111, 255);
            button.focusedTextColor = new Color32(16, 16, 16, 255);
            button.hoveredTextColor = new Color32(255, 255, 255, 255);
            button.pressedTextColor = new Color32(255, 255, 255, 255);

            return button;
        }
    }
}
