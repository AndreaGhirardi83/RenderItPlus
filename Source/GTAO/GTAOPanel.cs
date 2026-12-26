using System;
using ColossalFramework.UI;
using UnityEngine;

namespace GTAO
{
    // Opens the GTAO panel from the AO "Edit" button in the main panel.
    // The panel has no Update(): when closed it costs nothing per frame.
    public static class GTAOPanelHost
    {
        static GTAOPanel panel;

        public static void Toggle()
        {
            if (panel == null)
            {
                panel = UIView.GetAView().AddUIComponent(typeof(GTAOPanel)) as GTAOPanel;
                panel.Show(true);
                return;
            }
            if (panel.isVisible) { panel.Hide(); return; }
            panel.Show(true);
            RefreshIfNeeded();   // not followed while hidden
        }

        public static void Destroy()
        {
            if (panel != null) { UnityEngine.Object.Destroy(panel.gameObject); panel = null; }
        }

        // Bounce light switched on or off: the wide layer's controls change (GTAOControls). Called every frame by
        // GTAOBehaviour.Update: a null check and a bool compare, the rebuild only on a change.
        public static void RefreshIfNeeded()
        {
            if (panel != null && panel.isVisible && panel.BuiltBounce != GTAOSettings.BounceLightActive) panel.Rebuild();
        }

        // AO switched from outside this panel (profile checkbox, profile change, Alt+Shift+Z): show it here too.
        public static void SyncEnabled(bool value)
        {
            if (panel != null) panel.SyncEnabled(value);
        }
    }
    public class GTAOPanel : UIPanel, IControlSink
    {
        const float PanelWidth = 460f, PanelHeight = 640f, TitleHeight = 40f, Margin = 10f;

        UIScrollablePanel content;

        public override void Awake()
        {
            base.Awake();
            name = "GTAO_R2Panel";
            backgroundSprite = "MenuPanel2";
            size = new Vector2(PanelWidth, PanelHeight);
            canFocus = true;
            isInteractive = true;
            clipChildren = true;
        }

        public override void Start()
        {
            base.Start();

            var view = GetUIView();
            Vector2 screen = view != null ? view.GetScreenResolution() : new Vector2(1920f, 1080f);
            relativePosition = new Vector3(Mathf.Round((screen.x - width) * 0.5f), Mathf.Round((screen.y - height) * 0.3f));

            var title = AddUIComponent<UILabel>();
            title.text = "Ambient occlusion (GTAO)";
            title.textScale = 1.1f;
            title.relativePosition = new Vector3(Margin + 4f, 12f);

            var drag = AddUIComponent<UIDragHandle>();
            drag.target = this;
            drag.relativePosition = Vector3.zero;
            drag.size = new Vector2(PanelWidth - 40f, TitleHeight);

            var close = AddUIComponent<UIButton>();
            close.normalBgSprite = "buttonclose";
            close.hoveredBgSprite = "buttonclosehover";
            close.pressedBgSprite = "buttonclosepressed";
            close.size = new Vector2(32f, 32f);
            close.relativePosition = new Vector3(PanelWidth - 36f, 4f);
            close.eventClick += (c, p) => Hide();

            content = AddUIComponent<UIScrollablePanel>();
            content.relativePosition = new Vector3(Margin, TitleHeight + 4f);
            content.size = new Vector2(PanelWidth - 2f * Margin - 14f, PanelHeight - TitleHeight - 4f - Margin);
            content.autoLayout = true;
            content.autoLayoutDirection = LayoutDirection.Vertical;
            content.autoLayoutPadding = new RectOffset(0, 0, 0, 4);
            content.clipChildren = true;
            content.scrollWheelDirection = UIOrientation.Vertical;
            content.builtinKeyNavigation = true;

            AddScrollbar();
            BuildControls();
        }

