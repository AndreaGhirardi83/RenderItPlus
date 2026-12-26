// AgX tonemapper and dithering for Render It! Plus. Written from scratch, MIT.
//
// AgX: PostProcessing v1 bakes colour grading and its tonemapper into a small log LUT (ColorGradingComponent
// .GenerateLut), only when the grading settings change. Render It! Plus serves its own copy of the LUT generator
// (PPv1/LutGenAgX.shader: the original plus a TONEMAPPING_AGX branch before the 0-1 curves). With AgX chosen,
// PostProcessing's tonemapper is None and a Harmony postfix on GenerateLut bakes the LUT again with the AgX
// keyword, using the uniforms PostProcessing has just set: no per-frame cost.
//
// Dithering: PostProcessing v1 has blue-noise dithering in its uber shader, but loads 64 noise textures with
// Resources.Load, which finds nothing in Cities: Skylines (and would throw every frame). A Harmony prefix on
// DitheringComponent.LoadNoiseTextures gives it 64 textures generated here (R2 low-discrepancy pattern, each
// shifted by the golden ratio). Everything is looked up by name: if this PostProcessing.dll has no dithering,
// the option is simply unavailable.
//
// Uber shader: the one in Render It!'s own bundle was built for gamma colour space, so in this linear game it graded
// scene^2.2 and crushed the darks to black. PPv1/UberLinear.shader is served in its place.
using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.PostProcessing;

namespace RenderIt.Extras
{
    public static class AgXTonemapper
    {
        public const string LutGeneratorName = "Hidden/Post FX/Lut Generator";
        public const string LutGeneratorAsset = "Assets/RenderItPlus/PPv1/LutGenAgX.shader";

        public const string UberName = "Hidden/Post FX/Uber Shader";
        public const string UberAsset = "Assets/RenderItPlus/PPv1/UberLinear.shader";

        // Set by ModManager from the active profile: 0 = off, 1 = AgX.
        public static int Mode;

        static bool _patched;
        static bool _shaderLookedUp;
        static Shader _lutShader;
        static bool _warnedFormat;
        static int _idParams = -1, _idParams2 = -1;

        // Our copy of a PostProcessing shader, served through the MaterialFactory patch (called once per material);
        // null = not one of ours, or our bundle is missing: the original is used.
        public static Shader Replacement(string shaderName)
        {
            if (shaderName == LutGeneratorName) return LutGeneratorShader();
            if (shaderName == UberName) return RenderItPlusBundle.LoadShader(UberAsset);
            return null;
        }

        // Our copy of PostProcessing's LUT generator.
        public static Shader LutGeneratorShader()
        {
            // Looked up once; again only if the shader found earlier was destroyed (the bundle is then reloaded).
            // A missing shader is not searched (and logged as an error) again at every call.
            if (!_shaderLookedUp || (!ReferenceEquals(_lutShader, null) && _lutShader == null))
            {
                _shaderLookedUp = true;
                _lutShader = RenderItPlusBundle.LoadShader(LutGeneratorAsset);
            }
            return _lutShader;
        }

        // AgX works only if the patch is in and our LUT generator loaded; otherwise the vanilla tonemapper stays on.
        public static bool Available
        {
            get { return _patched && LutGeneratorShader() != null; }
        }

        // Postfix of ColorGradingComponent.GenerateLut: the LUT generator material already holds every grading
        // uniform of this bake; the LUT is baked again with the AgX branch.
        static void Rebake(ColorGradingComponent component)
        {
            RenderTexture lut = component.model != null ? component.model.bakedLut : null;
            if (Mode == 0 || lut == null || component.context == null || component.context.materialFactory == null) return;
            if (lut.format != RenderTextureFormat.ARGBHalf && lut.format != RenderTextureFormat.ARGBFloat)
            {
                if (!_warnedFormat) { Debug.LogWarning("[Render It! Plus] AgX: the colour grading LUT is " + lut.format + ", not HDR: AgX skipped"); _warnedFormat = true; }
                return;
            }
            Material mat = component.context.materialFactory.Get(LutGeneratorName);
            if (mat == null || mat.shader != _lutShader) return;   // original generator: no AgX branch

            if (_idParams < 0) _idParams = Shader.PropertyToID("_RIPAGX_Params");
            ModConfig c = ModConfig.Instance;
            mat.SetVector(_idParams, new Vector4(Mathf.Clamp(c.AgXShadowLift, 0f, 25f) * 0.01f * 0.18f, Mathf.Clamp(c.AgXSaturation, 0f, 2f), Mathf.Clamp(c.AgXExposure, -4f, 4f),
                3.5f - 2f * Mathf.Clamp01(c.AgXToeSoftness)));   // toe power 3.5 (as designed) .. 1.5
            if (_idParams2 < 0) _idParams2 = Shader.PropertyToID("_RIPAGX_Params2");
            mat.SetVector(_idParams2, new Vector4(Mathf.Clamp01(c.AgXShadowSaturation), 0f, 0f, 0f));
            mat.EnableKeyword("TONEMAPPING_AGX");
            RenderTexture previous = RenderTexture.active;
            Graphics.Blit(null, lut, mat, 0);
            RenderTexture.active = previous;
            mat.DisableKeyword("TONEMAPPING_AGX");
        }

