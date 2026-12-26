// Replaces the game's cubemaps (reflected sky / ambient light).
// Written from scratch for Render It! Plus; reads packs in the CubemapReplacements.xml format
// already used by Workshop packs for Cubemap Replacer and Lumina.
using System;
using System.Collections.Generic;
using System.IO;
using System.Xml.Serialization;
using ColossalFramework.Plugins;
using UnityEngine;

namespace RenderIt.Extras
{
    [XmlRoot("CubemapReplacementsConfig")]
    public class CubemapPackFile
    {
        [XmlArray("CubemapReplacements")]
        [XmlArrayItem("CubemapReplacement")]
        public List<CubemapPackEntry> Entries = new List<CubemapPackEntry>();
    }

    public class CubemapPackEntry
    {
        [XmlAttribute("size")] public int Size = 1024;
        [XmlAttribute("is_split_format")] public bool SplitFormat;
        [XmlAttribute("is_outer_space")] public bool IsOuterSpace;
        [XmlAttribute("is_night")] public bool IsNight;
        [XmlAttribute("code")] public string Code = "";
        [XmlAttribute("description")] public string Description = "";
        [XmlAttribute("file_prefix")] public string FilePrefix = "";
        [XmlAttribute("time_period")] public string TimePeriod;

        [XmlIgnore] public string Directory;

        public bool IsNightEntry
        {
            // Like Cubemap Replacer: is_night counts even if time_period says "day".
            get { return TimePeriod == "night" || IsNight; }
        }
    }

    public enum CubemapSlot { Day, Night, OuterSpace }

    public class CubemapReplacer : MonoBehaviour
    {
        public const string Vanilla = "vanilla";
        private const string PackFileName = "CubemapReplacements.xml";
        private static readonly int EnvironmentCubemapId = Shader.PropertyToID("_EnvironmentCubemap");

        private static readonly Dictionary<string, CubemapPackEntry> DayPacks = new Dictionary<string, CubemapPackEntry>();
        private static readonly Dictionary<string, CubemapPackEntry> NightPacks = new Dictionary<string, CubemapPackEntry>();
        private static readonly Dictionary<string, CubemapPackEntry> SpacePacks = new Dictionary<string, CubemapPackEntry>();
        private static bool _scanned;

        public static CubemapReplacer Instance { get; private set; }

        private RenderProperties _renderProperties;
        private DayNightProperties _dayNightProperties;
        private Cubemap _vanillaCubemap;
        private Cubemap _vanillaOuterSpace;

        private Cubemap _day, _night, _space;          // created by us (to be destroyed)
        private string _dayCode, _nightCode, _spaceCode;

        // ---------------- pack list ----------------

        public static void ScanPacks()
        {
            if (_scanned) return;
            _scanned = true;

            foreach (PluginManager.PluginInfo plugin in PluginManager.instance.GetPluginsInfo())
            {
                if (!plugin.isEnabled) continue;
                string file = Path.Combine(plugin.modPath, PackFileName);
                if (!File.Exists(file)) continue;

                try
                {
                    CubemapPackFile pack;
                    using (StreamReader reader = new StreamReader(file))
                    {
                        pack = (CubemapPackFile)new XmlSerializer(typeof(CubemapPackFile)).Deserialize(reader);
                    }

                    foreach (CubemapPackEntry e in pack.Entries)
                    {
                        if (string.IsNullOrEmpty(e.Code) || string.IsNullOrEmpty(e.Description)) continue;
                        e.Directory = plugin.modPath;
                        Dictionary<string, CubemapPackEntry> target = e.IsOuterSpace ? SpacePacks : e.IsNightEntry ? NightPacks : DayPacks;
                        if (!target.ContainsKey(e.Code)) target.Add(e.Code, e);
                    }
                }
                catch (Exception ex)
                {
                    Debug.Log("[Render It! Plus] Cubemap: invalid file in " + plugin.name + ": " + ex.Message);
                }
            }

            Debug.Log("[Render It! Plus] Cubemaps found: day " + DayPacks.Count + ", night " + NightPacks.Count + ", space " + SpacePacks.Count);
        }

        // Codes and descriptions for the dropdown (the first is always "vanilla").
        public static void GetChoices(CubemapSlot slot, out string[] codes, out string[] labels)
        {
            ScanPacks();
            Dictionary<string, CubemapPackEntry> source = slot == CubemapSlot.Day ? DayPacks : slot == CubemapSlot.Night ? NightPacks : SpacePacks;
            List<string> c = new List<string> { Vanilla };
            List<string> l = new List<string> { "Vanilla (game)" };
            foreach (KeyValuePair<string, CubemapPackEntry> kv in source)
            {
                c.Add(kv.Key);
                l.Add(kv.Value.Description);
            }
            codes = c.ToArray();
            labels = l.ToArray();
        }

