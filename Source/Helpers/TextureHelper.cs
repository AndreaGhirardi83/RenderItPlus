using System;
using System.Collections.Generic;
using UnityEngine;
using RenderIt.Managers;

namespace RenderIt.Helpers
{
    // Anisotropic filtering and mipmap bias, per asset category.
    //
    // Changes compared to the original Render It!:
    // - Applied only when one of these settings changes, not on every profile change (it walks every texture
    //   and every prefab: a visible hitch while dragging an unrelated slider).
    // - A negative mipmap bias is applied only to colour maps (_MainTex). On normal/specular maps (_XYSMap,
    //   _XYCAMap) and masks (_ACIMap, _APRMap) it would make highlights and edges sparkle, and there is no TAA
    //   to clean that up. A positive bias (softer) is applied to every map.
    // - Material.HasProperty before GetTexture: no "Material doesn't have a texture property" error in the log.
    // - "General" (every texture in memory) is left alone when it is at 1 / 0.0, instead of setting anisotropic
    //   filtering 1 (= off) on every texture of the game, UI and other mods included. RenderTextures are skipped.
    // - Per-texture levels only work when the global setting allows them: if anisotropic filtering is disabled
    //   in the game's options, it is switched to "per texture" when a level above 1 is chosen.
    public static class TextureHelper
    {
        private static readonly string[] _textureNames = { "_MainTex", "_XYSMap", "_ACIMap", "_APRMap", "_XYCAMap" };
        // Settings of the last full pass and of the current call (two buffers swapped: no allocation per call).
        private const int ValueCount = 28;
        private static int[] _lastValues = new int[ValueCount];
        private static int[] _values = new int[ValueCount];
        private static bool _hasLastValues;
        private static bool _forced;
        // Values each texture had before this helper first changed it: restored by the "everything off" switch.
        private static readonly Dictionary<Texture, KeyValuePair<int, float>> _originals = new Dictionary<Texture, KeyValuePair<int, float>>();
        private static bool _restored;
        private static bool _enabledFromDisabled;   // EnsureAnisotropicAllowed switched the game's "off" to per-texture
        private static AnisotropicFiltering _modeBeforeForce;

        // "Force 16x on every texture": Unity's own global switch (QualitySettings ForceEnable + the global limits),
        // so it also reaches textures this helper never visits (Intersection Marking Tool, Procedural Objects, other
        // mods) and textures created later. No CPU cost: nothing is walked. Per-category levels below 16 are raised.
        private static void UpdateForce()
        {
            bool want = ModConfig.Instance.ForceAniso16 && !MasterSwitch.Off;
            if (want)
            {
                if (!_forced)
                {
                    _modeBeforeForce = QualitySettings.anisotropicFiltering;
                    _forced = true;
                    Texture.SetGlobalAnisotropicFilteringLimits(16, 16);   // once: nothing else changes the limits
                }
                // Checked on every call: the game's options panel can put its own mode back.
                else if (QualitySettings.anisotropicFiltering != AnisotropicFiltering.ForceEnable)
                {
                    _modeBeforeForce = QualitySettings.anisotropicFiltering;   // the player's latest choice: given back later
                    _enabledFromDisabled = false;
                }
                if (QualitySettings.anisotropicFiltering != AnisotropicFiltering.ForceEnable)
                    QualitySettings.anisotropicFiltering = AnisotropicFiltering.ForceEnable;
            }
            else if (_forced)
            {
                _forced = false;
                Texture.SetGlobalAnisotropicFilteringLimits(-1, -1);   // Unity defaults (forced min 9, max 16)
                // Not over a mode chosen in the game's options since
                if (QualitySettings.anisotropicFiltering == AnisotropicFiltering.ForceEnable)
                    QualitySettings.anisotropicFiltering = _modeBeforeForce;
            }
        }

