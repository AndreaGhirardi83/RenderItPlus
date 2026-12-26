// SMAA 1x for Render It! Plus (anti-aliasing technique 4 "SMAA").
//
// An image effect (OnRenderImage) on the city camera, added AFTER PostProcessingBehaviour (see ModManager.Start),
// so it is the last effect of the chain, after tonemapping and colour grading.
// Three passes: colour edge detection (predication from the depth) -> blend weights
// (original SMAA, "Ultra" settings as sliders) -> neighbourhood blending. Purely spatial: no jitter, no history,
// so nothing can shimmer or ghost because of it.
// The component is enabled only while SMAA is the selected technique (a disabled OnRenderImage costs nothing).
// Settings are pushed by ModManager.UpdateAntialiasing (Configure) when the profile changes, not read every frame.
// Lookup textures: AreaTex (160x560, RG) and SearchTex (64x16, R) of the original SMAA (MIT), embedded in the DLL.
using System.IO;
using System.Reflection;
using UnityEngine;

namespace RenderIt.Extras
{
    public class SMAAEffect : MonoBehaviour
    {
        public const int Technique = 4;   // index in ModInvariables.AntialiasingTechnique

        const int PassEdge = 0, PassWeights = 1, PassBlend = 2;

        /// <summary>False if the shader or the lookup textures could not be loaded: ModManager then uses the game's AA.</summary>
        public bool Ready { get { return mat != null; } }

        Material mat;
        Texture2D areaTex, searchTex;
        bool loggedFormat;
        float searchSteps;
        RenderTextureFormat edgesFormat = RenderTextureFormat.ARGB32;   // two channels used

        int idMetrics, idVerticalSteps, idParams, idPredication, idEdges, idBlend, idArea, idSearch;

        // Runs inside AddComponent, so Ready is known before UpdateAntialiasing picks the technique.
        void Awake()
        {
            idMetrics = Shader.PropertyToID("_SMAA_RTMetrics");
            idVerticalSteps = Shader.PropertyToID("_SMAA_VerticalSteps");
            idParams = Shader.PropertyToID("_SMAA_Params");
            idPredication = Shader.PropertyToID("_SMAA_Predication");
            idEdges = Shader.PropertyToID("_SMAA_EdgesTex");
            idBlend = Shader.PropertyToID("_SMAA_BlendTex");
            idArea = Shader.PropertyToID("_SMAA_AreaTex");
            idSearch = Shader.PropertyToID("_SMAA_SearchTex");

            Shader shader = RenderItPlusBundle.LoadShader("Assets/RenderItPlus/SMAA/SMAA.shader");
            areaTex = LoadLut("RenderIt.SMAA.AreaTex.bytes", 160, 560, 2, FilterMode.Bilinear);
            searchTex = LoadLut("RenderIt.SMAA.SearchTex.bytes", 64, 16, 1, FilterMode.Point);
            if (shader == null || areaTex == null || searchTex == null)
            {
                Debug.LogError("[Render It! Plus] SMAA unavailable (shader or lookup textures missing): the game's anti-aliasing is used instead");
                return;
            }
            if (SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RG16)) edgesFormat = RenderTextureFormat.RG16;
            mat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            mat.SetTexture(idArea, areaTex);
            mat.SetTexture(idSearch, searchTex);
            Camera cam = GetComponent<Camera>();
            if (cam != null) cam.depthTextureMode |= DepthTextureMode.Depth;   // depth edges / predication (free in deferred)
        }

        void OnEnable()
        {
            if (!Ready) enabled = false;
        }

        // Called when the profile changes: normalises the preset, then sends the settings to the material.
        public void Configure(Profile p)
        {
            if (p == null) return;
            ApplyPreset(p, p.SMAAPreset);
            if (mat == null) return;
            searchSteps = Mathf.Round(Mathf.Clamp(p.SMAASearchSteps, 4f, MaxSearchSteps));
            mat.SetVector(idParams, new Vector4(
                Mathf.Clamp(p.SMAAThreshold, ThresholdMin, ThresholdMax),
                searchSteps,
                Mathf.Round(Mathf.Clamp(p.SMAADiagonalSteps, 1f, 20f)),   // 20 = limit of the area texture; >= 1 (loop always entered)
                Mathf.Clamp(p.SMAACornerRounding, 0f, 100f)));
            mat.SetVector(idPredication, new Vector4(   // predication off = scale 1, strength 0 (same edge pass)
                Mathf.Clamp(p.SMAADepthThreshold, DepthThresholdMin, DepthThresholdMax),   // lower would flag whole rows near the horizon
                p.SMAAPredication ? Mathf.Clamp(p.SMAAPredicationScale, 1f, 5f) : 1f,
                p.SMAAPredication ? Mathf.Clamp01(p.SMAAPredicationStrength) : 0f,
                0f));
        }

        const float MaxSearchSteps = 112f;   // the area texture goes no further

        // Slider ranges, shared with the panel
        public const float ThresholdMin = 0.02f, ThresholdMax = 0.2f, DepthThresholdMin = 0.03f, DepthThresholdMax = 0.5f;

