// Physical lighting for Render It! Plus (PhysicalLight.shader, based on Unity's MIT built-in lighting pass).
//
// When enabled, Unity's "Hidden/Internal-PrePassLighting" (the pass that adds every light into the light buffer of
// legacy deferred) is replaced through GraphicsSettings: GGX specular with Fresnel and energy kept, the sun as a disc,
// specular antialiasing and the normals read back without their 8-bit offset. The diffuse light is Unity's. The
// assets' own normal maps are used as they are.
// Rules followed (as Extras/SunShadows.cs):
//  - GraphicsSettings is changed only when the state changes, in LateUpdate (never per frame);
//  - if another mod already replaced the lighting pass (e.g. Light and Shade), nothing is touched (logged once);
//  - disabling, the master switch, leaving the city or destroying the component give the previous shader back;
//  - per frame: two global vectors and the ambient light's coefficients (GTAOBehaviour.UpdateAmbientSH in OnPreCull,
//    itself recomputed only when the ambient colours change), no allocations. Nothing on other threads, no draw calls.
// The lighting pass is global: every camera that renders in legacy deferred uses it (city, reflections): the result
// is correct for all of them, nothing here depends on the camera.
// Roads and terrain get their own roughness and gain: the game marks their pixels in the stencil (bit 1, written by
// its terrain and network shaders in their final pass, after this lighting pass). A command buffer at
// CameraEvent.AfterFinalPass copies that mark, with each pixel's depth, into a mask (two full-screen draws on the GPU,
// recorded once), which the next frame's lighting pass reads at each pixel's position one frame earlier (reprojected
// with the previous view-projection). Used only by the city camera (other cameras see it off), also where the game's toolbar
// leaves it only a part of the screen (camera.rect); off with such a rect on a target of its own (dynamic resolution, whose
// depth may have the whole target's size), at the first frames and after a size change: then every surface takes the one
// roughness, as before. On wet ground the roughness goes down to that of the game's own highlight, which is all the terrain has.
// If the city camera keeps changing size (another mod rendering it into targets of other sizes) the mask is given up
// for this city (logged once), so it is not reallocated over and over.
// Once per city, when it is on, it writes what the game really does to the log (rendering path, HDR, colour space, the normals
// buffer's format, the lights in the scene, any replacement already in place): the "probe" of the plan, no test needed.
using UnityEngine;
using UnityEngine.Rendering;

namespace RenderIt.Extras
{
    public class PhysicalLight : MonoBehaviour
    {
        // sin of the real sun's (and full moon's) angular radius, 0.2666 degrees.
        const float SunSinRadius = 0.004653f;
        // 1 / k: the game's final pass multiplies light.a by 0.5 x the asset's specular map.
        const float Gain = 2f;
        // Least value of the light the highlight is divided by at night (buffer units, Rec.709 luminance, about a
        // lamp-lit surface): the city's lamps add their light after the lighting pass and the final pass multiplies the
        // moon's highlight by it. Eased in and out over NightFloorSeconds, so highlights do not jump at dusk and dawn.
        const float NightFloor = 1f;
        const float NightFloorSeconds = 3f;
        // GGX alpha is kept at least this (roughness 0.05): below it the lobe is narrower than a pixel's footprint anyway.
        const float LeastRoughness = 0.05f;
        const string OurShaderName = "Hidden/RenderItPlus/PhysicalLight";
        // Roads (k = gloss in the game's final pass, without the 0.5 of buildings) and terrain: gain 1.
        const float GroundGain = 1f;
        // Roads and terrain covered by water: the width of the game's own highlight (Blinn 128).
        const float WetRoughness = 0.35f;

        public static readonly string[] DebugNames = { "Off", "Specular only", "Shininess channel", "Roads and terrain" };

