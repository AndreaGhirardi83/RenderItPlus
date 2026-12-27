// Bounce light for Render It! Plus (screen-space diffuse global illumination). Written from scratch;
// the method is described at the top of BounceLight.shader.
//
// CommandBuffers on the city camera (legacy deferred + HDR only, as Cities: Skylines renders):
//  - CameraEvent.AfterLighting, three in a row: the reduced normals + depth; the building shapes (empty unless
//    "Real building shapes" is on); the rest of the reduced scene (last frame's radiance moved onto this frame,
//    coarser levels) and the trace of the bounce. Earlier than the next one so that the ambient occlusion, which
//    works at BeforeFinalPass, always finds this frame's result.
//  - CameraEvent.BeforeFinalPass: adds the bounce to the light buffer, unless the ambient occlusion applies it
//    itself (aoTakesShare, see below). For the debug view of all the light it also copies the light buffer.
//  - CameraEvent.BeforeImageEffectsOpaque: captures this frame's lit scene for the next frame (and draws the
//    debug view).
// Main-thread cost per frame: a few comparisons, one matrix product and a handful of Shader.SetGlobal* calls, no
// allocations. The buffers are recorded again only when the resolution or a structural option changes (the building
// shapes' one: also when the blocks of the city in view change).
//
// Accumulation over time: one option for the two effects, the ambient occlusion's "Temporal accumulation"
// (GTAOSettings.TemporalEnabled and its frame counts, read also while the occlusion itself is off). Off: no history
// texture, none of passes 17 to 19, the noise stands still, and the albedo of the surfaces on screen is worked out
// from the open light instead of last frame's result (BounceLight.shader, LastAmbient).
//
// "Real building shapes" (off by default): the buildings' low-detail models are put together on another thread
// (Extras/BuildingShapes.cs) and drawn on the reduced grid (passes 21, 11 and 12), so the trace knows where each
// building ends. Anything else on the screen keeps the depth that pass 20 estimates. Here, per frame, the blocks of
// the city in view are found, the buffer that draws them is recorded again when they change (two DrawMesh per mesh,
// the mark and the face; typically 20-80 meshes), and one finished block at most is handed to the GPU.
//
// "Sun's shadow map" (off by default): to make the sun's shadows the game also draws the scene as the sun sees it,
// with what the screen does not show. Two command buffers on the sun, which draw only while the city camera renders:
// at LightEvent.AfterShadowMap the map, then the active target, is given a name; at LightEvent.BeforeScreenspaceMask
// it is copied into a texture of ours (the game's own is recycled after the sun's pass), and the game's matrices for
// the map (known only to the GPU) are written into a 17x1 texture. The trace is then pass 16 instead of pass 6.
// GPU cost: the copy (SunMapSize^2 texels) and the rays, which are most of it.
// Per direction: one or three towards the sky (the option's quality), one towards the ground that the search did not
// reach and one for the samples that show the point a side the screen does not. A ray looks up 1 + steps places, 6
// more for every crossing looked into and 4 more when it stops on a sunlit surface.
// Not verified outside the game: that the map and its matrices are read correctly (the debug view, pass 15, shows
// it: its bright and dark parts must fall on the game's own sunlight and shadows), and that the game's own shadows
// are untouched by the second buffer, which draws into our textures in the middle of the sun's pass.
//
// The ambient occlusion (GTAO) and the bounce share the work (GTAOSettings.BounceLightActive tells it):
//  - the bounce makes the only long search for covered sky. Where it is applied the occlusion skips its wide layer
//    and keeps the small scale (its fine layer); beyond the fade, whose two distances GTAOSettings holds, the wide
//    layer stays;
//  - in its "ambient light only" mode, with none of its debug views on, the occlusion applies the whole effect: it
//    takes the bounce and the share of the ambient light at full resolution (_RIPBL_Share,
//    GTAOSettings.BounceLightForAO) and multiplies both by its own result, since what hides the sky at the small
//    scale hides the surfaces around as well. In any other case the composite here (pass 8) changes the light buffer
//    itself, so the effect also works alone;
//  - the occlusion's own estimate of the bounced light (GTAOSettings.MinAmbient, a fixed share of the ambient) is not
//    used and its contrast is 1 while the bounce is active, except on trees where the effect is off (below);
//  - on trees the effect is off while the occlusion runs with a strength of its own for trees ("AO on trees" below 1,
//    which gives it a mask of the trees; DirectX 11 only): there both layers of the occlusion act on the game's
//    ambient light, as without this effect (BounceLight.shader, TreeAt; GTAOBehaviour.TreesKeepWide). At 1 the trees
//    take the effect; with the occlusion applying it (above), without the rays through the sun's shadow map (TreeNoRays).
using UnityEngine;
using UnityEngine.Rendering;

namespace RenderIt.Extras
{
    public class BounceLight : MonoBehaviour
    {
        // Pass indices of BounceLight.shader (its SubShader): change both together, and rebuild renderitplus.bundle
        const int PassCapture = 0, PassNormal = 1, PassScene = 2, PassMipColor = 3, PassMipNormal = 4, PassMean = 5,
                  PassTrace = 6, PassBlur = 7, PassComposite = 8, PassDebug = 9, PassShare = 10, PassShape = 11, PassFacing = 12,
                  PassSunCopy = 13, PassSunData = 14, PassSunDebug = 15, PassTraceSun = 16, PassAccumulate = 17,
                  PassResolve = 18, PassDenoise = 19, PassDepths = 20, PassShapeSkin = 21, PassDebugLight = 22,
                  PassZones = 23, PassSkip = 24, PassAlbedo = 25;
        const int ExpectedPasses = 26;
        // BounceLight.shader's _RIPBL_Version: raised together when what the passes read or write changes without
        // changing their number
        const float ShaderVersion = 14f;
        // What is drawn in place of the image: nothing, the bounce light alone, all the light on a plain grey scene,
        // the sun's shadow map as read
        const int ViewOff = 0, ViewBounce = 1, ViewLight = 2, ViewSun = 3;
        // Levels of the reduced scene: the radiance has two more than the geometry (a far sample reads the average
        // radiance of an area as wide as the gap between two steps)
        const int Levels = 6, NormalLevels = 4;

        // Limit of the intensity. The bounce feeds on its own result one frame later: each round multiplies the
        // light by intensity x albedo x the share of the hemisphere that is covered. The albedo is the material's
        // own (BL_REFLECTANCE in the shader), so with the intensity at 1 or less that stays below 1; above, between
        // pale walls that close most of the view, it can pass 1, and the light then grows up to the capture's limit.
        public const float MaxIntensity = 1.5f;
        // "Occlusion strength": the power the share of the ambient light is raised to, as a part of what the surface
        // would get with nothing around it (BounceAt in the shader)
        public const float MaxOcclusion = 2f;
        // "Minimum ambient light": the part of that same light that the most covered places keep
        public const float MaxMinAmbient = 0.3f;
        public const float MinRadius = 5f, MaxRadius = 100f;