        // ---------------- lifecycle ----------------

        public void Awake()
        {
            Instance = this;
            _scanned = false;   // on every load: packs enabled in the meantime
            DayPacks.Clear(); NightPacks.Clear(); SpacePacks.Clear();
        }

        public void Start()
        {
            _renderProperties = FindObjectOfType<RenderProperties>();
            _dayNightProperties = DayNightProperties.instance;
            _vanillaCubemap = _renderProperties != null ? _renderProperties.m_cubemap : null;
            _vanillaOuterSpace = _dayNightProperties != null ? _dayNightProperties.m_OuterSpaceCubemap : null;
            ApplyConfig();
        }

        public void ApplyConfig()
        {
            Set(CubemapSlot.Day, ModConfig.Instance.CubemapDay);
            Set(CubemapSlot.Night, ModConfig.Instance.CubemapNight);
            Set(CubemapSlot.OuterSpace, ModConfig.Instance.CubemapOuterSpace);
        }

        public void Set(CubemapSlot slot, string code)
        {
            if (string.IsNullOrEmpty(code)) code = Vanilla;
            if (code == CurrentCode(slot)) return;

            Cubemap created = null;
            if (code != Vanilla)
            {
                ScanPacks();
                Dictionary<string, CubemapPackEntry> source = slot == CubemapSlot.Day ? DayPacks : slot == CubemapSlot.Night ? NightPacks : SpacePacks;
                CubemapPackEntry entry;
                if (!source.TryGetValue(code, out entry))
                {
                    Debug.Log("[Render It! Plus] Cubemap '" + code + "' not found: the pack is disabled or unsubscribed. Using the game's cubemap.");
                    code = Vanilla;
                }
                else
                {
                    try
                    {
                        created = Build(entry);
                    }
                    catch (Exception e)
                    {
                        Debug.Log("[Render It! Plus] Cubemap '" + code + "' not loaded: " + e.Message);
                        code = Vanilla;
                    }
                }
            }

            switch (slot)
            {
                case CubemapSlot.Day:
                    if (_day != null) Destroy(_day);
                    _day = created; _dayCode = code;
                    break;
                case CubemapSlot.Night:
                    if (_night != null) Destroy(_night);
                    _night = created; _nightCode = code;
                    break;
                default:
                    if (_space != null) Destroy(_space);
                    _space = created; _spaceCode = code;
                    if (_dayNightProperties != null && !MasterSwitch.Off)   // while everything is off it is applied on ON
                        _dayNightProperties.m_OuterSpaceCubemap = _space != null ? _space : _vanillaOuterSpace;
                    break;
            }
            RestoreVanillaIfUnused();
        }

        // Restore the game's cubemap at once when no custom one is left
        // (from then on LateUpdate does nothing).
        private void RestoreVanillaIfUnused()
        {
            if (_day == null && _night == null && _vanillaCubemap != null)
                Shader.SetGlobalTexture(EnvironmentCubemapId, _vanillaCubemap);
        }

        private string CurrentCode(CubemapSlot slot)
        {
            return slot == CubemapSlot.Day ? _dayCode : slot == CubemapSlot.Night ? _nightCode : _spaceCode;
        }

        // The game sets _EnvironmentCubemap from RenderProperties: we override it afterwards, only when needed.
        private bool _bypassed;

        public void LateUpdate()
        {
            // "Everything off": the game's own cubemaps, once; the custom ones come back when switched on.
            if (MasterSwitch.Off)
            {
                if (!_bypassed)
                {
                    _bypassed = true;
                    if (_vanillaCubemap != null) Shader.SetGlobalTexture(EnvironmentCubemapId, _vanillaCubemap);
                    if (_dayNightProperties != null && _vanillaOuterSpace != null) _dayNightProperties.m_OuterSpaceCubemap = _vanillaOuterSpace;
                }
                return;
            }
            if (_bypassed)
            {
                _bypassed = false;
                if (_dayNightProperties != null) _dayNightProperties.m_OuterSpaceCubemap = _space != null ? _space : _vanillaOuterSpace;
            }
            if (_day == null && _night == null) return;

            bool night = SimulationManager.instance.m_isNightTime;
            Cubemap wanted = night ? (_night != null ? _night : _vanillaCubemap) : (_day != null ? _day : _vanillaCubemap);
            if (wanted != null)
            {
                Shader.SetGlobalTexture(EnvironmentCubemapId, wanted);
            }
        }

