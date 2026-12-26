// Default settings shipped with the mod: the files in the Defaults folder next to RenderItPlus.dll are the author's
// own settings, so a new user gets the same image as soon as Render It! Plus is on ("Everything off" in the panel,
// Alt+Shift+R, compares with the game). A shipped file is used only when the user's own file does not exist yet:
// an existing file is never read, changed or replaced. A missing Defaults folder changes nothing (code defaults).
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Xml.Serialization;
using ColossalFramework.IO;
using ColossalFramework.Plugins;
using UnityEngine;

namespace RenderIt
{
    public static class ShippedDefaults
    {
        public const string FolderName = "Defaults";
        public const string ConfigFile = "RenderItPlusConfig.xml";   // in the game folder (ConfigurationPath)
        // In the game's local data folder, next to the other mod settings
        static readonly string[] AppDataFiles = { "GTAO.xml", "LocalClarity.xml", "PhysicalBloom.xml" };

        static bool seeded;

        // Before any settings file is read: ModInfo.OnEnabled and the first ModConfig.Instance call.
        public static void SeedOnce()
        {
            if (seeded) return;
            seeded = true;
            try
            {
                string dir = Folder();
                if (dir == null) return;
                foreach (string name in AppDataFiles)
                    Seed(Path.Combine(dir, name), Path.Combine(DataLocation.localApplicationData, name));
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Render It! Plus] Default settings not copied: " + e.Message);
            }
        }

        // RenderItPlusConfig.xml (profiles and options). True when the shipped file was copied, so that profiles of
        // the original Render It! can be added to it (AddRenderItProfiles) instead of replacing it.
        public static bool SeedConfig()
        {
            try
            {
                string dir = Folder();
                return dir != null && Seed(Path.Combine(dir, ConfigFile), ConfigFile);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Render It! Plus] Default settings not copied: " + e.Message);
                return false;
            }
        }

        // The profiles of the original Render It! (RenderItConfig.xml, same format) are added after the shipped ones,
        // renamed if a name is taken; the shipped active profile stays active. Runs once, on the first start only.
        public static void AddRenderItProfiles(ModConfig config)
        {
            try
            {
                if (config == null || !File.Exists("RenderItConfig.xml")) return;
                ModConfig old;
                using (var reader = new StreamReader("RenderItConfig.xml"))
                    old = new XmlSerializer(typeof(ModConfig)).Deserialize(reader) as ModConfig;
                if (old == null || old.Profiles == null || old.Profiles.Count == 0) return;
                if (config.Profiles == null) config.Profiles = new List<Profile>();
                var names = new HashSet<string>();
                foreach (Profile p in config.Profiles) if (p != null && p.Name != null) names.Add(p.Name);
                // Profile.Active is per profile and ProfileManager takes the first active one in name order:
                // an imported profile that was active in Render It! must not take over from the shipped one.
                bool shippedProfiles = config.Profiles.Count > 0;
                int added = 0;
                foreach (Profile p in old.Profiles)
                {
                    if (p == null) continue;
                    if (shippedProfiles) p.Active = false;
                    string name = string.IsNullOrEmpty(p.Name) ? "Render It!" : p.Name;
                    if (names.Contains(name))
                    {
                        string baseName = name + " (Render It!)";
                        name = baseName;
                        for (int i = 2; names.Contains(name); i++) name = baseName + " " + i;
                    }
                    p.Name = name;
                    names.Add(name);
                    config.Profiles.Add(p);
                    added++;
                }
                config.Save();
                Debug.Log("[Render It! Plus] " + added + " profile(s) added from RenderItConfig.xml");
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] Profile import failed: " + e.Message);
            }
        }

        static bool Seed(string src, string dst)
        {
            // (a .tmp next to the file: the game stopped in the middle of a save, the settings code recovers it)
            if (!File.Exists(src) || File.Exists(dst) || File.Exists(dst + ".tmp")) return false;
            File.Copy(src, dst);
            Debug.Log("[Render It! Plus] Default settings: " + Path.GetFileName(dst) + " created from the mod's " + FolderName + " folder");
            return true;
        }

        static string Folder()
        {
            PluginManager.PluginInfo info = PluginManager.instance.FindPluginInfo(Assembly.GetExecutingAssembly());
            if (info == null) return null;
            string dir = Path.Combine(info.modPath, FolderName);
            return Directory.Exists(dir) ? dir : null;
        }
    }
}