        void AddScrollbar()
        {
            var bar = AddUIComponent<UIScrollbar>();
            bar.orientation = UIOrientation.Vertical;
            bar.size = new Vector2(10f, content.height);
            bar.relativePosition = new Vector3(PanelWidth - Margin - 10f, content.relativePosition.y);
            bar.incrementAmount = 40f;
            bar.minValue = 0f;
            bar.autoHide = true;

            var track = bar.AddUIComponent<UISlicedSprite>();
            track.spriteName = "ScrollbarTrack";
            track.relativePosition = Vector3.zero;
            track.size = bar.size;
            bar.trackObject = track;

            var thumb = track.AddUIComponent<UISlicedSprite>();
            thumb.spriteName = "ScrollbarThumb";
            thumb.relativePosition = Vector3.zero;
            thumb.width = 10f;
            bar.thumbObject = thumb;

            content.verticalScrollbar = bar;
        }

        UIHelper helper;

        // Bounce light state the controls were built for (GTAOControls shows fewer wide-layer controls with it on)
        public bool BuiltBounce { get; private set; }

        void BuildControls()
        {
            BuiltBounce = GTAOSettings.BounceLightActive;
            helper = new UIHelper(content);
            GTAOControls.Build(this);
        }

        public void Rebuild()
        {
            if (content == null) { BuiltBounce = GTAOSettings.BounceLightActive; return; }   // Start has not run: it builds
            Vector2 scroll = content.scrollPosition;
            for (int i = content.components.Count - 1; i >= 0; i--)
            {
                UIComponent child = content.components[i];
                content.RemoveUIComponent(child);
                Destroy(child.gameObject);
            }
            enabledCheck = null;
            BuildControls();
            content.scrollPosition = scroll;
        }

        float RowWidth { get { return content.width - 4f; } }

        public void Group(string text)
        {
            var l = content.AddUIComponent<UILabel>();
            l.text = text;
            l.textScale = 1.0f;
            l.textColor = new Color32(255, 200, 90, 255);
            l.autoSize = false;
            l.size = new Vector2(RowWidth, 26f);
            l.verticalAlignment = UIVerticalAlignment.Bottom;
        }

        // The effect's own switch: the first "Enabled" of GTAOControls. Kept to follow changes made elsewhere.
        UICheckBox enabledCheck;
        bool syncing;

        public void Check(string text, bool value, Action<bool> set)
        {
            var cb = helper.AddCheckbox(text, value, v => { if (!syncing) set(v); }) as UICheckBox;
            if (cb == null) return;
            cb.width = RowWidth;
            if (enabledCheck == null && text == "Enabled") enabledCheck = cb;
        }

        // Display only: the setting itself was already changed by the caller.
        public void SyncEnabled(bool value)
        {
            if (enabledCheck == null || enabledCheck.isChecked == value) return;
            syncing = true;
            try { enabledCheck.isChecked = value; }
            finally { syncing = false; }
        }

        public void Drop(string text, string[] items, int value, Action<int> set)
        {
            var dd = helper.AddDropdown(text, items, value, v => set(v)) as UIDropDown;
            if (dd == null) return;
            dd.width = RowWidth - 10f;
            if (dd.parent != null) dd.parent.width = RowWidth;
        }

        public void Slider(string text, float min, float max, float step, float value, string fmt, Action<float> set)
        {
            UILabel label = null;
            var sl = helper.AddSlider(text, min, max, step, value, v =>
            {
                set(v);
                if (label != null) label.text = text + ": " + v.ToString(fmt);
            }) as UISlider;
            if (sl == null) return;
            if (sl.parent != null)
            {
                sl.parent.width = RowWidth;
                label = sl.parent.Find<UILabel>("Label");
                if (label != null)
                {
                    // one line, no wrapping: long labels stay readable and do not overlap the slider
                    label.wordWrap = false;
                    label.autoSize = true;
                    label.textScale = 0.95f;
                    label.text = text + ": " + value.ToString(fmt);
                }
            }
            sl.width = RowWidth - 10f;
            // the stock options slider is almost invisible on this panel background: give it a visible track
            sl.backgroundSprite = "GenericPanelWhite";
            sl.color = new Color32(110, 120, 130, 255);
            if (sl.height < 12f) sl.height = 12f;
            var thumb = sl.thumbObject as UISprite;
            if (thumb != null) thumb.color = new Color32(255, 255, 255, 255);
        }
    }
}
