// Our own sun shadow collector for Render It! Plus (SunShadows.shader, based on Unity's MIT built-in shader).
//
// When enabled, Unity's "Hidden/Internal-ScreenSpaceShadows" is replaced through GraphicsSettings (the same mechanism
// Unity offers for custom deferred shaders). With every option off it gives the same picture as Unity's shader.
// Options (all off by default): cascade blending, soft sun shadows (PCSS) and contact shadows computed in the same
// pass (ContactShadows then detaches its own pass).
// Rules followed:
//  - GraphicsSettings is changed only when the state changes, in LateUpdate (never per frame);
//  - if another mod already replaced the collector, nothing is touched (logged once);
//  - disabling, the master switch, leaving the city or destroying the component give the previous shader back;
//  - per frame only global vectors are set, no allocations; the camera-dependent parts are on only while the city
//    camera renders (OnPreCull .. OnPostRender), other cameras get Unity's filter (+ cascade blending).
using UnityEngine;
using UnityEngine.Rendering;

namespace RenderIt.Extras
{
    public class SunShadows : MonoBehaviour
    {
        // tan(angular radius of the real sun, 0.2666 degrees)
        const float SunTanRadius = 0.004653f;

        // Per quality (index 1-3): blocker search taps, filter taps, largest penumbra (shadow-map texels).
        // Taps grow with the area of the widest penumbra (about 0.13 taps per texel^2), so High is not grainier.
        static readonly float[] BlockerTaps = { 0f, 8f, 12f, 16f };
        static readonly float[] FilterTaps = { 0f, 16f, 24f, 40f };
        static readonly float[] MaxTexels = { 0f, 6f, 8f, 10f };
        const string OurShaderName = "Hidden/RenderItPlus/SunShadows";

        public static readonly string[] QualityNames = { "Off", "Low", "Medium", "High" };

        // True while our collector is in use: ContactShadows then lets the collector draw them.
        public static bool CollectorActive { get; private set; }

        Camera cam;
        Shader shader;
        bool applied;
        bool warnedOther;
        bool warnedApi;
        Shader previousCustom;
        BuiltinShaderMode previousMode = BuiltinShaderMode.UseBuiltin;
        Vector4 misc;
        int idMisc, idSoft, idCamPos;

        void Awake()
        {
            cam = GetComponent<Camera>();
            idMisc = Shader.PropertyToID("_RIPSS_Misc");
            idSoft = Shader.PropertyToID("_RIPSS_Soft");
            idCamPos = Shader.PropertyToID("_RIPSS_CamPos");
        }

        void Start()
        {
            shader = RenderItPlusBundle.LoadShader("Assets/RenderItPlus/SunShadows.shader");
            if (shader == null || !shader.isSupported || cam == null)
            {
                Debug.LogWarning("[Render It! Plus] Sun shadow pass not available (shader missing or not supported): Unity's is kept.");
                enabled = false;
                return;
            }
            Shader.SetGlobalVector(idMisc, Vector4.zero);
            Shader.SetGlobalVector(idSoft, Vector4.zero);
        }

