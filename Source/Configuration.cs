using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Serialization;
using UnityEngine;

public abstract class Configuration<C> where C : class, new()
{
    private static C instance;

    // Built once: Save runs on every slider release and building an XmlSerializer is expensive.
    private static XmlSerializer serializer;

    private static XmlSerializer Serializer
    {
        get { return serializer ?? (serializer = new XmlSerializer(typeof(C))); }
    }

    // What an interrupted save leaves. With the old file still there the .tmp is of no use, and must not come back if the
    // player deletes the file later to start afresh. Without it (stopped between removing the old file and moving the new
    // one in) the .tmp is the configuration, if it is whole.
    public static void RecoverInterruptedSave()
    {
        try
        {
            string configPath = GetConfigPath(), tmp = configPath + ".tmp";
            if (!File.Exists(tmp)) return;
            if (!File.Exists(configPath) && IsWhole(tmp)) File.Move(tmp, configPath);
            else File.Delete(tmp);
        }
        catch (Exception e)
        {
            Debug.Log("[Render It! Plus] Configuration:RecoverInterruptedSave -> Exception: " + e.Message);
        }
    }

    private static bool IsWhole(string path)
    {
        try
        {
            using (StreamReader streamReader = new StreamReader(path)) return Serializer.Deserialize(streamReader) is C;
        }
        catch (InvalidOperationException)   // not a complete XML of this kind; a file that cannot be opened is left alone
        {
            return false;
        }
    }

    public static C Load()
    {
        if (instance == null)
        {
            var configPath = GetConfigPath();

            try
            {
                if (File.Exists(configPath))
                {
                    using (StreamReader streamReader = new StreamReader(configPath))
                    {
                        instance = Serializer.Deserialize(streamReader) as C;
                    }
                }
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] Configuration:Load -> Exception: " + e.Message);
                // The next Save would overwrite the unreadable file (and every profile in it) with defaults:
                // keep a copy so it can be repaired by hand.
                KeepUnreadableCopy(configPath);
            }
        }
        return instance ?? (instance = new C());
    }

    public static void Save()
    {
        if (instance == null) return;

        string configPath = GetConfigPath(), tmp = configPath + ".tmp";

        XmlSerializerNamespaces noNamespaces = new XmlSerializerNamespaces();
        noNamespaces.Add("", "");

        try
        {
            // Serialized in memory first: a failure half way must not leave a truncated file on disk.
            byte[] bytes;
            using (MemoryStream memoryStream = new MemoryStream())
            {
                using (StreamWriter streamWriter = new StreamWriter(memoryStream, new UTF8Encoding(false)))
                {
                    Serializer.Serialize(streamWriter, instance, noNamespaces);
                    streamWriter.Flush();
                    bytes = memoryStream.ToArray();
                }
            }
            // Then to a temporary file, swapped in once it is whole: a full disk or a crash during the write must not
            // cost the old file, which holds every profile.
            File.WriteAllBytes(tmp, bytes);
            if (File.Exists(configPath))
            {
                try { File.Replace(tmp, configPath, null); }
                catch (Exception) { File.Delete(configPath); File.Move(tmp, configPath); }
            }
            else File.Move(tmp, configPath);
        }
        catch (Exception e)
        {
            Debug.Log("[Render It! Plus] Configuration:Save -> Exception: " + e.Message);
            // The .tmp is of no use with the old file still there; without it, the next start looks at it
            try { if (File.Exists(configPath)) File.Delete(tmp); } catch (Exception) { }
        }
    }

    private static void KeepUnreadableCopy(string configPath)
    {
        try
        {
            string copyPath = configPath + ".unreadable";
            File.Copy(configPath, copyPath, true);
            Debug.Log("[Render It! Plus] Configuration:Load -> unreadable file copied to " + copyPath);
        }
        catch (Exception e)
        {
            Debug.Log("[Render It! Plus] Configuration:KeepUnreadableCopy -> Exception: " + e.Message);
        }
    }

    private static string GetConfigPath()
    {
        if (typeof(C).GetCustomAttributes(typeof(ConfigurationPathAttribute), true)
            .FirstOrDefault() is ConfigurationPathAttribute configPathAttribute)
        {
            return configPathAttribute.Value;
        }
        else
        {
            Debug.Log("[Render It! Plus] Configuration:GetConfigPath -> ConfigurationPath attribute missing in " + typeof(C).Name);
            return typeof(C).Name + ".xml";
        }
    }
}

[AttributeUsage(AttributeTargets.Class)]
public class ConfigurationPathAttribute : Attribute
{
    public ConfigurationPathAttribute(string value)
    {
        Value = value;
    }

    public string Value { get; private set; }
}