        // The radius grows with the distance from the camera, and what the search finds fades out over its last part
        const float RadiusPerKm = 6f, FalloffFraction = 0.4f;
        // Fade with distance (m): beyond FadeEnd there is no bounce and no GPU work
        const float FadeStart = 1500f, FadeEnd = 4000f;
        // Accumulation over time: the frames kept, as multiples of the occlusion's two sliders. One frame of the
        // bounce leaves blotches a few texels wide, not the occlusion's grain, and they are seen boiling unless many
        // frames are averaged (a block's light changes from one frame to the next by 0.35% with 8 frames, 0.20% with
        // 16, 0.10% with 32); with a still camera the occlusion's default of 8 already reaches the most kept. While
        // the camera moves the search finds other light as the screen shows other things, and a long history trails
        // behind that, so fewer are kept.
        const int StillHistoryFactor = 4, MovingHistoryFactor = 2, MaxHistoryFrames = 32;
        // Real building shapes: used up to this distance (further out a texel of the reduced grid is as wide as a
        // building is deep, and the bounce is fading); the blocks of the city beyond it are not drawn
        const float ShapesDistance = 2000f;
        // Sun's shadow map: side of our copy (texels; where the game's map, all cascades together, is larger, one
        // texel in two or in four is kept), and the sine of the sun's height below which it is not used; once in use
        // it stays so down to a little lower (a sun moving slowly across the limit must not switch it every frame:
        // each switch creates or frees the textures and records the buffers again)
        const int SunMapSize = 2048;
        const float MinSunSin = 0.05f, MinSunSinKeep = 0.045f;

        public static readonly string[] QualityNames =
            { "Low (1 direction x 12 steps)", "Medium (2 x 12)", "High (4 x 12, 2 x 12 far away)" };
        // The steps make the accuracy, the directions only smooth the grain: Medium is High with half the directions,
        // and in the distance the shader gives High no more than that (BL_FAR_SLICES). Low halves them once more, for
        // more grain, which the accumulation over time averages away; with half the steps instead, what lies between
        // them would be missed for good.
        static readonly int[] QualitySlices = { 1, 2, 4 };
        // 12 steps, all of them on the image (each side ends at its edge), read as many places as the 16 of a radius as
        // long as the image is high did, of which up close a third fell outside, and come closer to the true sky share.
        const int Steps = 12;
        // "Sun's shadow map": rays per direction and steps of each. A direction has three angles (BL_SUN_ANGLES in the
        // shader): one ray for each, or one ray aimed into the open sectors of the whole direction, which stands for
        // all three (the same light over the frames, fewer rays; the rays are the option's GPU cost)
        public static readonly string[] SunQualityNames =
            { "Low (1 ray x 4 steps)", "Medium (3 x 10)", "High (3 x 16)" };
        static readonly int[] SunQualityRays = { 1, 3, 3 };
        static readonly int[] SunQualitySteps = { 4, 10, 16 };

        Camera cam;
        Material mat;
        Mesh quad;
        Texture2D noise;   // the trace's sampling offsets: the ambient occlusion's blue noise (a texture of our own: the
                           // occlusion binds its copy only while it runs)
        CommandBuffer cbGeometry, cbShapes, cbTrace, cbLight, cbCapture;
        bool attached;
        // Real building shapes: the models, a triangle that faces the camera (in view space, clockwise as the
        // camera sees it: Unity's front face) and whether cbShapes holds draws
        readonly BuildingShapes shapes = new BuildingShapes();
        Mesh facingTriangle;
        bool useShapes, shapesRecorded;
        // Decided in LateUpdate: on, and the camera renders in legacy deferred + HDR; the ambient occlusion runs on
        // this camera (on, and its component active: it switches itself off when gtao.bundle is missing or does not
        // match; its settings alone are not enough); it is in "ambient light only" mode with none of its debug views
        // on, and applies the bounce and its share of the ambient light itself, in place of this effect's composite
        bool want, aoRuns, aoTakesShare;
        global::GTAO.GTAOBehaviour gtao;
        bool loggedUnsupported;
        // The game's sun while it is on (LateUpdate), and the light that carries the two buffers of the sun's shadow
        // map: the same one while the map is read, otherwise none
        Light sun, sunAttached;
        CommandBuffer cbSunMap, cbSunData;
        bool sunMapSupported, loggedSunMap;

        // Last frame's radiance and depth on the reduced grid, and the camera that rendered it
        RenderTexture prev;
        Matrix4x4 prevWorldToCamera, prevProjection;
        bool prevValid;
        // This frame's results, read by later command buffers: reduced normals + depth, bounce light + share of the
        // ambient light (and, at full resolution, the same two for the ambient occlusion: _RIPBL_Share, in Record)
        RenderTexture normals, gi;
        // Accumulation over time: the average of the frames before on the reduced grid (32-bit float: its alpha
        // holds the frames held and the share together), and the frames drawn since the trace's noise last
        // stood still (the place in the sequence of its shifts)
        RenderTexture history;
        int patternFrame;
        // Real building shapes: the first building face behind the visible surface (with its own depth and stencil; 16-bit
        // float, the one depth kept that way: it is read once per sample and half a metre at 1 km is within the
        // margin of the low-detail models), and the 1x1 answer of the facing triangle
        RenderTexture back, facing;
        // Sun's shadow map: our copy of its depths (32-bit float, as every depth here) and its matrices (17x1)
        RenderTexture sunMap, sunData;
        // The debug view of all the light: the light buffer as the final pass reads it (only while that view is on)
        RenderTexture lightAll;

        int builtW = -1, builtH = -1, builtDiv = -1, builtRows, builtView;
        bool builtSmooth, builtShare, builtShapes, builtSun, builtTemporal;
        readonly int[] levelW = new int[Levels], levelH = new int[Levels];