        public static readonly string[] PresetNames = { "Sharp", "Balanced", "Smooth", "Custom" };
        public const int PresetCustom = 3;

        // Presets write their values into the profile (the sliders then show them); moving any SMAA control switches
        // the profile to Custom. All presets: colour edges, depth predication, "Ultra" searches (cheap at 4K).
        // With predication the threshold is multiplied by Predication Scale (2) away from depth edges, and by
        // 2 x (1 - 0.4 x edge) on them: the slider values are half of the thresholds really used off depth edges.
        //  Sharp    = fewest edges (0.15 off depth edges): only strong edges, textures almost untouched
        //  Balanced = in between (0.1 off depth edges, 0.06 on them)
        //  Smooth   = most edges (0.07 off depth edges): smoothest, softens some texture detail
        public static void ApplyPreset(Profile p, int preset)
        {
            if (p == null) return;
            if (preset < 0 || preset > PresetCustom) p.SMAAPreset = PresetCustom;   // unknown value: keep the sliders as they are
            if (preset < 0 || preset >= PresetCustom) return;
            p.SMAAPreset = preset;
            p.SMAAPredication = true;
            p.SMAASearchSteps = 32f;
            p.SMAADiagonalSteps = 16f;
            p.SMAACornerRounding = 25f;
            p.SMAADepthThreshold = 0.1f;
            p.SMAAPredicationStrength = 0.4f;
            p.SMAAPredicationScale = 2f;
            p.SMAAThreshold = preset == 0 ? 0.075f : preset == 1 ? 0.05f : 0.035f;
        }

        // Raw 8-bit data, rows in the order of the original arrays (row 0 = v 0, as the shader code expects).
        static Texture2D LoadLut(string resource, int w, int h, int channels, FilterMode filter)
        {
            byte[] data;
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
            {
                if (s == null) { Debug.LogError("[Render It! Plus] SMAA: missing embedded resource " + resource); return null; }
                data = new byte[s.Length];
                int read = 0;
                while (read < data.Length)
                {
                    int n = s.Read(data, read, data.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
            }
            if (data.Length != w * h * channels) { Debug.LogError("[Render It! Plus] SMAA: wrong size for " + resource); return null; }

            var px = new Color32[w * h];
            for (int i = 0; i < px.Length; i++)
            {
                byte r = data[i * channels];
                byte g = channels > 1 ? data[i * channels + 1] : (byte)0;
                px[i] = new Color32(r, g, 0, 255);
            }
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false, true)   // linear: values are data, not colours
            {
                name = "RenderItPlus_" + resource,
                filterMode = filter,
                wrapMode = TextureWrapMode.Clamp,
                anisoLevel = 0,
                hideFlags = HideFlags.HideAndDontSave
            };
            tex.SetPixels32(px);
            tex.Apply(false, true);   // no mipmaps, no CPU copy kept
            return tex;
        }

        void OnRenderImage(RenderTexture src, RenderTexture dst)
        {
            if (mat == null)
            {
                Graphics.Blit(src, dst);
                return;
            }

            int w = src.width, h = src.height;
            if (!loggedFormat)
            {
                loggedFormat = true;
                Debug.Log("[Render It! Plus] SMAA: " + w + "x" + h + ", source " + src.format + (src.sRGB ? " sRGB" : "") +
                          ", colour space " + QualitySettings.activeColorSpace);
            }
            mat.SetVector(idMetrics, new Vector4(1f / w, 1f / h, w, h));
            // With dynamic resolution's extra rows a vertical edge is searched as far as a horizontal one
            mat.SetFloat(idVerticalSteps, Mathf.Min(searchSteps * CameraUtils.RowsPerColumn, MaxSearchSteps));

            src.filterMode = FilterMode.Bilinear;   // the final blend mixes neighbours with bilinear reads
            RenderTexture edges = RenderTexture.GetTemporary(w, h, 0, edgesFormat, RenderTextureReadWrite.Linear);
            RenderTexture blend = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            edges.filterMode = FilterMode.Bilinear;   // the searches read two edges at once with bilinear filtering
            blend.filterMode = FilterMode.Bilinear;

            // 1. Edges (pixels without edges are discarded: the target is cleared first)
            Graphics.SetRenderTarget(edges);
            GL.Clear(false, true, Color.clear);
            Graphics.Blit(src, edges, mat, PassEdge);

            // 2. Blend weights (every pixel is written: 0 where there is no edge)
            mat.SetTexture(idEdges, edges);
            Graphics.Blit(src, blend, mat, PassWeights);

            // 3. Neighbourhood blending
            mat.SetTexture(idBlend, blend);
            Graphics.Blit(src, dst, mat, PassBlend);

            RenderTexture.ReleaseTemporary(edges);
            RenderTexture.ReleaseTemporary(blend);
        }

        void OnDestroy()
        {
            if (mat != null) Destroy(mat);
            if (areaTex != null) Destroy(areaTex);
            if (searchTex != null) Destroy(searchTex);
        }
    }
}
