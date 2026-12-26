// Render It! Plus's own shader bundle (renderitplus.bundle, next to the DLL).
// Loaded once: AssetBundle.LoadFromFile fails if a bundle with the same name is already open,
// so all shaders are extracted together and the bundle is closed straight away.
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using ColossalFramework.Plugins;
using UnityEngine;

namespace RenderIt.Extras
{
    public static class RenderItPlusBundle
    {
        static Dictionary<string, Shader> _shaders;
        // The bundle could not be opened (missing on Mac/Linux, folder not found, unreadable): logged once, not
        // tried again in this session (every effect asks for its shader at each city load).
        static bool _loadFailed;
        static int _supportedCount;                // shaders of the bundle that run on this GPU/API
        static HashSet<string> _reported;          // asset paths already logged as missing or unsupported

        // False on Mac/Linux (no bundle shipped) or when none of its shaders runs here (no Direct3D 11): the Extra
        // tab then shows a notice.
        public static bool Available
        {
            get
            {
                if (!_loadFailed && (_shaders == null || AnyDestroyed())) LoadAll();
                return _shaders != null && _supportedCount > 0;
            }
        }

        public static Shader LoadShader(string assetPath)
        {
            if (!_loadFailed && (_shaders == null || AnyDestroyed())) LoadAll();
            if (_shaders == null) return null;   // why was logged once by LoadAll
            Shader s;
            if (!_shaders.TryGetValue(assetPath.ToLowerInvariant(), out s) || s == null)
            {
                if (ReportOnce(assetPath)) Debug.LogError("[Render It! Plus] Shader " + assetPath + " missing from the bundle");
                return null;
            }
            if (!s.isSupported)
            {
                if (ReportOnce(assetPath)) Debug.LogError("[Render It! Plus] Shader not supported by this GPU/graphics API: " + assetPath);
                return null;
            }
            return s;
        }

        static bool ReportOnce(string assetPath)
        {
            if (_reported == null) _reported = new HashSet<string>();
            return _reported.Add(assetPath);
        }

        static bool AnyDestroyed()
        {
            foreach (var kv in _shaders) if (kv.Value == null) return true;
            return false;
        }

        static void LoadAll()
        {
            _shaders = null;
            _supportedCount = 0;
            _loadFailed = true;   // until the bundle has been read
            PluginManager.PluginInfo info = PluginManager.instance.FindPluginInfo(Assembly.GetExecutingAssembly());
            if (info == null) { Debug.LogError("[Render It! Plus] Mod folder not found"); return; }

            string file = "renderitplus.bundle";
            if (Application.platform == RuntimePlatform.OSXPlayer) file = Path.Combine("mac", file);
            else if (Application.platform == RuntimePlatform.LinuxPlayer) file = Path.Combine("linux", file);
            string path = Path.Combine(info.modPath, file);
            if (!File.Exists(path)) { Debug.LogError("[Render It! Plus] Missing " + path + " (every Render It! Plus shader effect is disabled: sun and contact shadows, bounce light, aerial perspective, local exposure, AgX, SMAA, FXAA Plus, local clarity, Physical Bloom, cubic resolve)"); return; }

            AssetBundle bundle = AssetBundle.LoadFromFile(path);
            if (bundle == null) { Debug.LogError("[Render It! Plus] Cannot load bundle: " + path); return; }
            var result = new Dictionary<string, Shader>();
            try
            {
                foreach (string name in bundle.GetAllAssetNames())
                {
                    Shader s = bundle.LoadAsset<Shader>(name);
                    if (s != null)
                    {
                        result[name.ToLowerInvariant()] = s;
                        if (s.isSupported) _supportedCount++;
                    }
                }
            }
            finally { bundle.Unload(false); }   // always: a bundle left open would make later loads fail
            _shaders = result;
            _loadFailed = false;
            Debug.Log("[Render It! Plus] Shaders loaded from the bundle: " + result.Count + " (" + _supportedCount + " supported by this GPU/graphics API)");
            if (_supportedCount == 0 && result.Count > 0)
                Debug.LogError("[Render It! Plus] No shader of " + path + " runs with this GPU/graphics API (" + SystemInfo.graphicsDeviceType +
                               "): the bundle is built for Windows Direct3D 11. Every Render It! Plus shader effect is disabled.");
        }
    }
}