        Camera cam;
        Shader shader;
        bool applied;
        bool warnedOther;
        bool warnedApi;
        bool probed;
        bool probedBuffer;
        bool loadFailed;
        float nightFloor;
        // Times we stepped aside for another mod in this city; past MaxStepAsides we stay aside (no fight, no log spam).
        int stepAsides;
        const int MaxStepAsides = 3;
        // The other mod's shader last seen in the slot (its name is read only when it changes: no string per frame).
        Shader foreign;
        // The custom shader last seen in the slot while the option is off, and whether it is a copy of ours (by name,
        // read only when it changes): a copy left from an earlier city or handed back by another mod is removed.
        Shader watched;
        bool watchedIsOurs;
        int framesRendered;
        Shader previousCustom;
        BuiltinShaderMode previousMode = BuiltinShaderMode.UseBuiltin;
        int idSpec, idMisc, idGround, idPrevVP, idGroundMask, idMaskTexel;
        Vector4 lastSpec = new Vector4(-1f, -1f, -1f, -1f), lastMisc = new Vector4(-1f, -1f, -1f, -1f);

        // Roads and terrain mask (see the top of the file).
        Shader maskShader;
        Material maskMaterial;
        bool maskLoadFailed;
        Mesh quad;
        CommandBuffer cbGround;
        bool groundAttached;
        RenderTexture groundMask;
        bool maskReady;          // the command buffer has filled the mask since it was created or attached
        int maskFrames;          // city frames rendered with it attached (ready after two: the first may be before it ran)
        Matrix4x4 lastViewProj;
        float lastProjM11;
        bool lastViewProjValid;
        Vector4 ground;          // x = 1 while the city camera renders with a valid mask, y = ground GGX alpha, z = ground gain,
                                 // w = the angle a mask pixel spans
        Vector4 lastGround = new Vector4(-1f, -1f, -1f, -1f);
        RenderTexture cityTarget;   // the city camera's target and size in this frame, as seen in LateUpdate
        int cityW, cityH;
        Rect maskRect;              // the camera's part of the screen when the mask was last made
        int maskCreations;       // in the window that started at creationWindowStart
        int creationWindowStart;
        bool maskGivenUp;
        bool failedAlloc;        // given up because the mask could not be allocated (retried at another size)
        bool warnedAlloc;        // logged once per city
        int failedAt;            // frame of the failed allocation
        const int MaxMaskCreations = 4, CreationWindowFrames = 300, StableFrames = 600;
        int seenW, seenH, seenSince;   // the city camera's size as last seen, and since which frame

        void Awake()
        {
            cam = GetComponent<Camera>();
            idSpec = Shader.PropertyToID("_RIPPL_Spec");
            idMisc = Shader.PropertyToID("_RIPPL_Misc");
            idGround = Shader.PropertyToID("_RIPPL_Ground");
            idPrevVP = Shader.PropertyToID("_RIPPL_PrevVP");
            idGroundMask = Shader.PropertyToID("_RIPPL_GroundMask");
            idMaskTexel = Shader.PropertyToID("_RIPPL_MaskTexel");
        }

        void Start()
        {
            SetGlobals(Vector4.zero, Vector4.zero);
            SetGround(Vector4.zero);
            // Luminance weights of Unity's own pass (w = 0 path) for the game's colour space, so it matches Unity's
            // pass whatever colour space the bundle was built in. Set once; the shader falls back to UnityCG if unset.
            Shader.SetGlobalVector("_RIPPL_LumW", QualitySettings.activeColorSpace == ColorSpace.Linear
                ? new Vector4(0.0396819152f, 0.458021790f, 0.00609653955f, 1f)
                : new Vector4(0.22f, 0.707f, 0.071f, 1f));
        }

        // The shader is loaded the first time the option is wanted (players who never switch it on see no message
        // about it). False if it cannot be used: then the option stays without effect for this city, logged once.
        bool EnsureShader()
        {
            if (shader != null) return true;
            if (loadFailed) return false;
            try
            {
                shader = RenderItPlusBundle.LoadShader("Assets/RenderItPlus/PhysicalLight.shader");
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[Render It! Plus] Physical lighting: the shader could not be loaded (" + e.Message + ").");
                shader = null;
            }
            if (shader == null || !shader.isSupported || cam == null)
            {
                Debug.LogWarning("[Render It! Plus] Physical lighting not available (shader missing or not supported): Unity's lighting is kept.");
                shader = null;
                loadFailed = true;
                return false;
            }
            return true;
        }