        static readonly int idPrev = Shader.PropertyToID("_RIPBL_Prev");
        static readonly int[] idColor =
        {
            Shader.PropertyToID("_RIPBL_Color0"), Shader.PropertyToID("_RIPBL_Color1"),
            Shader.PropertyToID("_RIPBL_Color2"), Shader.PropertyToID("_RIPBL_Color3"),
            Shader.PropertyToID("_RIPBL_Color4"), Shader.PropertyToID("_RIPBL_Color5")
        };
        static readonly int[] idNormal =
        {
            Shader.PropertyToID("_RIPBL_Normal0"), Shader.PropertyToID("_RIPBL_Normal1"),
            Shader.PropertyToID("_RIPBL_Normal2"), Shader.PropertyToID("_RIPBL_Normal3")
        };
        static readonly int idSrc = Shader.PropertyToID("_RIPBL_Src");
        static readonly int idGI = Shader.PropertyToID("_RIPBL_GI");
        static readonly int idShare = Shader.PropertyToID("_RIPBL_Share");
        static readonly int idLightAll = Shader.PropertyToID("_RIPBL_LightAll");
        static readonly int idOcclusion = Shader.PropertyToID("_RIPBL_Occlusion");
        static readonly int idMinOpen = Shader.PropertyToID("_RIPBL_MinOpen");
        static readonly int idGroundMix = Shader.PropertyToID("_RIPBL_GroundMix");
        static readonly int idGameNormals = Shader.PropertyToID("_RIPBL_GameNormals");
        static readonly int idTrees = Shader.PropertyToID("_RIPBL_Trees");
        static readonly int idSky = Shader.PropertyToID("_RIPBL_Sky");
        static readonly int idTmp = Shader.PropertyToID("_RIPBL_Tmp");
        static readonly int idMean = Shader.PropertyToID("_RIPBL_Mean");
        static readonly int idZones = Shader.PropertyToID("_RIPBL_Zones");
        static readonly int idDepths = Shader.PropertyToID("_RIPBL_Depths");
        static readonly int idAlbedo = Shader.PropertyToID("_RIPBL_Albedo");
        static readonly int idLight = Shader.PropertyToID("_RIPBL_Light");
        static readonly int idNoise = Shader.PropertyToID("_RIPBL_Noise");
        static readonly int idScreen = Shader.PropertyToID("_RIPBL_Screen");
        static readonly int idProj = Shader.PropertyToID("_RIPBL_Proj");
        static readonly int idGrid = Shader.PropertyToID("_RIPBL_Grid");
        static readonly int idSize01 = Shader.PropertyToID("_RIPBL_Size01");
        static readonly int idSize23 = Shader.PropertyToID("_RIPBL_Size23");
        static readonly int idSize45 = Shader.PropertyToID("_RIPBL_Size45");
        static readonly int idSize0 = Shader.PropertyToID("_RIPBL_Size0");
        static readonly int idSrcSize = Shader.PropertyToID("_RIPBL_SrcSize");
        static readonly int idRadius = Shader.PropertyToID("_RIPBL_Radius");
        static readonly int idApply = Shader.PropertyToID("_RIPBL_Apply");
        static readonly int idBlur = Shader.PropertyToID("_RIPBL_Blur");
        static readonly int idToPrev = Shader.PropertyToID("_RIPBL_ToPrev");
        static readonly int idToWorld = Shader.PropertyToID("_RIPBL_ToWorld");
        static readonly int idPrevProj = Shader.PropertyToID("_RIPBL_PrevProj");
        static readonly int idTemporal = Shader.PropertyToID("_RIPBL_Temporal");
        static readonly int idHistory = Shader.PropertyToID("_RIPBL_History");
        // The history and prev again, under the names by which passes 5, 6, 16, 23 and 25 read them with Load (LastAmbient)
        static readonly int idHistoryTex = Shader.PropertyToID("_RIPBL_HistoryTex");
        static readonly int idPrevTex = Shader.PropertyToID("_RIPBL_PrevTex");
        static readonly int idAcc = Shader.PropertyToID("_RIPBL_Acc");
        static readonly int idBack = Shader.PropertyToID("_RIPBL_Back");
        static readonly int idFacing = Shader.PropertyToID("_RIPBL_Facing");
        static readonly int idToView = Shader.PropertyToID("_RIPBL_ToView");
        static readonly int idSun = Shader.PropertyToID("_RIPBL_Sun");
        static readonly int idSunSrc = Shader.PropertyToID("_RIPBL_SunSrc");
        static readonly int idSunMap = Shader.PropertyToID("_RIPBL_SunMap");
        static readonly int idSunData = Shader.PropertyToID("_RIPBL_SunData");
        static readonly int idSunRays = Shader.PropertyToID("_RIPBL_SunRays");
        static readonly int idSunSize = Shader.PropertyToID("_RIPBL_SunSize");
        static readonly int idSunLight = Shader.PropertyToID("_RIPBL_SunLight");
        static readonly int idSunRef = Shader.PropertyToID("_RIPBL_SunRef");

        void Awake()
        {
            cam = GetComponent<Camera>();
        }

        void Start()
        {
            Shader shader = RenderItPlusBundle.LoadShader("Assets/RenderItPlus/BounceLight.shader");
            if (shader == null || cam == null) { enabled = false; return; }
            mat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            float version = mat.HasProperty("_RIPBL_Version") ? mat.GetFloat("_RIPBL_Version") : 1f;
            if (mat.passCount != ExpectedPasses || version != ShaderVersion)
            {
                // A renderitplus.bundle from another version would silently draw the wrong passes
                Debug.LogError("[Render It! Plus] Bounce light: renderitplus.bundle does not match the DLL (" + mat.passCount +
                               " passes, version " + version + "; expected " + ExpectedPasses + ", " + ShaderVersion +
                               "): rebuild the bundle. Bounce light disabled.");
                Destroy(mat);
                mat = null;
                enabled = false;
                return;
            }
            noise = global::GTAO.GTAOBlueNoise.Create();
            quad = ContactShadows.BuildQuad();
            facingTriangle = new Mesh { hideFlags = HideFlags.HideAndDontSave, name = "RIP_BounceLightFacing" };
            facingTriangle.vertices = new[] { new Vector3(-100f, -100f, -1f), new Vector3(-100f, 300f, -1f), new Vector3(300f, -100f, -1f) };
            facingTriangle.triangles = new[] { 0, 1, 2 };
            cbGeometry = new CommandBuffer { name = "Render It! Plus - bounce light geometry" };
            cbShapes = new CommandBuffer { name = "Render It! Plus - bounce light building shapes" };
            cbTrace = new CommandBuffer { name = "Render It! Plus - bounce light trace" };
            cbLight = new CommandBuffer { name = "Render It! Plus - bounce light" };
            cbCapture = new CommandBuffer { name = "Render It! Plus - bounce light capture" };
            cbSunMap = new CommandBuffer { name = "Render It! Plus - bounce light sun map" };
            cbSunData = new CommandBuffer { name = "Render It! Plus - bounce light sun map matrices" };
            // The copy reads the game's map texel by texel, without a sampler
            sunMapSupported = SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11;
            Shader.SetGlobalVector(idSunSize, new Vector4(SunMapSize, SunMapSize, 1f / SunMapSize, 1f / SunMapSize));
            gtao = GetComponent<global::GTAO.GTAOBehaviour>();   // added to the camera before this (Loading.cs)
        }