        public static void UpdateAll()
        {
            Profile p = ProfileManager.Instance.ActiveProfile;
            if (p == null) return;
            UpdateForce();   // before reading QualitySettings below, so forcing does not trigger a second full pass

            if (MasterSwitch.Off)
            {
                if (!_restored)
                {
                    RestoreOriginals();
                    DisableAgain();
                }
                return;
            }
            _restored = false;
            // Before the change key below reads QualitySettings.anisotropicFiltering, which this may change
            // (otherwise the next frame would see a new key and run a second full pass)
            EnsureAnisotropicAllowed(p);

            int[] v = _values;
            int n = 0;
            v[n++] = p.GeneralAnisoLevel; v[n++] = p.GeneralMipMapBias; v[n++] = p.GeneralLODIncluded ? 1 : 0;
            v[n++] = p.BuildingsAnisoLevel; v[n++] = p.BuildingsMipMapBias; v[n++] = p.BuildingsLODIncluded ? 1 : 0;
            v[n++] = p.NetworksAnisoLevel; v[n++] = p.NetworksMipMapBias; v[n++] = p.NetworksLODIncluded ? 1 : 0;
            v[n++] = p.PropsAnisoLevel; v[n++] = p.PropsMipMapBias; v[n++] = p.PropsLODIncluded ? 1 : 0;
            v[n++] = p.CitizensAnisoLevel; v[n++] = p.CitizensMipMapBias; v[n++] = p.CitizensLODIncluded ? 1 : 0;
            v[n++] = p.VehiclesAnisoLevel; v[n++] = p.VehiclesMipMapBias; v[n++] = p.VehiclesLODIncluded ? 1 : 0;
            v[n++] = p.TreesAnisoLevel; v[n++] = p.TreesMipMapBias; v[n++] = p.TreesLODIncluded ? 1 : 0;
            // assets loaded since the last pass (e.g. from the asset editor) are picked up too
            v[n++] = (int)PrefabCollection<BuildingInfo>.LoadedCount(); v[n++] = (int)PrefabCollection<NetInfo>.LoadedCount();
            v[n++] = (int)PrefabCollection<PropInfo>.LoadedCount(); v[n++] = (int)PrefabCollection<VehicleInfo>.LoadedCount();
            v[n++] = (int)PrefabCollection<TreeInfo>.LoadedCount(); v[n++] = (int)PrefabCollection<CitizenInfo>.LoadedCount();
            v[n++] = (int)QualitySettings.anisotropicFiltering;   // n == ValueCount
            if (_hasLastValues && SameValues(v, _lastValues)) return;
            _values = _lastValues;
            _lastValues = v;
            _hasLastValues = true;

            // Every pass starts from the originals: a category or "LOD included" switched off, or General back to
            // neutral, must give its textures back, not leave the last values on them
            RestoreOriginals();
            _restored = false;
            UpdateGeneral();
            UpdateBuildings();
            UpdateNetworks();
            UpdateProps();
            UpdateCitizens();
            UpdateVehicles();
            UpdateTrees();
        }

        // Call when a level is loaded: prefab textures are new objects.
        // Note: with "Force enable" in the game's options Unity raises every texture to at least 9, so lower levels
        // have no effect there. Sub-meshes of buildings and vehicles are not visited (as in the original).
        public static void Invalidate()
        {
            _hasLastValues = false;
            _restored = false;
        }

        // Level unloading: give every texture (UI atlases and other mods' textures survive the level) and the
        // global anisotropic mode back to the game, so the menu and the next level start from the real originals.
        public static void Shutdown()
        {
            RestoreOriginals();
            bool force = ModConfig.Instance.ForceAniso16;
            ModConfig.Instance.ForceAniso16 = false;
            try { UpdateForce(); } finally { ModConfig.Instance.ForceAniso16 = force; }
            DisableAgain();
            _originals.Clear();
            _hasLastValues = false;
            _restored = false;
        }

        // "Everything off" switched: the next UpdateAll restores the originals (off) or applies the profile again (on).
        public static void MasterSwitchChanged()
        {
            _hasLastValues = false;
            _restored = false;
        }

        private static void RestoreOriginals()
        {
            foreach (KeyValuePair<Texture, KeyValuePair<int, float>> kv in _originals)
            {
                if (kv.Key == null) continue;   // destroyed since
                kv.Key.anisoLevel = kv.Value.Key;
                kv.Key.mipMapBias = kv.Value.Value;
            }
            _restored = true;
        }

