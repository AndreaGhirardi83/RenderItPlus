using System.IO;
using System.Reflection;
using ColossalFramework.Plugins;
using UnityEngine;

namespace GTAO
{
    // Loads the GTAO shader from the bundle in the Render It! Plus folder.
    public static class GTAOModule
    {
        static Shader cachedShader;
        static bool failureLogged;   // missing/unsupported is logged once per session, not at every city load

        static Shader Fail(string message)
        {
            if (!failureLogged) { failureLogged = true; Debug.LogError(message); }
            return null;
        }

        public static string ModPath
        {
            get
            {
                PluginManager.PluginInfo info = PluginManager.instance.FindPluginInfo(Assembly.GetExecutingAssembly());
                return info != null ? info.modPath : null;
            }
        }

        public static Shader LoadShader()
        {
            if (cachedShader != null) return cachedShader;

            string dir = ModPath;
            if (dir == null) return Fail("[GTAO] Mod folder not found");

            string file = "gtao.bundle";
            if (Application.platform == RuntimePlatform.OSXPlayer) file = Path.Combine("mac", file);
            else if (Application.platform == RuntimePlatform.LinuxPlayer) file = Path.Combine("linux", file);
            string path = Path.Combine(dir, file);

            if (!File.Exists(path)) return Fail("[GTAO] Missing " + path + " (ambient occlusion disabled)");

            AssetBundle bundle = AssetBundle.LoadFromFile(path);
            if (bundle == null) return Fail("[GTAO] Cannot load bundle: " + path);

            Shader[] shaders = bundle.LoadAllAssets<Shader>();
            bundle.Unload(false);
            if (shaders.Length == 0 || !shaders[0].isSupported)
                return Fail("[GTAO] Shader missing or not supported by this GPU/API (" + SystemInfo.graphicsDeviceType + ")");
            cachedShader = shaders[0];
            return cachedShader;
        }
    }
}