        // ---------------- Dithering ----------------

        static Texture2D[] _noise;
        static FieldInfo _ditheringField;
        static bool _ditheringLookedUp;
        static bool _ditheringPatched;   // our noise textures are served: without them PostProcessing's dithering throws every frame

        // The profile's "dithering" model, if this PostProcessing.dll has one.
        public static bool SetDithering(PostProcessingProfile profile, bool enabled)
        {
            if (profile == null) return false;
            if (!_ditheringLookedUp)
            {
                _ditheringLookedUp = true;
                _ditheringField = typeof(PostProcessingProfile).GetField("dithering", BindingFlags.Instance | BindingFlags.Public);
                if (_ditheringField == null) Debug.Log("[Render It! Plus] This PostProcessing.dll has no dithering: option unavailable");
            }
            if (_ditheringField == null) return false;
            PostProcessingModel model = _ditheringField.GetValue(profile) as PostProcessingModel;
            if (model == null) return false;
            model.enabled = enabled && _ditheringPatched;
            return _ditheringPatched;
        }

        internal static Texture2D[] NoiseTextures()
        {
            if (_noise != null && _noise[0] != null) return _noise;
            const int count = 64, size = 64;
            // R2-like lattice (0.7549, 0.5698) rounded to odd multiples of 1/64, so the tile repeats without seams.
            // PostProcessing shifts it randomly every frame.
            const float a1 = 49f / 64f, a2 = 37f / 64f, golden = 0.6180339887f;
            _noise = new Texture2D[count];
            Color32[] px = new Color32[size * size];
            for (int i = 0; i < count; i++)
            {
                for (int y = 0; y < size; y++)
                    for (int x = 0; x < size; x++)
                    {
                        float v = a1 * x + a2 * y + golden * i;
                        v -= Mathf.Floor(v);
                        px[y * size + x] = new Color32(0, 0, 0, (byte)Mathf.Clamp(Mathf.RoundToInt(v * 255f), 0, 255));
                    }
                Texture2D t = new Texture2D(size, size, TextureFormat.Alpha8, false, true)
                {
                    name = "RenderItPlus dither " + i,
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Repeat,
                    hideFlags = HideFlags.HideAndDontSave
                };
                t.SetPixels32(px);
                t.Apply(false, true);
                _noise[i] = t;
            }
            return _noise;
        }

        // ---------------- Harmony (patched by hand: a missing method must not stop the other patches) ----------------

        public static void Patch(Harmony harmony)
        {
            try
            {
                MethodInfo gen = AccessTools.Method(typeof(ColorGradingComponent), "GenerateLut");
                if (gen != null)
                {
                    harmony.Patch(gen, postfix: new HarmonyMethod(typeof(AgXTonemapper), nameof(GenerateLutPostfix)));
                    _patched = true;
                }
                else Debug.Log("[Render It! Plus] ColorGradingComponent.GenerateLut not found: AgX unavailable");
            }
            catch (Exception e) { Debug.Log("[Render It! Plus] AgX patch -> Exception: " + e.Message); }

            try
            {
                Type dither = AccessTools.TypeByName("UnityEngine.PostProcessing.DitheringComponent");
                MethodInfo load = dither != null ? AccessTools.Method(dither, "LoadNoiseTextures") : null;
                if (load != null && AccessTools.Field(dither, "noiseTextures") != null)
                {
                    harmony.Patch(load, prefix: new HarmonyMethod(typeof(AgXTonemapper), nameof(LoadNoiseTexturesPrefix)));
                    _ditheringPatched = true;
                }
            }
            catch (Exception e) { Debug.Log("[Render It! Plus] Dithering patch -> Exception: " + e.Message); }
        }

        static void GenerateLutPostfix(ColorGradingComponent __instance)
        {
            try
            {
                if (Mode != 0 && __instance != null && RenderIt.Loading.InGame) Rebake(__instance);   // editors: untouched
            }
            catch (Exception e) { Debug.Log("[Render It! Plus] AgX -> Exception: " + e.Message); }
        }

        static bool LoadNoiseTexturesPrefix(object __instance)
        {
            try
            {
                FieldInfo f = AccessTools.Field(__instance.GetType(), "noiseTextures");
                if (f == null) return true;
                f.SetValue(__instance, NoiseTextures());
                return false;
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] Dithering -> Exception: " + e.Message);
                return true;
            }
        }
    }
}
