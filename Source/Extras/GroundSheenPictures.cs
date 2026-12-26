// The pictures of worn asphalt, for GroundSheen.cs: a tile of plain asphalt and a lane with its wheel tracks (RoadPictures\README.txt
// says what they mean). The mod brings its own; those that the player has painted, in his own folder, come first.
//
// The wheel tracks of the mod's lane.png follow the ratios measured on city asphalt 6 to 8 years old (Sustainability 15, 16784,
// 2023): up to 1.32 times the middle of the lane. The rest of both pictures is invented.
using System;
using System.IO;
using System.Reflection;
using ColossalFramework.IO;
using ColossalFramework.Plugins;
using UnityEngine;

namespace RenderIt.Extras
{
    public class GroundSheenPictures
    {
        const string AsphaltFile = "asphalt.png", LaneFile = "lane.png", ModFolder = "RoadPictures";
        const byte Mean = 128;   // the grey of the mean road
        const int Largest = 4096;   // points: the memory taken to read a larger one would not come back

        static int wanted;       // goes up when the pictures must be read again
        int read = -1;
        Texture2D asphalt, lane;

        /// <summary>In the alpha: half the wear.</summary>
        public Texture2D Asphalt { get { return asphalt; } }
        public Texture2D Lane { get { return lane; } }

        /// <summary>The player's own pictures; may not exist.</summary>
        static string OwnFolder
        {
            get { return Path.Combine(DataLocation.localApplicationData, "RenderItPlus-RoadPictures"); }
        }

        public static void Reload()
        {
            wanted++;
        }

        /// <summary>Makes the player's folder, with copies of the mod's pictures where he has none; null = not possible.</summary>
        public static string PrepareOwnFolder()
        {
            try
            {
                string own = OwnFolder, mod = Shipped();
                Directory.CreateDirectory(own);
                if (mod != null)
                    foreach (string file in Directory.GetFiles(mod))
                    {
                        string copy = Path.Combine(own, Path.GetFileName(file));
                        if (!File.Exists(copy)) File.Copy(file, copy);
                    }
                return own;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Render It! Plus] Road pictures: " + e.Message);
                return null;
            }
        }

        /// <summary>Reads the pictures the first time and after a Reload. (On the main thread: some hundredths of a second.)</summary>
        public void Update()
        {
            if (read == wanted) return;
            Release();
            read = wanted;
            asphalt = Load(AsphaltFile);
            lane = Load(LaneFile);
        }

        public void Release()
        {
            if (asphalt != null) UnityEngine.Object.Destroy(asphalt);
            if (lane != null) UnityEngine.Object.Destroy(lane);
            asphalt = lane = null;
            read = -1;
        }

        static string Shipped()
        {
            PluginManager.PluginInfo info = PluginManager.instance.FindPluginInfo(Assembly.GetExecutingAssembly());
            string dir = info != null ? Path.Combine(info.modPath, ModFolder) : null;
            return dir != null && Directory.Exists(dir) ? dir : null;
        }

        // The player's file, else the mod's, else an even grey.
        static Texture2D Load(string name)
        {
            Texture2D picture = Read(Path.Combine(OwnFolder, name));
            string mod = picture == null ? Shipped() : null;
            if (mod != null) picture = Read(Path.Combine(mod, name));
            if (picture != null) return picture;
            Debug.LogWarning("[Render It! Plus] Road pictures: no " + name + ", the sheen is even there");
            return Grey(2, 2, new[] { new Color32(0, 0, 0, Mean), new Color32(0, 0, 0, Mean), new Color32(0, 0, 0, Mean), new Color32(0, 0, 0, Mean) });
        }

        static Texture2D Read(string path)
        {
            if (!File.Exists(path)) return null;
            Texture2D file = null;
            try
            {
                file = new Texture2D(2, 2, TextureFormat.ARGB32, false, true);
                if (!file.LoadImage(File.ReadAllBytes(path))) throw new IOException("not a PNG or JPG picture");
                if (file.width > Largest || file.height > Largest) throw new IOException("larger than " + Largest + " x " + Largest + " points");
                Color32[] pixels = file.GetPixels32();
                for (int i = 0; i < pixels.Length; i++) pixels[i].a = (byte)((pixels[i].r + pixels[i].g + pixels[i].b + 1) / 3);
                return Grey(file.width, file.height, pixels);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Render It! Plus] Road pictures: " + path + ": " + e.Message);
                return null;
            }
            finally
            {
                if (file != null) UnityEngine.Object.Destroy(file);
            }
        }

        static Texture2D Grey(int width, int height, Color32[] pixels)
        {
            Texture2D t = new Texture2D(width, height, TextureFormat.Alpha8, true, true)
            {
                name = "RIP_RoadPicture",
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Trilinear,
                wrapMode = TextureWrapMode.Repeat,
                anisoLevel = 8
            };
            t.SetPixels32(pixels);
            t.Apply(true, true);
            return t;
        }
    }
}