        // Decided outside rendering, before any OnPreCull of this frame: the ambient occlusion reads
        // GTAOSettings.BounceLightActive and BounceLightForAO in its own OnPreCull.
        void LateUpdate()
        {
            want = false;
            if (cbTrace != null)
            {
                ModConfig c = ModConfig.Instance;
                // (both sliders at 0 switch the whole effect off)
                if (c.BounceLightEnabled && (c.BounceLightIntensity > 0f || c.BounceLightOcclusion > 0f) && !MasterSwitch.Off)
                {
                    want = cam.allowHDR && cam.actualRenderingPath == RenderingPath.DeferredLighting;
                    if (!want && !loggedUnsupported)
                    {
                        Debug.LogWarning("[Render It! Plus] Bounce light needs legacy deferred + HDR (here: " +
                                         cam.actualRenderingPath + ", HDR " + cam.allowHDR + "): off.");
                        loggedUnsupported = true;
                    }
                    // A camera too small for the reduced grid draws nothing: the occlusion must know it too
                    want = want && cam.pixelWidth >= 64 && cam.pixelHeight >= 64;
                }
            }
            // The condition of GTAOBehaviour.CompositeMode for "ambient light only" (the camera is this same one)
            global::GTAO.GTAOSettings ao = global::GTAO.GTAOSettings.Instance;
            aoRuns = want && ao.Enabled && gtao != null && gtao.enabled;
            aoTakesShare = aoRuns && ao.Mode == global::GTAO.AOMode.AmbientOnly &&
                           ao.Debug == global::GTAO.DebugView.Off;
            global::GTAO.GTAOSettings.BounceLightActive = want;
            global::GTAO.GTAOSettings.BounceLightForAO = aoTakesShare;
            // The covered sky is applied up to FadeStart, whatever the intensity and its own strength, and not at all beyond
            // FadeEnd: where that covers the occlusion's own range it needs no wide layer at all
            global::GTAO.GTAOSettings.BounceLightFadeStart = FadeStart;
            global::GTAO.GTAOSettings.BounceLightFadeEnd = FadeEnd;

            // The game's sun (the light the contact shadows use), and whether its shadow map is read: the option, a
            // sun that casts shadows (and the game's shadows on) and stands above the horizon. The two buffers are
            // added to the light here, outside rendering, and only when that changes.
            sun = null;
            Light mapLight = null;
            if (want)
            {
                DayNightProperties dnp = DayNightProperties.instance;
                Light light = dnp != null ? dnp.sunLightSource : null;
                if (light != null && light.isActiveAndEnabled)
                {
                    sun = light;
                    if (ModConfig.Instance.BounceLightSunMap && light.shadows != LightShadows.None &&
                        QualitySettings.shadows != ShadowQuality.Disable && QualitySettings.shadowDistance > 0f &&
                        -light.transform.forward.y > (light == sunAttached ? MinSunSinKeep : MinSunSin))
                    {
                        if (sunMapSupported) mapLight = light;
                        else if (!loggedSunMap)
                        {
                            Debug.LogWarning("[Render It! Plus] Bounce light: the sun's shadow map needs Direct3D 11 (here: " +
                                             SystemInfo.graphicsDeviceType + "): not used.");
                            loggedSunMap = true;
                        }
                    }
                }
            }
            AttachSun(mapLight);
            if (!want) Detach();
        }

        // The sun's shadow map: the two buffers on the light that casts it (null = none), and our two textures
        void AttachSun(Light light)
        {
            // (A light that was destroyed compares equal to null: its buffers went with it, the textures did not)
            if (light == sunAttached && (light != null || (object)sunAttached == null)) return;
            if (sunAttached != null)
            {
                sunAttached.RemoveCommandBuffer(LightEvent.AfterShadowMap, cbSunMap);
                sunAttached.RemoveCommandBuffer(LightEvent.BeforeScreenspaceMask, cbSunData);
            }
            sunAttached = light;
            if (light == null)
            {
                Release(ref sunMap);
                Release(ref sunData);
                return;
            }
            Ensure(ref sunMap, SunMapSize, SunMapSize, RenderTextureFormat.RFloat, "RIP_BounceLightSunMap", idSunMap);
            Ensure(ref sunData, 17, 1, RenderTextureFormat.ARGBFloat, "RIP_BounceLightSunData", idSunData);
            // When the game has drawn the map it is the active target: named, nothing else. When the game is about to
            // collect the sun's shadows the map is still at hand and its matrices are set: pass 13 copies the first,
            // pass 14 writes the matrices down (and asks the map for its size). The render target changes at that one
            // event only, and the game sets its own after it.
            cbSunMap.Clear();
            cbSunMap.SetGlobalTexture(idSunSrc, BuiltinRenderTextureType.CurrentActive);
            cbSunData.Clear();
            cbSunData.SetRenderTarget(sunMap);
            cbSunData.DrawMesh(quad, Matrix4x4.identity, mat, 0, PassSunCopy);
            cbSunData.SetRenderTarget(sunData);
            cbSunData.DrawMesh(quad, Matrix4x4.identity, mat, 0, PassSunData);
            light.AddCommandBuffer(LightEvent.AfterShadowMap, cbSunMap);
            light.AddCommandBuffer(LightEvent.BeforeScreenspaceMask, cbSunData);
            if (!loggedSunMap)
            {
                Debug.Log("[Render It! Plus] Bounce light: reading the sun's shadow map of " + light.name + " (cascades: " +
                          QualitySettings.shadowCascades + ", projection: " + QualitySettings.shadowProjection +
                          ", shadow distance: " + QualitySettings.shadowDistance.ToString("0") + " m, shadow strength: " +
                          light.shadowStrength.ToString("0.00") + ").");
                loggedSunMap = true;
            }
        }

        // Where cascade c of count ends, as a share of the shadow distance (Unity's quality settings)
        static float CascadeEnd(int c, int count)
        {
            if (c + 1 >= count) return 1f;
            if (count == 2) return QualitySettings.shadowCascade2Split;
            Vector3 split = QualitySettings.shadowCascade4Split;
            return c == 0 ? split.x : (c == 1 ? split.y : split.z);
        }