        // What the game really does, once per city (no per-frame cost).
        void Probe()
        {
            if (probed) return;
            probed = true;
            try
            {
                string text = "[Render It! Plus] Lighting probe: city camera '" + (cam != null ? cam.name : "none") + "'";
                if (cam != null)
                    text += ", rendering path " + cam.renderingPath + " (actual " + cam.actualRenderingPath + "), HDR " + cam.allowHDR;
                text += ", colour space " + QualitySettings.activeColorSpace + ", ambient " + RenderSettings.ambientMode +
                        " x" + RenderSettings.ambientIntensity.ToString("0.00") + " (sky " + RenderSettings.ambientSkyColor +
                        ", equator " + RenderSettings.ambientEquatorColor + ", ground " + RenderSettings.ambientGroundColor +
                        "; Unity's probe, facing up: " + ProbeUp() + ")" +
                        ", graphics " + SystemInfo.graphicsDeviceType;
                Shader current = GraphicsSettings.GetCustomShader(BuiltinShaderType.LegacyDeferredLighting);
                text += ", lighting pass " + GraphicsSettings.GetShaderMode(BuiltinShaderType.LegacyDeferredLighting) +
                        (current != null ? " (custom: " + current.name + ")" : "");
                Light[] lights = FindObjectsOfType<Light>();
                int directional = 0, point = 0, spot = 0;
                string names = "";
                foreach (Light light in lights)
                {
                    if (light == null || !light.isActiveAndEnabled) continue;
                    if (light.type == LightType.Directional)
                    {
                        directional++;
                        names += (names.Length > 0 ? ", " : "") + light.name + " (" + light.shadows + ", culling mask 0x" + light.cullingMask.ToString("X") + ")";
                    }
                    else if (light.type == LightType.Point) point++;
                    else if (light.type == LightType.Spot) spot++;
                }
                text += ", lights: " + directional + " directional [" + names + "], " + point + " point, " + spot + " spot";
                Debug.Log(text);
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[Render It! Plus] Lighting probe failed: " + e.Message);
            }
        }

        // Unity's own ambient probe evaluated facing up, next to what the divide rebuilds from the trilight colours
        // ((2 sky + equator) / 3, linear), read at the same moment: in Trilight mode the two should match.
        static string ProbeUp()
        {
            SphericalHarmonicsL2 sh = RenderSettings.ambientProbe;
            Color sky = RenderSettings.ambientSkyColor, eq = RenderSettings.ambientEquatorColor;
            if (QualitySettings.activeColorSpace == ColorSpace.Linear) { sky = sky.linear; eq = eq.linear; }
            string unity = "", ours = "";
            for (int ch = 0; ch < 3; ch++)
            {
                unity += (ch > 0 ? "/" : "") + (sh[ch, 0] + sh[ch, 1] - sh[ch, 6] - sh[ch, 8]).ToString("0.000");
                ours += (ch > 0 ? "/" : "") + ((2f * sky[ch] + eq[ch]) / 3f).ToString("0.000");
            }
            return unity + ", from the colours " + ours;
        }