        private static bool SameValues(int[] a, int[] b)
        {
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        // The game's "off" back, unless another mode was chosen in its options since
        private static void DisableAgain()
        {
            if (_enabledFromDisabled && QualitySettings.anisotropicFiltering == AnisotropicFiltering.Enable)
                QualitySettings.anisotropicFiltering = AnisotropicFiltering.Disable;
            _enabledFromDisabled = false;
        }

        private static void EnsureAnisotropicAllowed(Profile p)
        {
            int max = Mathf.Max(Mathf.Max(p.GeneralAnisoLevel, p.BuildingsAnisoLevel), Mathf.Max(p.NetworksAnisoLevel, p.PropsAnisoLevel));
            max = Mathf.Max(max, Mathf.Max(Mathf.Max(p.CitizensAnisoLevel, p.VehiclesAnisoLevel), p.TreesAnisoLevel));
            if (max > 0 && !_forced && QualitySettings.anisotropicFiltering == AnisotropicFiltering.Disable)
            {
                QualitySettings.anisotropicFiltering = AnisotropicFiltering.Enable;
                _enabledFromDisabled = true;
                Debug.Log("[Render It! Plus] Anisotropic filtering was disabled in the game options: set to per-texture.");
            }
        }

        private static void Apply(Texture texture, string textureName, int anisoIndex, int biasIndex)
        {
            if (texture == null || texture is RenderTexture) return;
            if (!_originals.ContainsKey(texture)) _originals[texture] = new KeyValuePair<int, float>(texture.anisoLevel, texture.mipMapBias);
            // Indexes from the profile (an imported or hand-edited one can hold any number): never outside the tables
            texture.anisoLevel = ModInvariables.AnisoLevelsValues[Mathf.Clamp(anisoIndex, 0, ModInvariables.AnisoLevelsValues.Length - 1)];
            float bias = ModInvariables.MipMapBiasValues[Mathf.Clamp(biasIndex, 0, ModInvariables.MipMapBiasValues.Length - 1)];
            if (bias < 0f && textureName != "_MainTex") bias = 0f;
            texture.mipMapBias = bias;
        }

        private static void ApplyMaterial(Material material, int anisoIndex, int biasIndex)
        {
            if (material == null) return;
            for (int i = 0; i < _textureNames.Length; i++)
            {
                string name = _textureNames[i];
                if (material.HasProperty(name)) Apply(material.GetTexture(name), name, anisoIndex, biasIndex);
            }
        }

        private static void UpdateGeneral()
        {
            try
            {
                Profile p = ProfileManager.Instance.ActiveProfile;
                // At 1 / 0.0 General is "don't touch" (UpdateAll has already put the originals back). A negative bias too: it
                // would do nothing here (see below), and level 1 would switch the filtering off on every texture.
                if (p.GeneralAnisoLevel <= 0 &&
                    ModInvariables.MipMapBiasValues[Mathf.Clamp(p.GeneralMipMapBias, 0, ModInvariables.MipMapBiasValues.Length - 1)] <= 0f) return;

                Texture2D[] textures = UnityEngine.Object.FindObjectsOfType<Texture2D>();
                for (int i = 0; i < textures.Length; i++)
                {
                    // Unknown role: a negative bias would also sharpen normal maps (sparkle), so it becomes 0 here;
                    // only a positive (softening) bias is applied by General.
                    Apply(textures[i], "", p.GeneralAnisoLevel, p.GeneralMipMapBias);
                }
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] TextureHelper:UpdateGeneral -> Exception: " + e.Message);
            }
        }

        private static void UpdateBuildings()
        {
            try
            {
                Profile p = ProfileManager.Instance.ActiveProfile;
                for (uint i = 0; i < PrefabCollection<BuildingInfo>.LoadedCount(); i++)
                {
                    BuildingInfo info = PrefabCollection<BuildingInfo>.GetLoaded(i);
                    if (info == null) continue;
                    ApplyMaterial(info.m_material, p.BuildingsAnisoLevel, p.BuildingsMipMapBias);
                    if (p.BuildingsLODIncluded) ApplyMaterial(info.m_lodMaterial, p.BuildingsAnisoLevel, p.BuildingsMipMapBias);
                }
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] TextureHelper:UpdateBuildings -> Exception: " + e.Message);
            }
        }

