// FXAA Plus for Render It! Plus (anti-aliasing technique 5 "FXAA Plus").
//
// The FXAA of PostProcessing v1 (FXAA 3.11, quality preset 39) as our own image effect, with a true luma (all three
// channels) and a sub-pixel blur that changes with the distance: crisp near the camera, soft far away (FXAAPlus.shader).
// Two menus, no sliders: Quality (edge thresholds, the same five levels as the FXAA of PostProcessing v1) and
// Sharpness (sub-pixel blur near and far). Added AFTER PostProcessingBehaviour (see ModManager.Start), so it is the
// last image effect, after tonemapping and colour grading. Enabled only while it is the selected technique; settings
// are pushed by ModManager.UpdateAntialiasing (Configure) when the profile changes.
using UnityEngine;

namespace RenderIt.Extras
{
    public class FXAAPlusEffect : MonoBehaviour
    {
        public const int Technique = 5;   // index in ModInvariables.AntialiasingTechnique

        // Sharpness: sub-pixel blur near the camera and far away (PPv1: 0.25 "Performance", 0.75 "Default",
        // 1.0 "Quality" and "Extreme Quality"). Uniform = 1.0 everywhere, like the FXAA of PostProcessing v1.
        public static readonly string[] PresetNames = { "Sharp", "Balanced", "Soft", "Uniform (like FXAA)" };
        static readonly float[] SubpixNear = { 0.25f, 0.3f, 0.6f, 1.0f };
        static readonly float[] SubpixFar = { 0.75f, 1.0f, 1.0f, 1.0f };

        // Quality: edge threshold and edge threshold min of the PPv1 FXAA presets (Extreme Performance ... Extreme Quality).
        public static readonly string[] QualityNames = { "Extreme Performance", "Performance", "Default", "Quality", "Extreme Quality" };
        static readonly float[] EdgeThreshold = { 0.333f, 0.25f, 0.166f, 0.125f, 0.063f };
        static readonly float[] EdgeThresholdMin = { 0.0833f, 0.0833f, 0.0833f, 0.0625f, 0.0312f };

        // Near sub-pixel up to NearDistance, far sub-pixel from FarDistance, blended in between (log of the distance).
        // Metres from the camera at 2160 p and a 45 degree field of view; scaled so that the same pixel footprint
        // (how many centimetres one pixel covers) gives the same settings at other resolutions and fields of view.
        const float NearDistance = 150f, FarDistance = 1500f;
        static readonly float Tan45Half = Mathf.Tan(22.5f * Mathf.Deg2Rad);

        /// <summary>False if the shader could not be loaded: ModManager then uses the game's AA.</summary>
        public bool Ready { get { return mat != null; } }

        Camera cam;
        Material mat;
        int idParams, idRange;
        int lastHeight = -1, lastRows;
        float lastFov = -1f;

        // Runs inside AddComponent, so Ready is known before UpdateAntialiasing picks the technique.
        void Awake()
        {
            idParams = Shader.PropertyToID("_FXAAPlus_Params");
            idRange = Shader.PropertyToID("_FXAAPlus_Range");
            Shader shader = RenderItPlusBundle.LoadShader("Assets/RenderItPlus/FXAAPlus/FXAAPlus.shader");
            if (shader == null)
            {
                Debug.LogError("[Render It! Plus] FXAA Plus unavailable (shader missing): the game's anti-aliasing is used instead");
                return;
            }
            mat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            cam = GetComponent<Camera>();
            if (cam != null) cam.depthTextureMode |= DepthTextureMode.Depth;   // distance (free in deferred)
        }

        void OnEnable()
        {
            if (!Ready) enabled = false;
        }

        // Called when the profile changes.
        public void Configure(Profile p)
        {
            if (mat == null || p == null) return;
            int preset = Mathf.Clamp(p.FXAAPlusPreset, 0, PresetNames.Length - 1);
            int quality = Mathf.Clamp(p.FXAAPlusQuality, 0, QualityNames.Length - 1);
            mat.SetVector(idParams, new Vector4(SubpixNear[preset], SubpixFar[preset], EdgeThreshold[quality], EdgeThresholdMin[quality]));
        }

        void OnRenderImage(RenderTexture src, RenderTexture dst)
        {
            if (mat == null)
            {
                Graphics.Blit(src, dst);
                return;
            }
            float fov = cam != null ? cam.fieldOfView : 45f;
            int rows = CameraUtils.RowsPerColumn;
            int height = src.height / rows;
            if (height != lastHeight || rows != lastRows || fov != lastFov)   // the distance range follows the pixel footprint
            {
                lastHeight = height;
                lastRows = rows;
                lastFov = fov;
                float scale = height / 2160f * Tan45Half / Mathf.Tan(Mathf.Clamp(fov, 1f, 170f) * 0.5f * Mathf.Deg2Rad);
                mat.SetVector(idRange, new Vector4(Mathf.Log(NearDistance * scale, 2f), 1f / Mathf.Log(FarDistance / NearDistance, 2f), rows, 0f));
            }
            src.filterMode = FilterMode.Bilinear;   // FXAA reads between pixels
            Graphics.Blit(src, dst, mat, 0);
        }

        void OnDestroy()
        {
            if (mat != null) Destroy(mat);
        }
    }
}