        void LateUpdate()
        {
            ModConfig c = ModConfig.Instance;
            bool want = c.PhysicalLightEnabled && !MasterSwitch.Off;
            if (want && SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11)
            {
                if (!warnedApi) Debug.LogWarning("[Render It! Plus] Physical lighting needs Direct3D 11: Unity's lighting is kept.");
                warnedApi = true;
                want = false;
            }
            if (want && !EnsureShader()) want = false;
            // Another mod replaced the pass after us: step aside.
            if (applied && (GraphicsSettings.GetShaderMode(BuiltinShaderType.LegacyDeferredLighting) != BuiltinShaderMode.UseCustom ||
                            GraphicsSettings.GetCustomShader(BuiltinShaderType.LegacyDeferredLighting) != shader))
            {
                stepAsides++;
                if (stepAsides == 1)
                    Debug.LogWarning("[Render It! Plus] Another mod replaced the lighting pass: Render It! Plus stops using its own.");
                else if (stepAsides == MaxStepAsides)
                    Debug.LogWarning("[Render It! Plus] The lighting pass keeps being taken by another mod: physical lighting stays off " +
                                     "until its option is switched off and on again.");
                warnedOther = true;
                applied = false;
                SetGlobals(Vector4.zero, Vector4.zero);
            }
            // Stepped aside earlier: try again once the other mod is gone or has handed our shader back (a few times).
            if (want && !applied && warnedOther && stepAsides < MaxStepAsides)
            {
                BuiltinShaderMode m = GraphicsSettings.GetShaderMode(BuiltinShaderType.LegacyDeferredLighting);
                Shader cur = GraphicsSettings.GetCustomShader(BuiltinShaderType.LegacyDeferredLighting);
                if (m != BuiltinShaderMode.UseCustom || cur == null || cur == shader)
                    warnedOther = false;
                else if (cur != foreign)
                {
                    if (cur.name == OurShaderName) warnedOther = false;
                    else foreign = cur;
                }
            }
            if (want && !applied && !warnedOther) Apply();
            // Also gives back our shader if another mod handed it back to us: while off, that check (a GraphicsSettings
            // call) runs every 60 frames, not every frame; at once whenever something of ours is still in place.
            else if (!want && (applied || groundAttached || groundMask != null || Time.frameCount >= nextSlotCheck))
            {
                nextSlotCheck = Time.frameCount + 60;
                Restore();
            }
            if (!want || !warnedOther) foreign = null;
            if (!want)
            {
                warnedOther = false;   // switching the option off and on tries again
                stepAsides = 0;
            }
            if (!applied)
            {
                DetachGround();
                ReleaseMask();   // also while another mod has the pass
                return;
            }

            float roughness = Mathf.Clamp(c.PhysicalLightRoughness, LeastRoughness, 1f);
            float groundRoughness = Mathf.Clamp(c.PhysicalLightGroundRoughness, LeastRoughness, 1f);
            // (on winter maps the same number counts snow)
            if (!NetManager.instance.m_treatWetAsSnow)
                groundRoughness = Mathf.Lerp(groundRoughness, Mathf.Min(groundRoughness, WetRoughness), WeatherManager.instance.m_groundWetness);
            ground.y = groundRoughness * groundRoughness;
            ground.z = GroundGain * Mathf.Clamp(c.PhysicalLightStrength, 0f, 4f);
            nightFloor = Mathf.MoveTowards(nightFloor, SimulationManager.instance.m_isNightTime ? NightFloor : 0f,
                                           NightFloor * Time.unscaledDeltaTime / NightFloorSeconds);
            SetGlobals(new Vector4(Gain * Mathf.Clamp(c.PhysicalLightStrength, 0f, 4f), roughness * roughness, SunSinRadius, 1f),
                       new Vector4(Mathf.Clamp(c.PhysicalLightDebug, 0, DebugNames.Length - 1),
                                   nightFloor, 0f, 0f));
            cityTarget = cam.targetTexture;
            cityW = cam.pixelWidth;
            cityH = cam.pixelHeight;
        }

        void SetGlobals(Vector4 spec, Vector4 misc)
        {
            if (spec != lastSpec) { Shader.SetGlobalVector(idSpec, spec); lastSpec = spec; }
            if (misc != lastMisc) { Shader.SetGlobalVector(idMisc, misc); lastMisc = misc; }
        }

        void SetGround(Vector4 g)
        {
            if (g != lastGround) { Shader.SetGlobalVector(idGround, g); lastGround = g; }
        }