        private static void UpdateNetworks()
        {
            try
            {
                Profile p = ProfileManager.Instance.ActiveProfile;
                for (uint i = 0; i < PrefabCollection<NetInfo>.LoadedCount(); i++)
                {
                    NetInfo info = PrefabCollection<NetInfo>.GetLoaded(i);
                    if (info == null) continue;
                    if (info.m_segments != null)
                    {
                        foreach (NetInfo.Segment segment in info.m_segments)
                        {
                            if (segment == null) continue;
                            ApplyMaterial(segment.m_material, p.NetworksAnisoLevel, p.NetworksMipMapBias);
                            if (p.NetworksLODIncluded) ApplyMaterial(segment.m_lodMaterial, p.NetworksAnisoLevel, p.NetworksMipMapBias);
                        }
                    }
                    if (info.m_nodes != null)
                    {
                        foreach (NetInfo.Node node in info.m_nodes)
                        {
                            if (node == null) continue;
                            ApplyMaterial(node.m_material, p.NetworksAnisoLevel, p.NetworksMipMapBias);
                            if (p.NetworksLODIncluded) ApplyMaterial(node.m_lodMaterial, p.NetworksAnisoLevel, p.NetworksMipMapBias);
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] TextureHelper:UpdateNetworks -> Exception: " + e.Message);
            }
        }

        private static void UpdateProps()
        {
            try
            {
                Profile p = ProfileManager.Instance.ActiveProfile;
                for (uint i = 0; i < PrefabCollection<PropInfo>.LoadedCount(); i++)
                {
                    PropInfo info = PrefabCollection<PropInfo>.GetLoaded(i);
                    if (info == null) continue;
                    ApplyMaterial(info.m_material, p.PropsAnisoLevel, p.PropsMipMapBias);
                    if (p.PropsLODIncluded) ApplyMaterial(info.m_lodMaterial, p.PropsAnisoLevel, p.PropsMipMapBias);
                }
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] TextureHelper:UpdateProps -> Exception: " + e.Message);
            }
        }

        private static void UpdateCitizens()
        {
            try
            {
                Profile p = ProfileManager.Instance.ActiveProfile;
                for (uint i = 0; i < PrefabCollection<CitizenInfo>.LoadedCount(); i++)
                {
                    CitizenInfo info = PrefabCollection<CitizenInfo>.GetLoaded(i);
                    if (info == null) continue;
                    // As in the original: citizens only through their LOD material.
                    if (p.CitizensLODIncluded) ApplyMaterial(info.m_lodMaterial, p.CitizensAnisoLevel, p.CitizensMipMapBias);
                }
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] TextureHelper:UpdateCitizens -> Exception: " + e.Message);
            }
        }

        private static void UpdateVehicles()
        {
            try
            {
                Profile p = ProfileManager.Instance.ActiveProfile;
                for (uint i = 0; i < PrefabCollection<VehicleInfo>.LoadedCount(); i++)
                {
                    VehicleInfo info = PrefabCollection<VehicleInfo>.GetLoaded(i);
                    if (info == null) continue;
                    ApplyMaterial(info.m_material, p.VehiclesAnisoLevel, p.VehiclesMipMapBias);
                    if (p.VehiclesLODIncluded) ApplyMaterial(info.m_lodMaterial, p.VehiclesAnisoLevel, p.VehiclesMipMapBias);
                }
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] TextureHelper:UpdateVehicles -> Exception: " + e.Message);
            }
        }

        private static void UpdateTrees()
        {
            try
            {
                Profile p = ProfileManager.Instance.ActiveProfile;
                for (uint i = 0; i < PrefabCollection<TreeInfo>.LoadedCount(); i++)
                {
                    TreeInfo info = PrefabCollection<TreeInfo>.GetLoaded(i);
                    if (info == null) continue;
                    ApplyMaterial(info.m_material, p.TreesAnisoLevel, p.TreesMipMapBias);
                    if (p.TreesLODIncluded) ApplyMaterial(info.m_lodMaterial, p.TreesAnisoLevel, p.TreesMipMapBias);
                }
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] TextureHelper:UpdateTrees -> Exception: " + e.Message);
            }
        }
    }
}
