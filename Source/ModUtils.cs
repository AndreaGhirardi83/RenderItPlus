using ColossalFramework.Plugins;
using System.Reflection;

namespace RenderIt
{
    public static class ModUtils
    {
        public static bool IsAnyModsEnabled(string[] names)
        {
            foreach (string name in names)
            {
                if (IsModEnabled(name))
                {
                    return true;
                }
            }

            return false;
        }

        public static bool IsModEnabled(string name)
        {
            foreach (PluginManager.PluginInfo plugin in PluginManager.instance.GetPluginsInfo())
            {
                foreach (Assembly assembly in plugin.GetAssemblies())
                {
                    // Two copies (local and Workshop): enabled if any of them is
                    if (assembly.GetName().Name.ToLower() == name && plugin.isEnabled)
                    {
                        return true;
                    }
                }
            }

            return false;
        }
    }
}