        void Apply()
        {
            BuiltinShaderMode mode = GraphicsSettings.GetShaderMode(BuiltinShaderType.LegacyDeferredLighting);
            Shader current = GraphicsSettings.GetCustomShader(BuiltinShaderType.LegacyDeferredLighting);
            // A null custom shader or a leftover copy of ours (earlier load) counts as Unity's own.
            if (current == null || current == shader || current.name == OurShaderName)
            {
                current = null;
                if (mode == BuiltinShaderMode.UseCustom) mode = BuiltinShaderMode.UseBuiltin;
            }
            if (mode == BuiltinShaderMode.UseCustom)
            {
                Debug.LogWarning("[Render It! Plus] Another mod already replaced the lighting pass (" + current.name +
                                 "): Render It! Plus leaves it alone.");
                warnedOther = true;
                return;
            }
            previousCustom = current;
            previousMode = mode;
            GraphicsSettings.SetCustomShader(BuiltinShaderType.LegacyDeferredLighting, shader);
            GraphicsSettings.SetShaderMode(BuiltinShaderType.LegacyDeferredLighting, BuiltinShaderMode.UseCustom);
            applied = true;
            // Start at the floor for the time of day (eased only across dusk and dawn, not when switched on).
            nightFloor = SimulationManager.instance.m_isNightTime ? NightFloor : 0f;
            Debug.Log("[Render It! Plus] Lighting pass: Render It! Plus physical lighting in use.");
        }

        void Restore()
        {
            // Only if it is still ours: another mod that replaced it afterwards keeps its own. A copy of our shader
            // (this load's, an earlier city's, or one another mod handed back) is replaced by Unity's own.
            DetachGround();
            ReleaseMask();
            bool ours = SlotHasOurs();
            if (!applied && !ours) return;
            if (ours)
            {
                GraphicsSettings.SetShaderMode(BuiltinShaderType.LegacyDeferredLighting, applied ? previousMode : BuiltinShaderMode.UseBuiltin);
                GraphicsSettings.SetCustomShader(BuiltinShaderType.LegacyDeferredLighting, applied ? previousCustom : null);
                watched = null;
                Debug.Log("[Render It! Plus] Lighting pass: Unity's restored.");
            }
            applied = false;
            SetGlobals(Vector4.zero, Vector4.zero);
        }

        // ---------------- Roads and terrain mask ----------------

        bool EnsureMaskMaterial()
        {
            if (maskMaterial != null) return true;
            if (maskLoadFailed) return false;
            try
            {
                maskShader = RenderItPlusBundle.LoadShader("Assets/RenderItPlus/GroundMask.shader");
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[Render It! Plus] Physical lighting: the roads and terrain mask could not be loaded (" + e.Message + ").");
                maskShader = null;
            }
            if (maskShader == null || !maskShader.isSupported)
            {
                Debug.LogWarning("[Render It! Plus] Physical lighting: no roads and terrain mask (shader missing or not supported): " +
                                 "every surface takes the one roughness.");
                maskLoadFailed = true;
                return false;
            }
            maskMaterial = new Material(maskShader) { hideFlags = HideFlags.HideAndDontSave };
            quad = ContactShadows.BuildQuad();
            cbGround = new CommandBuffer { name = "Render It! Plus: roads and terrain mask" };
            return true;
        }

