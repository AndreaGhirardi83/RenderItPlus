// Aerial perspective for Render It! Plus. Written from scratch (model: see AerialPerspective.shader).
//
// CommandBuffer on the city camera at CameraEvent.BeforeImageEffects: after opaques and transparents
// (water, glass), before bloom/color grading/tonemapping, so it works in linear HDR.
// Registered ONCE outside rendering; per frame only Shader.SetGlobal* in OnPreCull.
// "Match the sky colour": see AerialPerspective.shader, pass 1. "Sky only brightness" and "Physical sky colour": pass 2.
// No reset in OnPostRender: Unity calls it BEFORE the BeforeImageEffects command buffers run, so a reset
// there switched the effect off before it was drawn. Only our command buffer uses this material.
using UnityEngine;
using UnityEngine.Rendering;

namespace RenderIt.Extras
{
    public class AerialPerspective : MonoBehaviour
    {
        // Sea-level Rayleigh (Hillaire 2020 / UE5 SkyAtmosphere / Bruneton 2017), /m, for R G B.
        static readonly Vector3 RayleighSeaLevel = new Vector3(5.802e-6f, 13.558e-6f, 33.1e-6f);
        const float RayleighScaleHeight = 8000f;
        // Reference wavelengths of the channels (Bruneton 2017): 680, 550, 440 nm.
        const float LambdaR = 680f, LambdaG = 550f, LambdaB = 440f;
        const float Koschmieder = 3.912f;   // 2% contrast threshold: V = 3.912 / beta_ext

        Camera cam;
        Material mat;
        Mesh quad;
        CommandBuffer cb;
        bool attached;
        bool ready;
        bool recordedMatch, recordedAerial, recordedSky;
        RenderTexture gain;   // 1x1 persistent: sky colour / model haze colour (match the sky)
        bool gainInstant;     // first measurement after a reset replaces the white gain at once (no 0.5 s drift)
        const int SmallW = 256, SmallH = 128;
        // "Match the sky colour" follows only half of the sky-only darkening, in stops:
        // the far haze darkens less than the sky above it.
        const float SkyFollow = 0.5f;
        // "Physical sky colour": brightness of the linear sky x the game's own x (see PhysicalSkyGain in the shader)
        const float PhysicalSkyBrightness = 1f / 3f;

        int idTexel, idProj, idCamToWorld, idCamPos, idBetaR, idBetaMs, idBetaMe, idSun, idSunDir, idAmbient, idFlags, idEdgeExt, idEdgeSca, idMatch, idGain, idSmall, idSkyTone, idPhysSky;

        void Awake()
        {
            cam = GetComponent<Camera>();
            idTexel = Shader.PropertyToID("_RIPAP_Texel");
            idProj = Shader.PropertyToID("_RIPAP_Proj");
            idCamToWorld = Shader.PropertyToID("_RIPAP_CamToWorld");
            idCamPos = Shader.PropertyToID("_RIPAP_CamPos");
            idBetaR = Shader.PropertyToID("_RIPAP_BetaR");
            idBetaMs = Shader.PropertyToID("_RIPAP_BetaMs");
            idBetaMe = Shader.PropertyToID("_RIPAP_BetaMe");
            idSun = Shader.PropertyToID("_RIPAP_Sun");
            idSunDir = Shader.PropertyToID("_RIPAP_SunDir");
            idAmbient = Shader.PropertyToID("_RIPAP_Ambient");
            idFlags = Shader.PropertyToID("_RIPAP_Flags");
            idEdgeExt = Shader.PropertyToID("_RIPAP_EdgeExt");
            idEdgeSca = Shader.PropertyToID("_RIPAP_EdgeSca");
            idMatch = Shader.PropertyToID("_RIPAP_Match");
            idGain = Shader.PropertyToID("_RIPAP_Gain");
            idSkyTone = Shader.PropertyToID("_RIPAP_SkyTone");
            idSmall = Shader.PropertyToID("_RIPAP_Small");
            idPhysSky = Shader.PropertyToID("_RIPAP_PhysSky");
        }

