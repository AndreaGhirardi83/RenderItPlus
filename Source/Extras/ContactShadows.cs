// Contact shadows for Render It! Plus. Written from scratch.
//
// A CommandBuffer attached to the sun at LightEvent.AfterScreenspaceMask multiplies the screen-space
// shadow mask with a short depth ray march towards the sun (see ContactShadows.shader).
// Rules:
//  - the CommandBuffer is registered ONCE, in LateUpdate (no per-frame Add/Remove/Clear);
//  - per frame only global variables are set (OnPreCull of the city camera);
//  - outside our camera's render the global strength is 0, so other cameras are unaffected;
//  - no per-frame allocations or searches (the light is searched at most every 2 s if missing).
// When our own sun shadow pass is in use (SunShadows.CollectorActive) the same algorithm runs inside it
// (ContactShadowsCore.cginc), and nothing is attached to the sun.
// The game normals (tree mask) are bound by a second buffer, on the city camera at BeforeLighting. Not on the sun: its
// buffers run for every camera that draws its shadows, also in a path without those normals, and Unity then logs an error
// ("built-in render texture type 7 not found").
using UnityEngine;
using UnityEngine.Rendering;

namespace RenderIt.Extras
{
    public class ContactShadows : MonoBehaviour
    {
        const int PassApply = 0;
        const int PassDebug = 1;
        const float LightSearchInterval = 2f;
        const float MinSunSin = 0.02f;   // sun below ~1 degree: no contact shadows
        const float MinSunSinKeep = 0.015f;   // below MinSunSin the buffer stays attached (drawing nothing) down to here

        Camera cam;
        Material mat;
        Mesh quad;
        CommandBuffer cb, cbNormals;
        bool normalsAttached;
        Light sun;
        Light attachedLight;
        bool recordedDebug;
        bool recordedInside;
        Light lightForGlobals;   // the attached light, whose direction is used; null = no contact shadows this frame
        float nextLightSearch;

        // Camera globals: static, also set by SunShadows through SetCameraGlobals.
        static readonly int idTexel = Shader.PropertyToID("_RIPCS_Texel");
        static readonly int idProj = Shader.PropertyToID("_RIPCS_Proj");
        static readonly int idProjFwd = Shader.PropertyToID("_RIPCS_ProjFwd");
        static readonly int idCam = Shader.PropertyToID("_RIPCS_Cam");
        int idLight, idRay, idTest, idFade, idTrees, idNormals;

        void Awake()
        {
            cam = GetComponent<Camera>();
            idLight = Shader.PropertyToID("_RIPCS_Light");
            idRay = Shader.PropertyToID("_RIPCS_Ray");
            idTest = Shader.PropertyToID("_RIPCS_Test");
            idFade = Shader.PropertyToID("_RIPCS_Fade");
            idTrees = Shader.PropertyToID("_RIPCS_Trees");
            idNormals = Shader.PropertyToID("_RIPCS_Normals");
        }

        void Start()
        {
            Shader shader = RenderItPlusBundle.LoadShader("Assets/RenderItPlus/ContactShadows.shader");
            if (shader == null || cam == null) { enabled = false; return; }
            mat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            quad = BuildQuad();
            cb = new CommandBuffer { name = "Render It! Plus - contact shadows" };
            // Alpha = specular power, lower on trees. Still alive during the lighting: no copy needed.
            cbNormals = new CommandBuffer { name = "Render It! Plus - contact shadows, normals" };
            cbNormals.SetGlobalTexture(idNormals, BuiltinRenderTextureType.PrepassNormalsSpec);
            DisableGlobally();
        }