        // Each city frame, just before rendering: the mask's size (what the camera draws, since the mask is drawn with
        // the camera's own depth and stencil), last frame's view-projection, and whether the lighting pass may read it.
        void UpdateGround()
        {
            RenderTexture rt = cam.targetTexture;
            Rect r = cam.rect;
            // On the screen Unity gives the camera buffers of the size it draws; in a target of its own the depth may be the whole target's
            bool pair = rt == null || (r.x <= 0f && r.y <= 0f && r.xMax >= 1f && r.yMax >= 1f);
            int w = cam.pixelWidth, h = cam.pixelHeight;
            // A picture taken between two frames (a savegame's): the mask is left as it is, for the frames
            if (rt != cityTarget || w != cityW || h != cityH)
            {
                TakeOff();
                ground.x = 0f;
                SetGround(ground);
                return;
            }
            // Given up: tried again once the size has stayed the same for a while (a window resized by dragging); after
            // a failed allocation, once a new size has stayed the same for half a second (one try per resize)
            if (w != seenW || h != seenH)
            {
                seenW = w;
                seenH = h;
                seenSince = Time.frameCount;
            }
            else if (maskGivenUp && failedAlloc && seenSince > failedAt && Time.frameCount - seenSince > 30)
            {
                maskGivenUp = false;
                failedAlloc = false;
            }
            else if (maskGivenUp && !failedAlloc && Time.frameCount - seenSince > StableFrames)
            {
                maskGivenUp = false;
                failedAlloc = false;
                maskCreations = 0;
                creationWindowStart = Time.frameCount;
            }
            bool resize = groundMask == null || groundMask.width != w || groundMask.height != h;
            if (maskGivenUp || !pair || w < 8 || h < 8 || !EnsureMaskMaterial())
            {
                DetachGround();
                ground.x = 0f;
                SetGround(ground);
                return;
            }
            // Count only real re-creations (not the first one, not a device loss, not the game's toolbar that comes and goes)
            if (resize && groundMask != null && r == maskRect)
            {
                if (Time.frameCount - creationWindowStart > CreationWindowFrames)
                {
                    creationWindowStart = Time.frameCount;
                    maskCreations = 0;
                }
                if (++maskCreations > MaxMaskCreations)
                {
                    maskGivenUp = true;
                    Debug.LogWarning("[Render It! Plus] Physical lighting: the city camera keeps changing size (another mod rendering it?): " +
                                     "roads and terrain take the one roughness until it stays the same size for a while.");
                    DetachGround();
                    ground.x = 0f;
                    SetGround(ground);
                    return;
                }
            }
            if (resize || !groundMask.IsCreated())
            {
                maskRect = r;
                if (!CreateMask(w, h))
                {
                    // Out of video memory (large resolution factors): not tried again until the size changes
                    maskGivenUp = true;
                    failedAlloc = true;
                    failedAt = Time.frameCount;
                    if (!warnedAlloc)
                        Debug.LogWarning("[Render It! Plus] Physical lighting: no video memory for the roads and terrain mask (" + w + "x" + h +
                                         "): roads and terrain take the one roughness (tried again at another size).");
                    warnedAlloc = true;
                    DetachGround();
                    ground.x = 0f;
                    SetGround(ground);
                    return;
                }
            }
            if (!groundAttached)
            {
                // The eye depth the mask stores (free in deferred; other effects ask for it too)
                cam.depthTextureMode |= DepthTextureMode.Depth;
                cam.AddCommandBuffer(CameraEvent.AfterFinalPass, cbGround);
                groundAttached = true;
            }

            // The previous frame's matrices, stored in its OnPreRender (see there); until then, this frame's (unused)
            Matrix4x4 proj = cam.projectionMatrix;
            Shader.SetGlobalMatrix(idPrevVP, lastViewProjValid ? lastViewProj : proj * cam.worldToCameraMatrix);
            ground.x = maskReady && lastViewProjValid ? 1f : 0f;
            // The angle one mask pixel spans in that frame (its width): the depth tolerance on surfaces seen edge-on
            ground.w = 2f * CameraUtils.RowsPerColumn / (Mathf.Max(Mathf.Abs(lastViewProjValid ? lastProjM11 : proj.m11), 1e-4f) * h);
            SetGround(ground);
        }

        // This frame's view-projection as the city is really drawn: after every OnPreCull, so with the jitter the
        // anti-aliasing (PostProcessing TAA) puts into the projection in its own OnPreCull. The mask drawn this frame
        // is in that raster; the next frame's lighting pass reprojects into it.
        void OnPreRender()
        {
            if (!groundAttached) return;
            Matrix4x4 proj = cam.projectionMatrix;
            lastViewProj = proj * cam.worldToCameraMatrix;
            lastProjM11 = proj.m11;
            lastViewProjValid = true;
        }

