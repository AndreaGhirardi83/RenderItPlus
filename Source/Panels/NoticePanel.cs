// On-screen message in the middle of the city view (why Render It! Plus is off, or which mods it replaces).
using ColossalFramework.UI;
using System;
using UnityEngine;

namespace RenderIt.Panels
{
    public static class NoticePanel
    {
        private const float Width = 620f;

        private static UIPanel _panel;

        // hide: null = no "Don't show again" tick; otherwise called on OK when it is ticked.
        public static void Show(string title, string text, Action hide)
        {
            Close();
            try
            {
                UIView view = UIView.GetAView();
                if (view == null) return;
                UITextureAtlas atlas = ResourceLoader.GetAtlas("Ingame");

                UIPanel panel = UIUtils.CreatePanel("RenderItPlusNoticePanel");
                _panel = panel;
                panel.atlas = atlas;
                panel.backgroundSprite = "MenuPanel2";
                panel.canFocus = true;
                panel.isInteractive = true;
                panel.width = Width;
                panel.height = 300f;

                UILabel titleLabel = UIUtils.CreateMenuPanelTitle(panel, atlas, title);
                titleLabel.relativePosition = new Vector3(Width / 2f - titleLabel.width / 2f, 15f);

                UIDragHandle drag = UIUtils.CreateMenuPanelDragHandle(panel);
                drag.width = Width;
                drag.height = 40f;
                drag.relativePosition = Vector3.zero;

                UILabel label = UIUtils.CreateLabel(panel, "NoticeLabel", "");
                label.verticalAlignment = UIVerticalAlignment.Top;
                label.wordWrap = true;
                label.autoHeight = true;
                label.width = Width - 40f;
                label.relativePosition = new Vector3(20f, 60f);

                UICheckBox tick = null;
                if (hide != null)
                {
                    tick = UIUtils.CreateCheckBox(panel, "NoticeHideCheckBox", atlas, "Don't show again (until the list of mods changes)", false);
                    tick.width = Width - 180f;
                }

                UIButton ok = UIUtils.CreatePanelButton(panel, "NoticeOkButton", atlas, "OK");
                ok.width = 120f;
                ok.eventClick += (component, eventParam) =>
                {
                    if (eventParam.used) return;
                    eventParam.Use();
                    bool hideNext = tick != null && tick.isChecked;
                    Close();
                    if (hideNext) hide();
                };

                // The label knows its height only once the text is laid out: the panel follows it.
                PropertyChangedEventHandler<Vector2> layout = (component, size) =>
                {
                    float bottom = label.relativePosition.y + label.height + 20f;
                    panel.height = bottom + ok.height + 20f;
                    ok.relativePosition = new Vector3(Width - ok.width - 20f, bottom);
                    if (tick != null) tick.relativePosition = new Vector3(20f, bottom + (ok.height - tick.height) / 2f);
                    panel.relativePosition = new Vector3(Mathf.Floor((view.fixedWidth - panel.width) / 2f),
                                                         Mathf.Max(0f, Mathf.Floor((view.fixedHeight - panel.height) / 2f)));
                };
                label.eventSizeChanged += layout;
                label.text = text;
                layout(label, label.size);
                panel.BringToFront();
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] NoticePanel:Show -> Exception: " + e.Message);
                Close();   // a panel left half built would have no OK button
            }
        }

        public static void Close()
        {
            if (_panel != null) UnityEngine.Object.Destroy(_panel.gameObject);
            _panel = null;
        }
    }
}