        // Camera globals shared with the sun shadow pass (SunShadows): pixel size, projection, flip Y.
        public static void SetCameraGlobals(Camera camera, bool flipY)
        {
            Matrix4x4 p = camera.projectionMatrix;
            int w = camera.pixelWidth, h = camera.pixelHeight;
            Shader.SetGlobalVector(idTexel, new Vector4(1f / w, 1f / h, w, h));
            Shader.SetGlobalVector(idProj, new Vector4(1f / p.m00, 1f / p.m11, p.m02, p.m12));
            Shader.SetGlobalVector(idProjFwd, new Vector4(p.m00, p.m11, p.m02, p.m12));
            Shader.SetGlobalVector(idCam, new Vector4(flipY ? 1f : 0f, 1f / CameraUtils.RowsPerColumn, 0f, 0f));
        }

        public static Mesh BuildQuad()
        {
            var m = new Mesh();
            m.vertices = new[]
            {
                new Vector3(-1f, -1f, 0f), new Vector3(1f, -1f, 0f),
                new Vector3(1f, 1f, 0f), new Vector3(-1f, 1f, 0f)
            };
            m.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            m.bounds = new Bounds(Vector3.zero, Vector3.one * 1e6f);
            m.hideFlags = HideFlags.HideAndDontSave;
            return m;
        }

        // The game's sun first (the same one the sun step uses); if missing, the strongest directional light,
        // searched at most every 2 s.
        void FindSun()
        {
            DayNightProperties dnp = DayNightProperties.instance;
            Light game = dnp != null ? dnp.sunLightSource : null;
            if (game != null && game.isActiveAndEnabled)
            {
                if (game != sun) Debug.Log("[Render It! Plus] Contact shadows on light: " + game.name);
                sun = game;
                return;
            }
            if (sun != null && sun.isActiveAndEnabled) return;
            if (Time.unscaledTime < nextLightSearch) return;
            nextLightSearch = Time.unscaledTime + LightSearchInterval;

            Light best = null;
            foreach (var l in FindObjectsOfType<Light>())
            {
                if (l.type != LightType.Directional || l.shadows == LightShadows.None || !l.isActiveAndEnabled) continue;
                if (best == null || l.intensity > best.intensity) best = l;
            }
            if (best != sun) Debug.Log("[Render It! Plus] Contact shadows on light: " + (best != null ? best.name : "none"));
            sun = best;
        }

        /// <summary>Goes up each time the buffer is attached: it is then the last at its event (for GroundSheen).</summary>
        public static int Attachments { get; private set; }

        // inside = computed by our sun shadow pass: nothing to draw after it.
        // normals = legacy deferred: only there the game's normals buffer exists.
        void EnsureAttached(bool debug, bool inside, bool normals)
        {
            if (normals != normalsAttached)
            {
                if (normals) cam.AddCommandBuffer(CameraEvent.BeforeLighting, cbNormals);
                else cam.RemoveCommandBuffer(CameraEvent.BeforeLighting, cbNormals);
                normalsAttached = normals;
            }
            if (attachedLight == sun && recordedDebug == debug && recordedInside == inside) return;
            DetachSun();
            if (!inside)
            {
                cb.Clear();
                cb.DrawMesh(quad, Matrix4x4.identity, mat, 0, debug ? PassDebug : PassApply);
                sun.AddCommandBuffer(LightEvent.AfterScreenspaceMask, cb);
                Attachments++;
            }
            attachedLight = sun;
            recordedDebug = debug;
            recordedInside = inside;
        }

        void DetachSun()
        {
            if (attachedLight != null && !recordedInside) attachedLight.RemoveCommandBuffer(LightEvent.AfterScreenspaceMask, cb);
            attachedLight = null;
        }

        void Detach()
        {
            DetachSun();
            if (normalsAttached && cam != null) cam.RemoveCommandBuffer(CameraEvent.BeforeLighting, cbNormals);
            normalsAttached = false;
        }

        // Written once when the contact shadows stop, not again every frame while they are off: only OnPreCull below
        // writes these two globals otherwise.
        bool globalsOff;

        void DisableGlobally()
        {
            if (globalsOff) return;
            // w = strength 0 (both shaders return before the ray march), 0 steps.
            Shader.SetGlobalVector(idTest, new Vector4(1f, 0f, 0f, 0f));
            Shader.SetGlobalVector(idRay, new Vector4(0f, 0f, 1f, 0f));
            globalsOff = true;
        }