        void OnPreCull()
        {
            if (!want) return;
            ModConfig c = ModConfig.Instance;
            int w = cam.pixelWidth, h = cam.pixelHeight;
            if (w < 64 || h < 64) { Detach(); return; }

            // Dynamic resolution renders the city into a target larger than the screen; the reduced grid stays tied
            // to the screen (as the ambient occlusion does), so cost and look do not change with the factor.
            RenderTexture rt = cam.targetTexture;
            int rows = CameraUtils.RowsPerColumn;
            float renderPerScreen = rt != null ? Mathf.Max((float)rt.height / (Mathf.Max(Screen.height, 1) * rows), 1f) : 1f;
            int div = (c.BounceLightHalfResolution ? 2 : 4) * Mathf.Max(Mathf.RoundToInt(renderPerScreen), 1);

            // Real building shapes: the thread runs only while the option is on; no city, or a failure: pass 20's estimate
            useShapes = c.BounceLightShapes && shapes.Start() && shapes.Update();
            if (!useShapes) shapes.Stop();

            // One debug view at a time: the sun's shadow map before all the light, all the light before the bounce alone
            int view = c.BounceLightSunMap && c.BounceLightSunDebug ? ViewSun
                     : c.BounceLightDebugLight ? ViewLight
                     : c.BounceLightDebug ? ViewBounce : ViewOff;
            // While the sun's shadow map is read (decided in LateUpdate) the trace is the pass that uses it
            bool sunRays = sunAttached != null;
            // One option for the two effects: the ambient occlusion's own, whether it runs or not
            global::GTAO.GTAOSettings ao = global::GTAO.GTAOSettings.Instance;
            bool temporal = ao.TemporalEnabled;
            if (w != builtW || h != builtH || div != builtDiv || rows != builtRows || c.BounceLightSmooth != builtSmooth || view != builtView ||
                aoTakesShare != builtShare || useShapes != builtShapes || sunRays != builtSun || temporal != builtTemporal)
                Record(w, h, div, rows, c.BounceLightSmooth, view, aoTakesShare, useShapes, sunRays, temporal);
            // The capture is lost with the device (Alt+Tab, resolution change): start again from "unknown". The
            // history counts only where the capture holds a depth, so it starts again with it.
            if (!prev.IsCreated()) { prev.Create(); ClearPrev(); }
            if (history != null && !history.IsCreated()) { history.Create(); Clear(history); }

            Matrix4x4 projection = cam.projectionMatrix, worldToCamera = cam.worldToCameraMatrix;
            SetGlobals(c, ao, w, h, div, rows, projection, worldToCamera);
            if (useShapes && (shapes.Cull(worldToCamera, cam.transform.position, projection.m00, projection.m11, ShapesDistance) || !shapesRecorded))
                RecordShapes();

            if (!attached)
            {
                cam.AddCommandBuffer(CameraEvent.AfterLighting, cbGeometry);
                cam.AddCommandBuffer(CameraEvent.AfterLighting, cbShapes);
                cam.AddCommandBuffer(CameraEvent.AfterLighting, cbTrace);
                cam.AddCommandBuffer(CameraEvent.BeforeFinalPass, cbLight);
                cam.AddCommandBuffer(CameraEvent.BeforeImageEffectsOpaque, cbCapture);
                attached = true;
            }
            else if (view == ViewLight)
            {
                // The copy of the light buffer must come after whatever else changes it at this event (the ambient
                // occlusion in its "ambient light only" mode, which adds its own buffer whenever it is switched):
                // while that view is on, this buffer goes back to the end of the event every frame
                cam.RemoveCommandBuffer(CameraEvent.BeforeFinalPass, cbLight);
                cam.AddCommandBuffer(CameraEvent.BeforeFinalPass, cbLight);
            }
        }

        // The blocks of the city in view (the last BuildingShapes.Cull), drawn after the reduced normals (passes 21
        // and 11 read their depth) and before the trace. Record empties the buffer whenever the shapes start or stop.
        void RecordShapes()
        {
            cbShapes.Clear();
            shapesRecorded = true;
            cbShapes.SetRenderTarget(facing);
            cbShapes.DrawMesh(facingTriangle, Matrix4x4.identity, mat, 0, PassFacing);
            cbShapes.SetRenderTarget(back);
            cbShapes.ClearRenderTarget(true, true, Color.clear);
            // (the stencil is cleared to 0 with the depth; the mark of every model first, then the faces)
            shapes.Record(cbShapes, mat, PassShapeSkin);
            shapes.Record(cbShapes, mat, PassShape);
        }