        void LateUpdate()
        {
            ModConfig c = ModConfig.Instance;
            bool want = c.SunShadowsEnabled && !MasterSwitch.Off;
            if (want && SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11)
            {
                if (!warnedApi) Debug.LogWarning("[Render It! Plus] Sun shadow pass needs Direct3D 11: Unity's is kept.");
                warnedApi = true;
                want = false;
            }
            // Another mod (e.g. Light and Shade) replaced the pass after us: step aside, so contact shadows go back
            // to their own pass instead of disappearing. Two property reads per frame, no allocations.
            if (applied && (GraphicsSettings.GetShaderMode(BuiltinShaderType.ScreenSpaceShadows) != BuiltinShaderMode.UseCustom ||
                            GraphicsSettings.GetCustomShader(BuiltinShaderType.ScreenSpaceShadows) != shader))
            {
                Debug.LogWarning("[Render It! Plus] Another mod replaced the sun shadow pass: Render It! Plus stops using its own.");
                warnedOther = true;
                applied = false;
                CollectorActive = false;
                Shader.SetGlobalVector(idMisc, Vector4.zero);
                Shader.SetGlobalVector(idSoft, Vector4.zero);
            }
            if (want && !applied && !warnedOther) Apply();
            else if (!want && applied) Restore();
            if (!want) warnedOther = false;   // switching the option off and on tries again
            CollectorActive = applied;
            if (!applied) return;

            int q = Mathf.Clamp(c.SunShadowsSoftQuality, 0, 3);
            misc = new Vector4(c.SunShadowsCascadeBlend ? Mathf.Clamp(c.SunShadowsBlendWidth, 0.02f, 0.5f) : 0f,
                               Mathf.Max(QualitySettings.shadowCascades, 1), 0f, 0f);
            Shader.SetGlobalVector(idMisc, misc);
            Shader.SetGlobalVector(idSoft, new Vector4(SunTanRadius * Mathf.Clamp(c.SunShadowsPenumbraScale, 0.1f, 8f)   /* <= 8: see the quick test in the shader */,
                                                       MaxTexels[q], BlockerTaps[q], FilterTaps[q]));
        }

        void Apply()
        {
            BuiltinShaderMode mode = GraphicsSettings.GetShaderMode(BuiltinShaderType.ScreenSpaceShadows);
            Shader current = GraphicsSettings.GetCustomShader(BuiltinShaderType.ScreenSpaceShadows);
            // A null custom shader or a leftover copy of ours (earlier load) counts as Unity's own.
            if (current == null || current == shader || current.name == OurShaderName)
            {
                current = null;
                if (mode == BuiltinShaderMode.UseCustom) mode = BuiltinShaderMode.UseBuiltin;
            }
            if (mode == BuiltinShaderMode.UseCustom)
            {
                Debug.LogWarning("[Render It! Plus] Another mod already replaced the sun shadow pass (" + current.name +
                                 "): Render It! Plus leaves it alone.");
                warnedOther = true;
                return;
            }
            previousCustom = current;
            previousMode = mode;
            GraphicsSettings.SetCustomShader(BuiltinShaderType.ScreenSpaceShadows, shader);
            GraphicsSettings.SetShaderMode(BuiltinShaderType.ScreenSpaceShadows, BuiltinShaderMode.UseCustom);
            applied = true;
            Debug.Log("[Render It! Plus] Sun shadow pass: Render It! Plus collector in use (cascades: " + QualitySettings.shadowCascades +
                      ", projection: " + QualitySettings.shadowProjection + ").");
        }

        void Restore()
        {
            if (!applied) return;
            // Only if it is still ours: another mod that replaced it afterwards keeps its own.
            if (GraphicsSettings.GetCustomShader(BuiltinShaderType.ScreenSpaceShadows) == shader)
            {
                GraphicsSettings.SetShaderMode(BuiltinShaderType.ScreenSpaceShadows, previousMode);
                GraphicsSettings.SetCustomShader(BuiltinShaderType.ScreenSpaceShadows, previousCustom);
            }
            applied = false;
            CollectorActive = false;
            Shader.SetGlobalVector(idMisc, Vector4.zero);
            Shader.SetGlobalVector(idSoft, Vector4.zero);
            Debug.Log("[Render It! Plus] Sun shadow pass: Unity's collector restored.");
        }

        // Camera-dependent parts (soft shadows, contact shadows inside) only while the city camera renders.
        void OnPreCull()
        {
            if (!applied) return;
            ContactShadows.SetCameraGlobals(cam, ModConfig.Instance.ContactShadowsFlipY);
            Vector3 cp = cam.transform.position;
            Shader.SetGlobalVector(idCamPos, new Vector4(cp.x, cp.y, cp.z, 0f));
            Vector4 m = misc;
            m.w = 1f;
            Shader.SetGlobalVector(idMisc, m);
        }

        void OnPostRender()
        {
            if (!applied) return;
            Shader.SetGlobalVector(idMisc, misc);   // w = 0
        }

        void OnDisable()
        {
            Restore();
        }

        void OnDestroy()
        {
            Restore();
        }
    }
}