        void LateUpdate()
        {
            lightForGlobals = null;
            if (cb == null) return;
            ModConfig c = ModConfig.Instance;
            bool contact = c.ContactShadowsEnabled && c.ContactShadowsStrength > 0f;
            if (!contact || MasterSwitch.Off) { Detach(); return; }

            FindSun();
            if (sun == null) { Detach(); return; }
            // Sun at the horizon or below (night): no contact shadows (strength 0: lightForGlobals stays null), and no
            // pass at all once it is a little lower still, so a sun that hovers at the limit does not add and remove
            // the buffer every frame.
            float sunSin = -sun.transform.forward.y;
            if (sunSin < MinSunSin)
            {
                // (the debug view stays attached: it shows white, no contact shadows, as it always did at night)
                if (attachedLight != sun || recordedDebug != c.ContactShadowsDebug ||
                    (sunSin < MinSunSinKeep && !c.ContactShadowsDebug)) Detach();
                return;
            }

            EnsureAttached(c.ContactShadowsDebug, SunShadows.CollectorActive, cam.actualRenderingPath == RenderingPath.DeferredLighting);
            lightForGlobals = attachedLight;
        }

        void OnPreCull()
        {
            if (lightForGlobals == null) { DisableGlobally(); return; }
            ModConfig c = ModConfig.Instance;

            int h = CameraUtils.SquareHeight(cam);
            Vector3 toSunView = cam.worldToCameraMatrix.MultiplyVector(-lightForGlobals.transform.forward).normalized;

            float fadeEnd = Mathf.Max(c.ContactShadowsMaxDistance, 1f);
            float fadeStart = fadeEnd * 0.75f;

            SetCameraGlobals(cam, c.ContactShadowsFlipY);
            Shader.SetGlobalVector(idLight, new Vector4(toSunView.x, toSunView.y, toSunView.z, 0f));
            Shader.SetGlobalVector(idRay, new Vector4(c.ContactShadowsLength, c.ContactShadowsLengthPerMeter,
                Mathf.Max(c.ContactShadowsMaxPixels * h / 1080f, 2f),   // pixels "at 1080p": same length at 4K and with dynamic resolution
                Mathf.Clamp(Mathf.Round(c.ContactShadowsSteps), 2f, 32f)));
            globalsOff = false;
            Shader.SetGlobalVector(idTest, new Vector4(c.ContactShadowsThickness, c.ContactShadowsThicknessPerMeter,
                c.ContactShadowsBiasPerMeter, Mathf.Clamp01(c.ContactShadowsStrength)));
            // z = debug view: used by our sun shadow pass (the own pass has a separate debug pass instead).
            Shader.SetGlobalVector(idFade, new Vector4(fadeStart, 1f / Mathf.Max(fadeEnd - fadeStart, 1f),
                c.ContactShadowsDebug ? 1f : 0f, 0f));
            // Trees: same mask and threshold as the GTAO (one threshold for both). Only with legacy deferred,
            // where PrepassNormalsSpec exists.
            float trees = Mathf.Clamp01(c.ContactShadowsTrees);
            bool useTrees = trees < 0.999f && cam.actualRenderingPath == RenderingPath.DeferredLighting;
            Shader.SetGlobalVector(idTrees, new Vector4(trees, Mathf.Clamp01(global::GTAO.GTAOSettings.Instance.TreeThreshold),
                useTrees ? 1f : 0f, 0f));
        }

        void OnPostRender()
        {
            DisableGlobally();
        }

        void OnDisable()
        {
            Detach();
            if (cb != null) DisableGlobally();
            lightForGlobals = null;
        }

        void OnDestroy()
        {
            Detach();
            if (cb != null) cb.Release();
            if (cbNormals != null) cbNormals.Release();
            if (mat != null) Destroy(mat);
            if (quad != null) Destroy(quad);
        }
    }
}
