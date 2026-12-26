using System;
using UnityEngine;
using ColossalFramework.UI;
using System.Reflection;

namespace RenderIt.Helpers
{
    // The game's own graphics options (Options > Graphics), changed through their drop-downs so the game applies
    // and saves them itself.
    public static class GameOptionsHelper
    {
        // Found once and cached (Unity's null check finds them again if the options panel is ever rebuilt).
        private static UIDropDown _colorCorrectionDropdown;
        private static UIDropDown _depthOfFieldDropdown;
        private static UIDropDown _antialiasingDropdown;

        private static UIDropDown FindDropDown(string fieldName)
        {
            OptionsGraphicsPanel optionsGraphicsPanel = GameObject.Find("Graphics")?.GetComponent<OptionsGraphicsPanel>();
            if (optionsGraphicsPanel == null) return null;

            FieldInfo field = typeof(OptionsGraphicsPanel).GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
            return field != null ? field.GetValue(optionsGraphicsPanel) as UIDropDown : null;
        }

        public static int GetColorCorrectionOverrideInOptionsGraphicsPanel()
        {
            try
            {
                if (_colorCorrectionDropdown == null) _colorCorrectionDropdown = FindDropDown("m_ColorCorrectionDropdown");

                return _colorCorrectionDropdown != null ? _colorCorrectionDropdown.selectedIndex : -1;
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] GameOptionsHelper:GetColorCorrectionOverrideInOptionsGraphicsPanel -> Exception: " + e.Message);
                return -1;
            }
        }

        public static void SetColorCorrectionOverrideInOptionsGraphicsPanel(int index)
        {
            try
            {
                if (_colorCorrectionDropdown == null) _colorCorrectionDropdown = FindDropDown("m_ColorCorrectionDropdown");

                if (_colorCorrectionDropdown != null) _colorCorrectionDropdown.selectedIndex = index;
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] GameOptionsHelper:SetColorCorrectionOverrideInOptionsGraphicsPanel -> Exception: " + e.Message);
            }
        }

        public static int GetDepthOfFieldInOptionsGraphicsPanel()
        {
            try
            {
                if (_depthOfFieldDropdown == null) _depthOfFieldDropdown = FindDropDown("m_DOFTypeDropdown");

                return _depthOfFieldDropdown != null ? _depthOfFieldDropdown.selectedIndex : -1;
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] GameOptionsHelper:GetDepthOfFieldInOptionsGraphicsPanel -> Exception: " + e.Message);
                return -1;
            }
        }

        public static void SetDepthOfFieldInOptionsGraphicsPanel(bool enabled)
        {
            try
            {
                if (_depthOfFieldDropdown == null) _depthOfFieldDropdown = FindDropDown("m_DOFTypeDropdown");

                if (_depthOfFieldDropdown != null) _depthOfFieldDropdown.selectedIndex = enabled ? 2 : 0;
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] GameOptionsHelper:SetDepthOfFieldInOptionsGraphicsPanel -> Exception: " + e.Message);
            }
        }

        public static void SetAntialiasingInOptionsGraphicsPanel(bool enabled)
        {
            try
            {
                if (_antialiasingDropdown == null) _antialiasingDropdown = FindDropDown("m_AntialiasingDropdown");

                int index = enabled ? 1 : 0;
                if (_antialiasingDropdown != null && _antialiasingDropdown.selectedIndex != index) _antialiasingDropdown.selectedIndex = index;
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] GameOptionsHelper:SetAntialiasingInOptionsGraphicsPanel -> Exception: " + e.Message);
            }
        }
    }
}