        bool CreateMask(int w, int h)
        {
            if (groundMask != null)
            {
                groundMask.Release();
                Destroy(groundMask);
            }
            // Signed eye depth: half precision is enough (0.05%), any D3D11 GPU has RHalf.
            RenderTextureFormat format = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RHalf)
                ? RenderTextureFormat.RHalf : RenderTextureFormat.ARGBHalf;
            groundMask = new RenderTexture(w, h, 0, format, RenderTextureReadWrite.Linear)
            {
                name = "RIP_GroundMask",
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Point,   // no blend between a road and the car next to it
                wrapMode = TextureWrapMode.Clamp
            };
            if (!groundMask.Create())
            {
                Destroy(groundMask);
                groundMask = null;
                return false;
            }
            Shader.SetGlobalTexture(idGroundMask, groundMask);
            Shader.SetGlobalVector(idMaskTexel, new Vector4(1f / w, 1f / h, w, h));
            maskReady = false;
            maskFrames = 0;
            // -eye depth everywhere, then +eye depth where the game's mark (stencil bit 1) says terrain or network.
            cbGround.Clear();
            cbGround.SetRenderTarget(groundMask, BuiltinRenderTextureType.CameraTarget);
            cbGround.DrawMesh(quad, Matrix4x4.identity, maskMaterial, 0, 0);
            cbGround.DrawMesh(quad, Matrix4x4.identity, maskMaterial, 0, 1);
            cbGround.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);   // what comes next draws where it expects
            return true;
        }

        // The mask's video memory (camera-sized) whenever the physical lighting is not in use: made again when it is.
        void ReleaseMask()
        {
            if (groundMask == null) return;
            groundMask.Release();
            Destroy(groundMask);
            groundMask = null;
        }

        void TakeOff()
        {
            if (!groundAttached) return;
            if (cam != null && cbGround != null) cam.RemoveCommandBuffer(CameraEvent.AfterFinalPass, cbGround);
            groundAttached = false;
        }

        void DetachGround()
        {
            TakeOff();
            maskReady = false;
            maskFrames = 0;
            lastViewProjValid = false;
            if (ground.x != 0f)
            {
                ground.x = 0f;
                SetGround(ground);
            }
        }

        int nextSlotCheck;   // frame of the next check of the lighting slot while the option is off

        // Two property reads; a shader's name only when the slot's shader changes (no string per frame).
        bool SlotHasOurs()
        {
            if (GraphicsSettings.GetShaderMode(BuiltinShaderType.LegacyDeferredLighting) != BuiltinShaderMode.UseCustom) return false;
            Shader cur = GraphicsSettings.GetCustomShader(BuiltinShaderType.LegacyDeferredLighting);
            if (cur == null) return false;
            if (shader != null && cur == shader) return true;
            if (cur != watched)
            {
                watched = cur;
                watchedIsOurs = cur.name == OurShaderName;
            }
            return watchedIsOurs;
        }

        // The ambient light the divide uses (_GTAO_SH*), as the final pass will add it, just before the city camera renders
        void OnPreCull()
        {
            if (!applied) return;
            global::GTAO.GTAOBehaviour.UpdateAmbientSH();
            UpdateGround();
        }

        // The normals buffer's real format, once, from the first frame the city camera has drawn.
        // The probe is written once the city has rendered for a while (about 60 frames): the ambient light, the sun
        // and the normals buffer are then the ones the game really uses, not those of the loading screen.
        void OnPostRender()
        {
            // The mask now holds this frame's roads and terrain; other cameras (reflections, other mods) do not read it.
            if (groundAttached && maskFrames < 2 && ++maskFrames >= 2) maskReady = true;
            if (ground.x != 0f)
            {
                ground.x = 0f;
                SetGround(ground);
            }
            if (probedBuffer || !applied) return;
            if (++framesRendered < 60) return;
            probedBuffer = true;
            Probe();
            Texture normals = Shader.GetGlobalTexture("_CameraNormalsTexture");
            RenderTexture rt = normals as RenderTexture;
            Debug.Log("[Render It! Plus] Lighting probe: normals buffer " +
                      (rt != null ? rt.format + " " + rt.width + "x" + rt.height : (normals != null ? normals.GetType().Name : "not found")) +
                      "; roads and terrain mask " + (groundMask != null && groundAttached
                          ? groundMask.format + " " + groundMask.width + "x" + groundMask.height + (maskReady ? ", in use" : ", not ready")
                          : "off"));
        }

        void OnDisable()
        {
            Restore();
        }

        void OnDestroy()
        {
            Restore();
            if (cbGround != null) cbGround.Release();
            if (groundMask != null)
            {
                groundMask.Release();
                Destroy(groundMask);
            }
            if (maskMaterial != null) Destroy(maskMaterial);
            if (quad != null) Destroy(quad);
        }
    }
}