        void Start()
        {
            Shader shader = RenderItPlusBundle.LoadShader("Assets/RenderItPlus/AerialPerspective.shader");
            if (shader == null || cam == null) { enabled = false; return; }
            mat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            quad = ContactShadows.BuildQuad();
            cb = new CommandBuffer { name = "Render It! Plus - aerial perspective" };
            gain = new RenderTexture(1, 1, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
            {
                filterMode = FilterMode.Point,
                hideFlags = HideFlags.HideAndDontSave,
                name = "RIP_AerialSkyGain"
            };
            gain.Create();
            ResetGain();
            Shader.SetGlobalTexture(idGain, gain);
            Record(false, false, false);
            Disable();
        }

        // Command buffer: [physical sky colour and sky-only brightness] -> [match: small copy of the frame -> measure into the 1x1 gain]
        // -> haze on the camera target. Recorded again only when one of the three parts is switched on or off
        // (in LateUpdate, outside rendering).
        void Record(bool match, bool aerial, bool sky)
        {
            cb.Clear();
            match &= aerial;
            if (sky)
            {
                cb.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
                cb.DrawMesh(quad, Matrix4x4.identity, mat, 0, 2);
            }
            if (match)
            {
                cb.GetTemporaryRT(idSmall, SmallW, SmallH, 0, FilterMode.Bilinear, RenderTextureFormat.ARGBHalf);
                cb.Blit(BuiltinRenderTextureType.CameraTarget, idSmall);
                cb.SetRenderTarget(gain);
                cb.DrawMesh(quad, Matrix4x4.identity, mat, 0, 1);
            }
            if (aerial)
            {
                cb.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
                cb.DrawMesh(quad, Matrix4x4.identity, mat, 0, 0);
            }
            if (match) cb.ReleaseTemporaryRT(idSmall);
            recordedMatch = match;
            recordedAerial = aerial;
            recordedSky = sky;
        }

        void ResetGain()
        {
            gainInstant = true;
            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = gain;
            GL.Clear(false, true, Color.white);
            RenderTexture.active = prev;
        }

        // Written once when the effect stops, not again every frame while it is off (OnPreCull is the only other writer)
        bool flagsOff;

        void Disable()
        {
            if (flagsOff) return;
            Shader.SetGlobalVector(idFlags, Vector4.zero);
            flagsOff = true;
        }

        // Attach and detach only here, outside rendering.
        void LateUpdate()
        {
            ready = false;
            if (cb == null) return;
            // The 1x1 gain is lost with the device (Alt+Tab, resolution change): recreate it as neutral.
            if (!gain.IsCreated()) { gain.Create(); ResetGain(); }
            ModConfig c = ModConfig.Instance;
            bool wantAerial = c.AerialEnabled && c.AerialIntensity > 0f && !MasterSwitch.Off;
            bool wantSky = (Mathf.Abs(c.SkyOnlyStops) > 0.001f || PhysicalSky(c)) && !MasterSwitch.Off;
            bool wantMatch = c.AerialMatchSky && wantAerial;
            if (wantMatch != recordedMatch || wantAerial != recordedAerial || wantSky != recordedSky)
            {
                bool matchWasOff = !recordedMatch;
                Record(wantMatch, wantAerial, wantSky);
                if (recordedMatch && matchWasOff) ResetGain();
            }
            bool want = wantAerial || wantSky;
            if (want != attached)
            {
                if (want) cam.AddCommandBuffer(CameraEvent.BeforeImageEffects, cb);
                else cam.RemoveCommandBuffer(CameraEvent.BeforeImageEffects, cb);
                attached = want;
            }
            ready = attached;
        }

        // The game's sky parameters are set only while its DayNightProperties runs: without it the pixels are not its sky
        static bool PhysicalSky(ModConfig c)
        {
            DayNightProperties dnp = DayNightProperties.instance;
            if (!c.PhysicalSkyColour || dnp == null || !dnp.isActiveAndEnabled) return false;
            if (!loggedSky)
            {
                // The shader was transcribed from the variant HDR_OFF, the one drawn while m_Tonemapping is off
                loggedSky = true;
                Debug.Log("[Render It! Plus] Physical sky colour: game sky tonemapping " + dnp.m_Tonemapping + ", linear " + dnp.m_UseLinearSpace + ".");
            }
            return true;
        }

        static bool loggedSky;

        // Mie coefficients from visibility (km): beta_ext(550) = 3.912/V - Rayleigh(550), colour from Angstrom.
        // airDensity: the Rayleigh multiplier in use, so the total extinction still gives the chosen visibility.
        public static void MieFromVisibility(float visibilityKm, float angstrom, float singleScatteringAlbedo, float airDensity,
            out Vector3 extinction, out Vector3 scattering)
        {
            float v = Mathf.Max(visibilityKm, 0.2f) * 1000f;
            float g = Mathf.Max(Koschmieder / v - RayleighSeaLevel.y * airDensity, 1e-7f);
            extinction = new Vector3(g * Mathf.Pow(LambdaR / LambdaG, -angstrom), g, g * Mathf.Pow(LambdaB / LambdaG, -angstrom));
            scattering = extinction * Mathf.Clamp01(singleScatteringAlbedo);
        }

        void OnPreCull()
        {
            if (!ready) { Disable(); return; }
            ModConfig c = ModConfig.Instance;
            DayNightProperties dnp = DayNightProperties.instance;
            Light sun = dnp != null ? dnp.sunLightSource : null;

            Matrix4x4 p = cam.projectionMatrix;
            int w = cam.pixelWidth, h = cam.pixelHeight;
            Vector3 camPos = cam.transform.position;

            float airDensity = Mathf.Max(c.AerialAirDensity, 0f);
            Vector3 mieExt, mieSca;
            MieFromVisibility(c.AerialVisibilityKm, c.AerialAngstrom, c.AerialMieAlbedo, airDensity, out mieExt, out mieSca);
            Vector3 ray = RayleighSeaLevel * airDensity;
            // In linear colour space Unity converts light and ambient colours to linear before shading
            // ((colour * intensity).linear for lights): do the same so the haze matches lit surfaces.
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;

            // Sun: in Unity a white surface facing the sun reflects colour*intensity; physical irradiance is pi times that.
            Color sunCol = Color.black;
            Vector3 toSun = Vector3.up;
            if (sun != null && sun.isActiveAndEnabled)
            {
                sunCol = sun.color * sun.intensity;
                if (linear) sunCol = sunCol.linear;
                sunCol *= Mathf.PI * c.AerialIntensity;
                toSun = -sun.transform.forward;
            }
            // Ambient: the game's sky + equator colours (trilight) as isotropic radiance around the volume.
            Color amb = RenderSettings.ambientMode == AmbientMode.Trilight
                ? (RenderSettings.ambientSkyColor + RenderSettings.ambientEquatorColor) * 0.5f
                : RenderSettings.ambientLight;
            if (linear) amb = amb.linear;
            amb *= c.AerialIntensity * c.AerialAmbient;

            Shader.SetGlobalVector(idTexel, new Vector4(1f / w, 1f / h, w, h));
            Shader.SetGlobalVector(idProj, new Vector4(1f / p.m00, 1f / p.m11, p.m02, p.m12));
            Shader.SetGlobalMatrix(idCamToWorld, cam.cameraToWorldMatrix);
            Shader.SetGlobalVector(idCamPos, new Vector4(camPos.x, camPos.y, camPos.z, c.AerialGroundLevel));
            Shader.SetGlobalVector(idBetaR, new Vector4(ray.x, ray.y, ray.z, 1f / RayleighScaleHeight));
            Shader.SetGlobalVector(idBetaMs, new Vector4(mieSca.x, mieSca.y, mieSca.z, 1f / Mathf.Max(c.AerialHazeHeight, 50f)));
            Shader.SetGlobalVector(idBetaMe, new Vector4(mieExt.x, mieExt.y, mieExt.z, Mathf.Clamp(c.AerialMieG, 0f, 0.95f)));
            Shader.SetGlobalVector(idSun, new Vector4(sunCol.r, sunCol.g, sunCol.b, 0f));
            Shader.SetGlobalVector(idSunDir, new Vector4(toSun.x, toSun.y, toSun.z, Mathf.Max(c.AerialDistanceScale, 0f)));
            Shader.SetGlobalVector(idAmbient, new Vector4(amb.r, amb.g, amb.b, Mathf.Max(c.AerialStartDistance, 0f)));
            // Edge haze: same haze (colour, albedo) with its own visibility.
            Vector3 edgeExt = Vector3.zero, edgeSca = Vector3.zero;
            if (c.AerialEdgeEnabled)
            {
                // Extra extinction on top of the normal haze: subtract it, so the slider is the real visibility in the band.
                MieFromVisibility(c.AerialEdgeVisibilityKm, c.AerialAngstrom, c.AerialMieAlbedo, airDensity, out edgeExt, out edgeSca);
                float k = Mathf.Max(edgeExt.y - mieExt.y, 0f) / Mathf.Max(edgeExt.y, 1e-9f);
                edgeExt *= k; edgeSca *= k;
            }
            float edgeStart = Mathf.Max(c.AerialEdgeStart, 0f);
            float edgeRamp = Mathf.Max(c.AerialEdgeRamp, 10f);
            Shader.SetGlobalVector(idEdgeExt, new Vector4(edgeExt.x, edgeExt.y, edgeExt.z, edgeStart));
            Shader.SetGlobalVector(idEdgeSca, new Vector4(edgeSca.x, edgeSca.y, edgeSca.z, 1f / edgeRamp));
            flagsOff = false;
            Shader.SetGlobalVector(idFlags, new Vector4(recordedAerial ? 1f : 0f, c.AerialFlipY ? 1f : 0f, 0f, 0f));
            float horizon = Mathf.Clamp(c.SkyOnlyHorizonDeg, 0f, 45f);
            Shader.SetGlobalVector(idSkyTone, new Vector4(Mathf.Pow(2f, Mathf.Clamp(c.SkyOnlyStops, -4f, 2f)),
                horizon > 0.01f ? Mathf.Sin(horizon * Mathf.Deg2Rad) : 0f,
                recordedSky ? SkyFollow : 1f, 0f));
            Shader.SetGlobalVector(idPhysSky, new Vector4(recordedSky && PhysicalSky(c) ? 1f : 0f, PhysicalSkyBrightness, 0f, 0f));
            // Time smoothing of the sky measurement: about 0.5 s, independent of the frame rate.
            float smooth = gainInstant ? 1f : 1f - Mathf.Exp(-Mathf.Max(Time.unscaledDeltaTime, 0.001f) / 0.5f);
            gainInstant = false;
            Shader.SetGlobalVector(idMatch, new Vector4(recordedMatch ? 1f : 0f, smooth, c.AerialSkyUntouched ? 1f : 0f, 0f));
        }

        void OnDisable()
        {
            if (attached && cam != null && cb != null) cam.RemoveCommandBuffer(CameraEvent.BeforeImageEffects, cb);
            attached = false;
            ready = false;
            if (cb != null) Disable();
        }

        void OnDestroy()
        {
            OnDisable();
            if (cb != null) cb.Release();
            if (mat != null) Destroy(mat);
            if (quad != null) Destroy(quad);
            if (gain != null) { gain.Release(); Destroy(gain); }
        }
    }
}