        public void OnDestroy()
        {
            if (_vanillaCubemap != null) Shader.SetGlobalTexture(EnvironmentCubemapId, _vanillaCubemap);
            if (_dayNightProperties != null && _vanillaOuterSpace != null) _dayNightProperties.m_OuterSpaceCubemap = _vanillaOuterSpace;
            if (_day != null) Destroy(_day);
            if (_night != null) Destroy(_night);
            if (_space != null) Destroy(_space);
            if (Instance == this) Instance = null;
        }

        // ---------------- cubemap building ----------------

        private static Cubemap Build(CubemapPackEntry entry)
        {
            int size = entry.Size;
            if (size <= 0) throw new InvalidDataException("invalid size " + size);
            Cubemap cube = new Cubemap(size, TextureFormat.ARGB32, true)
            {
                name = "RenderItPlus_" + entry.Code,
                wrapMode = TextureWrapMode.Clamp
            };

            try
            {
                Fill(cube, entry, size);
            }
            catch
            {
                Destroy(cube);   // a missing or wrong image must not leave the empty cubemap behind
                throw;
            }

            cube.anisoLevel = 9;
            cube.filterMode = FilterMode.Trilinear;
            cube.SmoothEdges();
            cube.Apply(true, true);   // mipmaps and no copy kept in RAM
            return cube;
        }

        private static void Fill(Cubemap cube, CubemapPackEntry entry, int size)
        {
            string prefix = entry.FilePrefix ?? "";
            if (entry.SplitFormat)
            {
                // Six separate images, each size x size.
                string[] names = { "posx", "negx", "posy", "negy", "posz", "negz" };
                CubemapFace[] faces = { CubemapFace.PositiveX, CubemapFace.NegativeX, CubemapFace.PositiveY, CubemapFace.NegativeY, CubemapFace.PositiveZ, CubemapFace.NegativeZ };
                for (int i = 0; i < 6; i++)
                {
                    Texture2D tex = LoadPng(Path.Combine(entry.Directory, prefix + names[i] + ".png"));
                    try { CopyFace(tex, cube, faces[i], 0, (tex.height / size) - 1, size); }
                    finally { Destroy(tex); }
                }
            }
            else
            {
                // A single cross image: 4 columns x 3 rows of squares (counted from the top).
                Texture2D tex = LoadPng(Path.Combine(entry.Directory, prefix + "cubemap.png"));
                try
                {
                    CopyFace(tex, cube, CubemapFace.PositiveY, 1, 0, size);
                    CopyFace(tex, cube, CubemapFace.NegativeX, 0, 1, size);
                    CopyFace(tex, cube, CubemapFace.PositiveZ, 1, 1, size);
                    CopyFace(tex, cube, CubemapFace.PositiveX, 2, 1, size);
                    CopyFace(tex, cube, CubemapFace.NegativeZ, 3, 1, size);
                    CopyFace(tex, cube, CubemapFace.NegativeY, 1, 2, size);
                }
                finally { Destroy(tex); }
            }
        }

        private static Texture2D LoadPng(string path)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("missing " + path);
            Texture2D tex = new Texture2D(2, 2, TextureFormat.ARGB32, false);
            if (!tex.LoadImage(File.ReadAllBytes(path)))
            {
                Destroy(tex);
                throw new InvalidDataException("unreadable image: " + path);
            }
            return tex;
        }

        // Copies the (column, row) square of the image, row counted from the top, into the given face.
        // Cubemap faces have y pointing down, Texture2D up: so the rows are flipped.
        private static void CopyFace(Texture2D tex, Cubemap cube, CubemapFace face, int column, int row, int size)
        {
            int rowsInImage = Mathf.Max(1, tex.height / size);
            int x0 = column * size;
            int y0 = (rowsInImage - 1 - row) * size;
            if (x0 + size > tex.width || y0 < 0 || y0 + size > tex.height)
                throw new InvalidDataException("image " + tex.width + "x" + tex.height + " too small for faces of " + size);

            // In-place flip: a single array per face (Mono's heap does not compact).
            Color[] block = tex.GetPixels(x0, y0, size, size);
            Color[] line = new Color[size];
            for (int top = 0, bottom = size - 1; top < bottom; top++, bottom--)
            {
                Array.Copy(block, top * size, line, 0, size);
                Array.Copy(block, bottom * size, block, top * size, size);
                Array.Copy(line, 0, block, bottom * size, size);
            }
            cube.SetPixels(block, face);
        }
    }
}