        // div: columns per level-0 texel; rows: rows of pixels per column (the texels are square)
        void Record(int w, int h, int div, int rows, bool smooth, int view, bool forAO, bool withShapes, bool withSun, bool temporal)
        {
            levelW[0] = (w + div - 1) / div;
            levelH[0] = (h + div * rows - 1) / (div * rows);
            for (int l = 1; l < Levels; l++)
            {
                levelW[l] = (levelW[l - 1] + 1) / 2;
                levelH[l] = (levelH[l - 1] + 1) / 2;
            }
            // Whatever holds a depth is 32-bit float (except back, see its field, and the coarser levels of the normals,
            // whose texels are wider than the error): the positions rebuilt from it must not be quantised
            if (Ensure(ref prev, levelW[0], levelH[0], RenderTextureFormat.ARGBFloat, "RIP_BounceLightPrev", idPrev, 0, idPrevTex))
                ClearPrev();
            Ensure(ref normals, levelW[0], levelH[0], RenderTextureFormat.ARGBFloat, "RIP_BounceLightNormals", idNormal[0]);
            Ensure(ref gi, levelW[0], levelH[0], RenderTextureFormat.ARGBHalf, "RIP_BounceLight", idGI, 24);
            // A new history holds no frame: every texel starts from the frame that is drawn next
            if (!temporal)
            {
                Release(ref history);
                // (bound to a live texture while the passes run; not read while _RIPBL_Temporal.x = 0)
                Shader.SetGlobalTexture(idHistoryTex, Texture2D.blackTexture);
            }
            else if (Ensure(ref history, levelW[0], levelH[0], RenderTextureFormat.ARGBFloat, "RIP_BounceLightHistory",
                            idHistory, 0, idHistoryTex))
                Clear(history);
            if (view == ViewLight) Ensure(ref lightAll, w, h, RenderTextureFormat.ARGBHalf, "RIP_BounceLightAll", idLightAll);
            else Release(ref lightAll);
            if (withShapes)
            {
                Ensure(ref back, levelW[0], levelH[0], RenderTextureFormat.ARGBHalf, "RIP_BounceLightBack", idBack, 24);
                Ensure(ref facing, 1, 1, RenderTextureFormat.ARGB32, "RIP_BounceLightFacing", idFacing);
            }
            else
            {
                Release(ref back);
                Release(ref facing);
            }
            // The shapes' buffer names those two textures: emptied here, recorded again by OnPreCull while they exist
            cbShapes.Clear();
            shapesRecorded = false;

            // Level 0: normals + depth first (the building shapes and the radiance pass read them), then last
            // frame's radiance moved onto this frame
            cbGeometry.Clear();
            cbGeometry.SetRenderTarget(normals);
            cbGeometry.DrawMesh(quad, Matrix4x4.identity, mat, 0, PassNormal);

            cbTrace.Clear();
            // This frame's direct light, as the lighting pass has just left it (nothing of ours is in it yet):
            // with last frame's radiance it gives the albedo of the surfaces on screen (passes 5, 23, 25, 6 and 16)
            cbTrace.SetGlobalTexture(idLight, BuiltinRenderTextureType.PrepassLight);
            cbTrace.SetGlobalTexture(idNoise, noise);
            cbTrace.GetTemporaryRT(idColor[0], levelW[0], levelH[0], 0, FilterMode.Point, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            Draw(idColor[0], PassScene);
            for (int l = 1; l < Levels; l++)
            {
                cbTrace.SetGlobalVector(idSrcSize, new Vector4(1f / levelW[l - 1], 1f / levelH[l - 1], 0f, 0f));
                cbTrace.GetTemporaryRT(idColor[l], levelW[l], levelH[l], 0, FilterMode.Point, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
                cbTrace.SetGlobalTexture(idSrc, idColor[l - 1]);
                Draw(idColor[l], PassMipColor);
                if (l >= NormalLevels) continue;
                cbTrace.GetTemporaryRT(idNormal[l], levelW[l], levelH[l], 0, FilterMode.Point, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
                cbTrace.SetGlobalTexture(idSrc, l == 1 ? (RenderTargetIdentifier)normals : idNormal[l - 1]);
                Draw(idNormal[l], PassMipNormal);
            }
            // What the surfaces on screen send, for what the screen does not show: the whole screen's (6x1), then
            // zone by zone (6 tiles of 16x9, read bilinear: BL_ZONES_X/Y in the shader), a zone with few surfaces
            // leaning on the whole screen's
            cbTrace.GetTemporaryRT(idMean, 6, 1, 0, FilterMode.Point, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            Draw(idMean, PassMean);
            cbTrace.GetTemporaryRT(idZones, 6 * 16, 9, 0, FilterMode.Bilinear, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            Draw(idZones, PassZones);
            // How deep the trace takes each object to be
            cbTrace.GetTemporaryRT(idDepths, levelW[0], levelH[0], 0, FilterMode.Point, RenderTextureFormat.RHalf, RenderTextureReadWrite.Linear);
            Draw(idDepths, PassDepths);
            // The albedo of what is on screen, for the surfaces that the trace knows only another side of
            cbTrace.GetTemporaryRT(idAlbedo, levelW[0], levelH[0], 0, FilterMode.Point, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            Draw(idAlbedo, PassAlbedo);

            // The texels with nothing to search (sky, far away, trees) are written and marked in the stencil first, so that
            // the trace runs on the others only
            cbTrace.SetRenderTarget(gi);
            cbTrace.ClearRenderTarget(true, false, Color.clear);
            cbTrace.DrawMesh(quad, Matrix4x4.identity, mat, 0, PassSkip);
            Draw(gi, withSun ? PassTraceSun : PassTrace);
            cbTrace.GetTemporaryRT(idTmp, levelW[0], levelH[0], 0, FilterMode.Point, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            Blur(PassBlur, 1f, 1f, 0.5f);     // 4x4 average: most of the grain of the trace
            if (temporal)
            {
                // The blurred frame joins the history; the average is kept for the next frame and handed on, in
                // gi, as the passes below and the other buffers read it
                cbTrace.GetTemporaryRT(idAcc, levelW[0], levelH[0], 0, FilterMode.Point, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
                cbTrace.SetGlobalTexture(idSrc, gi);
                Draw(idAcc, PassAccumulate);
                cbTrace.Blit(idAcc, history);
                cbTrace.SetGlobalTexture(idSrc, idAcc);
                Draw(gi, PassResolve);
                cbTrace.ReleaseTemporaryRT(idAcc);        // (the blur below sets its own source)
            }
            if (smooth) Blur(PassBlur, 2f, 0.5f, 0f);   // wider and smoother
            // The widest: what is left of one frame's grain. With the accumulation it fades, texel by texel, with the
            // frames held (the history already holds this frame's count), so it can be wider: on what has just come
            // into view an even light looks better than the blotches of one frame. Without the accumulation that
            // width would flatten the light for good.
            if (temporal) Blur(PassDenoise, 4f, 1f, 0.5f);
            else Blur(PassBlur, 4f, 0.5f, 0f);
            if (forAO)
            {
                // The bounce and the share at full resolution, for the occlusion to apply in its "ambient light only"
                // mode, read at the pixels' centres. Temporary: once released (cbCapture) the camera's image effects
                // reuse its memory, and find it with the filter they expect.
                cbTrace.GetTemporaryRT(idShare, w, h, 0, FilterMode.Bilinear, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
                Draw(idShare, PassShare);
            }

            cbTrace.ReleaseTemporaryRT(idTmp);
            cbTrace.ReleaseTemporaryRT(idMean);
            cbTrace.ReleaseTemporaryRT(idZones);
            cbTrace.ReleaseTemporaryRT(idDepths);
            cbTrace.ReleaseTemporaryRT(idAlbedo);
            for (int l = 0; l < Levels; l++)
            {
                cbTrace.ReleaseTemporaryRT(idColor[l]);
                if (l > 0 && l < NormalLevels) cbTrace.ReleaseTemporaryRT(idNormal[l]);
            }
            cbTrace.SetRenderTarget(BuiltinRenderTextureType.PrepassLight);   // as the lighting pass left it

            cbLight.Clear();
            if (!forAO)
            {
                cbLight.SetRenderTarget(BuiltinRenderTextureType.PrepassLight);
                cbLight.DrawMesh(quad, Matrix4x4.identity, mat, 0, PassComposite);
            }
            if (view == ViewLight) cbLight.Blit(BuiltinRenderTextureType.PrepassLight, lightAll);
            if (!forAO || view == ViewLight)
                cbLight.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);   // leave the final pass its own target

            cbCapture.Clear();
            if (forAO) cbCapture.ReleaseTemporaryRT(idShare);   // (read by the occlusion at BeforeFinalPass, the last time)
            cbCapture.Blit(BuiltinRenderTextureType.CameraTarget, prev, mat, PassCapture);
            cbCapture.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            // After the capture: not fed back
            if (view != ViewOff)
                cbCapture.DrawMesh(quad, Matrix4x4.identity, mat, 0, view == ViewSun ? PassSunDebug : view == ViewLight ? PassDebugLight : PassDebug);

            builtW = w;
            builtH = h;
            builtDiv = div;
            builtRows = rows;
            builtSmooth = smooth;
            builtView = view;
            builtShare = forAO;
            builtShapes = withShapes;
            builtSun = withSun;
            builtTemporal = temporal;
        }

        void Draw(RenderTargetIdentifier target, int pass)
        {
            cbTrace.SetRenderTarget(target);
            cbTrace.DrawMesh(quad, Matrix4x4.identity, mat, 0, pass);
        }

        // Horizontal then vertical: step = distance between taps (texels), w1 / w2 = weights of the taps at +-1 / +-2
        void Blur(int pass, float step, float w1, float w2)
        {
            cbTrace.SetGlobalTexture(idSrc, gi);
            cbTrace.SetGlobalVector(idBlur, new Vector4(step, 0f, w1, w2));
            Draw(idTmp, pass);
            cbTrace.SetGlobalTexture(idSrc, idTmp);
            cbTrace.SetGlobalVector(idBlur, new Vector4(0f, step, w1, w2));
            Draw(gi, pass);
        }

        void SetGlobals(ModConfig c, global::GTAO.GTAOSettings ao, int w, int h, int div, int rows, Matrix4x4 p, Matrix4x4 worldToCamera)
        {
            // Without a capture from the previous frame (first frame, after a pause) the matrices do not matter:
            // the capture is empty and every radiance is "unknown".
            if (!prevValid) { prevWorldToCamera = worldToCamera; prevProjection = p; }
            Matrix4x4 cameraToWorld = cam.cameraToWorldMatrix;
            // A still camera (Unity calls two matrices equal when each of their columns differs by less than 1e-5:
            // a slower drift is stillness too): the identity itself, because the product of two matrices with
            // translations of kilometres is off by up to a millimetre, which would move the history by a fraction
            // of a texel every frame (and, with or without the accumulation, the capture of the frame before).
            // The projection's shift within a pixel (anti-aliasing) is not a movement.
            bool moved = worldToCamera != prevWorldToCamera || p.m00 != prevProjection.m00 || p.m11 != prevProjection.m11;
            Shader.SetGlobalMatrix(idToPrev, moved ? prevWorldToCamera * cameraToWorld : Matrix4x4.identity);
            // Accumulation over time: the most frames a texel averages and this frame's shift of the trace's noise,
            // three well-spread sequences (R3; the count wraps, so the products stay precise). A moving camera
            // without "Keep accumulating while moving": this frame alone, and the noise stands still.
            if (builtTemporal)
            {
                bool accumulate = !moved || ao.TemporalWhileMoving;
                int frames = !accumulate ? 1 : Mathf.Clamp(moved ? ao.TemporalMovingFrames * MovingHistoryFactor
                                                                 : ao.TemporalFrames * StillHistoryFactor, 2, MaxHistoryFrames);
                patternFrame = accumulate && prevValid ? (patternFrame + 1) % 4096 : 0;
                Shader.SetGlobalVector(idTemporal, new Vector4(1f / frames, Mathf.Repeat(patternFrame * 0.8191725f, 1f),
                                                               Mathf.Repeat(patternFrame * 0.6710436f, 1f),
                                                               Mathf.Repeat(patternFrame * 0.5497005f, 1f)));
            }
            else Shader.SetGlobalVector(idTemporal, Vector4.zero);
            Shader.SetGlobalMatrix(idToWorld, cameraToWorld);
            Shader.SetGlobalVector(idPrevProj, new Vector4(prevProjection.m00, prevProjection.m11, prevProjection.m02, prevProjection.m12));
            prevWorldToCamera = worldToCamera;
            prevProjection = p;
            prevValid = true;

            int q = Mathf.Clamp(c.BounceLightQuality, 0, QualitySlices.Length - 1);
            // The ambient light itself (the _GTAO_SH* globals), also when the occlusion does not need it, and what
            // it gives a surface facing up (part of the capture's limit)
            global::GTAO.GTAOBehaviour.UpdateAmbientSH();
            Color sky = global::GTAO.GTAOBehaviour.AmbientUp;
            Shader.SetGlobalVector(idSky, new Vector4(sky.r, sky.g, sky.b, 0f));

            Shader.SetGlobalVector(idScreen, new Vector4(1f / w, 1f / h, w, h));
            Shader.SetGlobalVector(idProj, new Vector4(1f / p.m00, 1f / p.m11, p.m02, p.m12));
            Shader.SetGlobalVector(idGrid, new Vector4(div, 0.5f * h * p.m11 / rows, QualitySlices[q], Steps));
            Shader.SetGlobalVector(idSize01, new Vector4(1f / levelW[0], 1f / levelH[0], 1f / levelW[1], 1f / levelH[1]));
            Shader.SetGlobalVector(idSize23, new Vector4(1f / levelW[2], 1f / levelH[2], 1f / levelW[3], 1f / levelH[3]));
            Shader.SetGlobalVector(idSize45, new Vector4(1f / levelW[4], 1f / levelH[4], 1f / levelW[5], 1f / levelH[5]));
            Shader.SetGlobalVector(idSize0, new Vector4(levelW[0], levelH[0], div, div * rows));
            Shader.SetGlobalVector(idRadius, new Vector4(Mathf.Clamp(c.BounceLightRadius, MinRadius, MaxRadius), RadiusPerKm / 1000f,
                                                         1f / FalloffFraction, 0f));
            Shader.SetGlobalFloat(idOcclusion, Mathf.Clamp(c.BounceLightOcclusion, 0f, MaxOcclusion));
            Shader.SetGlobalFloat(idMinOpen, Mathf.Clamp(c.BounceLightMinAmbient, 0f, MaxMinAmbient));
            Shader.SetGlobalFloat(idGroundMix, Mathf.Clamp01(c.BounceLightGroundColor));
            // Where the occlusion runs with a strength of its own for trees (GTAOBehaviour.UseTrees: its mask of the
            // trees and _GTAO_Trees are then set) the effect is off on trees (BounceLight.shader, TreeAt; DirectX 11
            // only)
            bool aoTrees = aoRuns && global::GTAO.GTAOSettings.Instance.TreeIntensity < 0.999f;
            // At 1 the trees take the effect, without the rays through the sun's shadow map (TreeNoRays), where the
            // occlusion copies the game's normals for its "ambient light only" mode; without that copy, with them.
            Shader.SetGlobalFloat(idTrees, aoTrees ? 1f : aoTakesShare ? -1f : 0f);
            // The game's normals, for the curved surfaces (BounceLight.shader, SmoothNormal): copied by the occlusion
            // for its "ambient light only" mode and for its mask of the trees (GTAOBehaviour.NeedGameNormals)
            Shader.SetGlobalFloat(idGameNormals, aoTakesShare || aoTrees ? 1f : 0f);
            // y: what the sun's shadows let through (1 - its shadow strength): a surface in a shadow still holds that
            // much of the sun in the light buffer, and Gather tells the shade by it. 0 where no shadow is drawn
            // (no sun, its shadows off, shadows off in the quality settings, as for the shadow map above): nothing
            // facing the sun is then in a shadow, and the shade is only what the sun does not reach at all
            bool sunShadows = sun != null && sun.shadows != LightShadows.None
                              && QualitySettings.shadows != ShadowQuality.Disable && QualitySettings.shadowDistance > 0f;
            Shader.SetGlobalVector(idApply, new Vector4(Mathf.Clamp(c.BounceLightIntensity, 0f, MaxIntensity),
                                                        sunShadows ? 1f - Mathf.Clamp01(sun.shadowStrength) : 0f,
                                                        FadeStart, FadeEnd));

            // The sun's direction (zero without a sun). A face the screen does not show gets the sun's light only if
            // turned towards it. Sun's shadow map: the direction the map is seen along.
            bool sunRays = sunAttached != null;
            Vector3 toSun = sun != null ? worldToCamera.MultiplyVector(-sun.transform.forward) : Vector3.zero;
            Shader.SetGlobalMatrix(idToView, worldToCamera);
            Shader.SetGlobalVector(idSun, new Vector4(toSun.x, toSun.y, toSun.z, useShapes ? ShapesDistance : 0f));

            // Sun's shadow map. The game draws 1, 2 or 4 cascades into one map (whole, two tiles side by side, 2 x 2
            // tiles). The stamp tells the trace that the matrices it finds were written during this frame (pass 14
            // also needs this frame's _RIPBL_ToWorld and _RIPBL_Sun, set above); a whole number that a float holds
            // exactly. x goes back to 0 in OnPostRender: the map is copied for this camera only.
            int cascades = Mathf.Clamp(QualitySettings.shadowCascades, 1, 4);
            int sunQuality = Mathf.Clamp(c.BounceLightSunQuality, 0, SunQualitySteps.Length - 1);
            Shader.SetGlobalVector(idSunRays, new Vector4(sunRays ? SunQualityRays[sunQuality] : 0f, (Time.frameCount & 0xFFFFFF) + 1,
                                                          cascades > 1 ? 0.5f : 1f, cascades > 2 ? 0.5f : 1f));
            // The sun on a surface that faces it, as the light buffer has it (Unity multiplies colour and intensity
            // before the conversion): the sun's part of the capture's limit, and the light of the surfaces found
            // through the sun's shadow map. No sun: black.
            Color sunLight = Color.black;
            if (sun != null)
            {
                sunLight = sun.color * sun.intensity;
                if (QualitySettings.activeColorSpace == ColorSpace.Linear) sunLight = sunLight.linear;
            }
            Shader.SetGlobalVector(idSunLight, new Vector4(sunLight.r, sunLight.g, sunLight.b, SunQualitySteps[sunQuality]));
            if (sunRays)
            {
                // A point inside each cascade, for pass 14: on the camera's axis, in the middle of the cascade's range
                // of distances
                float reach = Mathf.Min(QualitySettings.shadowDistance, cam.farClipPlane);
                Vector3 position = cam.transform.position, forward = cam.transform.forward;
                Matrix4x4 inside = Matrix4x4.zero;
                float start = 0f;
                for (int i = 0; i < cascades; i++)
                {
                    float end = CascadeEnd(i, cascades);
                    Vector3 point = position + forward * (reach * 0.5f * (start + end));
                    inside.SetRow(i, new Vector4(point.x, point.y, point.z, 1f));
                    start = end;
                }
                Shader.SetGlobalMatrix(idSunRef, inside);
            }
        }

        // A point-sampled texture of the given size and format (depth = bits of its own depth buffer, 0 = none), bound
        // to its shader name (and to idLoad, if not -1: a second name for it, which the shader reads by position).
        // True when it was (re)created.
        static bool Ensure(ref RenderTexture rt, int w, int h, RenderTextureFormat format, string name, int id,
                           int depth = 0, int idLoad = -1)
        {
            if (rt != null && rt.width == w && rt.height == h && rt.format == format) return false;
            Release(ref rt);
            rt = new RenderTexture(w, h, depth, format, RenderTextureReadWrite.Linear)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave,
                name = name
            };
            rt.Create();
            Shader.SetGlobalTexture(id, rt);
            if (idLoad != -1) Shader.SetGlobalTexture(idLoad, rt);
            return true;
        }

        static void Release(ref RenderTexture rt)
        {
            if (rt == null) return;
            rt.Release();
            Destroy(rt);
            rt = null;
        }

        // Depth 0 in alpha = nothing captured: every radiance is "unknown" until the next capture
        void ClearPrev()
        {
            Clear(prev);
            prevValid = false;
        }

        static void Clear(RenderTexture rt)
        {
            RenderTexture active = RenderTexture.active;
            RenderTexture.active = rt;
            GL.Clear(false, true, Color.clear);
            RenderTexture.active = active;
        }

        void ReleaseTextures()
        {
            Release(ref prev);
            Release(ref normals);
            Release(ref gi);
            Release(ref history);
            Release(ref back);
            Release(ref facing);
            Release(ref lightAll);
            prevValid = false;
        }

        void Detach()
        {
            if (!attached) return;
            if (cam != null)
            {
                cam.RemoveCommandBuffer(CameraEvent.AfterLighting, cbGeometry);
                cam.RemoveCommandBuffer(CameraEvent.AfterLighting, cbShapes);
                cam.RemoveCommandBuffer(CameraEvent.AfterLighting, cbTrace);
                cam.RemoveCommandBuffer(CameraEvent.BeforeFinalPass, cbLight);
                cam.RemoveCommandBuffer(CameraEvent.BeforeImageEffectsOpaque, cbCapture);
            }
            attached = false;
            // The capture goes stale while detached: free the textures (and the building shapes), and record the
            // buffers again when switched back on
            shapes.Stop();
            ReleaseTextures();
            builtW = -1;
        }

        // Another camera that draws the sun's shadows runs the sun's buffers too: they draw nothing for it
        void OnPostRender()
        {
            if (sunAttached != null) Shader.SetGlobalVector(idSunRays, Vector4.zero);
        }

        void OnDisable()
        {
            Detach();
            if (cbSunMap != null) AttachSun(null);
            sun = null;
            shapes.Stop();
            ReleaseTextures();
            want = aoRuns = aoTakesShare = false;
            global::GTAO.GTAOSettings.BounceLightActive = false;
            global::GTAO.GTAOSettings.BounceLightForAO = false;
        }

        void OnDestroy()
        {
            // OnDisable has already detached the command buffers and released the textures
            if (cbGeometry != null) cbGeometry.Release();
            if (cbShapes != null) cbShapes.Release();
            if (cbTrace != null) cbTrace.Release();
            if (cbLight != null) cbLight.Release();
            if (cbCapture != null) cbCapture.Release();
            if (cbSunMap != null) cbSunMap.Release();
            if (cbSunData != null) cbSunData.Release();
            if (mat != null) Destroy(mat);
            if (quad != null) Destroy(quad);
            if (noise != null) Destroy(noise);
            if (facingTriangle != null) Destroy(facingTriangle);
        }
    }
}
