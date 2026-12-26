using UnityEngine;
using UnityEngine.Rendering;

namespace GTAO
{
    // Attach to the game camera.
    //
    // Main-thread cost per frame: a few comparisons and a handful of Shader.SetGlobal* calls, 0 allocations.
    // The CommandBuffer (a few full-screen draws, all on the GPU) is rebuilt only when the settings,
    // the resolution or the rendering path change. It does not use Unity's DepthNormals texture: the AO's
    // normals are reconstructed from depth. In legacy deferred (Cities: Skylines) the game's normal buffer is
    // copied once per frame on the GPU, for the ambient light's direction and the tree mask.
    public class GTAOBehaviour : MonoBehaviour
    {
        // Pass indices of GTAO.shader (see its header): change both together, and rebuild gtao.bundle
        const int PassGTAO = 0, PassBlurH = 1, PassBlurV = 2, PassMultiply = 3, PassDebugAO = 4, PassDebugNormals = 5,
                  PassDepthHalf = 6, PassDebugTrees = 7, PassAccumulate = 8, PassWidth = 9, PassDebugThin = 10,
                  PassMipDown = 11, PassAmbientLegacy = 12;
        const int ExpectedPasses = 13;
        // GTAO.shader's _GTAO_Version: raise both together when what C# sends changes (2 = blue-noise texture,
        // 3 = _GTAO_Bounce, set by Render It! Plus while its bounce light is active, 4 = reprojected accumulation,
        // 5 = _RIPBL_Sky and the bounce light's share in RG for the legacy ambient pass (G = how much of the ambient
        // light is the open sky's alone),
        // 6 = blur strength in _GTAO_Apply2.z and the frame count in the blur: an older DLL would send 0 = blur
        // only restarted pixels, 7 = _GTAO_Apply2.w for the ambient check view, 8 = _GTAO_Detail2.w, wide layer only
        // where the bounce light is not fully applied: an older shader would compute it everywhere and darken twice;
        // 9 = _GTAO_Detail2.w = 2, no wide layer anywhere: its depth levels are no longer drawn,
        // 10 = the bounce light's texture holds the bounce in RGB and its share in A, and the legacy ambient pass
        // adds the bounce itself, multiplied by the AO; the bounce's distance fade comes in _GTAO_BounceFade,
        // 11 = normal maps in the ambient light by a normal rebuilt from the depth, in use for one day only,
        // 12 = the same by _GTAO_FlatAmbient, the colour that the final pass adds everywhere: see OnPreRender,
        // 13 = _GTAO_TreeWide, the wide layer on the trees that the bounce light leaves to this AO: see TreesKeepWide,
        // 14 = _GTAO_Lod.w, rows of pixels per column: the lengths in pixels are counted in columns,
        // 15 = the bounce light's share is -1 where that effect is off (trees, gaps between them))
        const float ShaderVersion = 15f;
        // Composite: multiply the scene colour (fallback), or subtract from the ambient light (legacy deferred + HDR)
        const int CompMultiply = 0, CompAmbientLegacy = 1;

        Camera cam;
        Material mat;
        Mesh quad;
        Texture2D blueNoise;   // sampling offsets (GTAOBlueNoise)
        CommandBuffer cb;

        // Copy of the game normals (legacy deferred) before lighting: 1 blit, no scene draw calls
        CommandBuffer cbNormals;
        RenderTexture normalsRT;
        bool normalsAttached;
        bool loggedNormals;

        bool attached;
        CameraEvent attachedEvent;

        int builtW = -1, builtH = -1, builtVersion = -1, builtDiv = -1, builtRows = -1;
        // Dynamic resolution renders the city into a target larger than the screen. The AO works at screen
        // resolution anyway (a higher factor is for anti-aliasing, not for a finer AO): AO block size and the
        // pixel limits are scaled by render columns per screen column, so cost and look do not change with it.
        float renderPerScreen = 1f;
        int aoDiv = 1;
        int rows = 1;   // GTAOSettings.RowsPerColumn, read once per frame
        int builtAmbient = -1;
        // "Normal-map relief in the ambient light" (OnPreRender). flatSent is true at first: a global outlives this
        // component (another camera, a reloaded city), so the first frame clears it if the option is off
        bool ambientReplaced, flatSent = true;
        // True from OnPreCull on, in the frames in which the final pass adds the sky's colour everywhere (also read by
        // Render It! Plus's Extras/MarkingPaint.cs)
        public static bool FlatAmbient { get; private set; }
        Color realEquator, realGround;
        bool builtNoWide;   // recorded without the wide layer's depth levels (NoWide)
        bool treesWide;     // the bounce light is on but leaves the trees to this AO's wide layer (TreesKeepWide)
        int aoW, aoH;
        int d1W, d1H, d2W, d2H;   // linear depth at 1/2 and 1/4 resolution
        int m3W, m3H, m4W, m4H, m5W, m5H;   // coarser levels 1/8, 1/16, 1/32

        // Temporal accumulation: persistent history at AO resolution, and the previous frame's camera
        RenderTexture history;
        int stillFrames;
        Vector3 lastCamPos;
        Quaternion lastCamRot;
        float lastCamFov;
        bool resetTemporal = true;
        int reattach;      // frames in which the command buffer is attached anew (OnPreCull)
        bool lastBounce;   // GTAOSettings.BounceLightActive last frame: the wide layer changes meaning with it
        int lastTemporalFrame = -1;
        // Camera of the frame the history was written with, for the reprojection
        Matrix4x4 prevWorldToCamera, prevProjection;
        bool prevValid, movedThisFrame;

        bool loggedFallback, loggedCheckFallback;
        RenderingPath loggedPath = (RenderingPath)(-1);

        int idAO, idTmp, idScreen, idAOSize, idProj, idRadius, idSampling, idApply, idApply2,
            idGameNormals, idDepth1, idDepthSize, idLod, idTrees, idTreeWide, idDetail, idDetail2, idTemporal, idHistory, idAcc, idUpView, idWidth, idThin,
            idMip3, idMip4, idMip5, idMipSize, idMipSize5, idMipSrc, idMipSrcSize, idBlueNoise, idToPrev, idPrevProj;

        void Awake()
        {
            cam = GetComponent<Camera>();
            GTAOSettings.Instance.Debug = DebugView.Off;   // a debug view left on in the last city does not carry over
            var shader = GTAOModule.LoadShader();
            if (shader == null) { enabled = false; return; }

            mat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            float version = mat.HasProperty("_GTAO_Version") ? mat.GetFloat("_GTAO_Version") : 1f;
            if (mat.passCount != ExpectedPasses || version != ShaderVersion)
            {
                // A gtao.bundle from another version would silently draw the wrong passes or miss its inputs
                Debug.LogError("[GTAO] gtao.bundle does not match GTAO.dll (" + mat.passCount + " passes, version " + version +
                               "; expected " + ExpectedPasses + ", " + ShaderVersion + "): rebuild the bundle and restart the game. AO disabled.");
                Destroy(mat);
                mat = null;
                enabled = false;
                return;
            }
            GTAOSettings.HasTicker = true;   // Update now flushes the debounced settings save
            quad = BuildQuad();
            blueNoise = GTAOBlueNoise.Create();
            cb = new CommandBuffer { name = "GTAO" };
            cbNormals = new CommandBuffer { name = "GTAO normals" };

            idAO = Shader.PropertyToID("_GTAO_AO");
            idTmp = Shader.PropertyToID("_GTAO_Tmp");
            idScreen = Shader.PropertyToID("_GTAO_Screen");
            idAOSize = Shader.PropertyToID("_GTAO_AOSize");
            idProj = Shader.PropertyToID("_GTAO_Proj");
            idRadius = Shader.PropertyToID("_GTAO_Radius");
            idSampling = Shader.PropertyToID("_GTAO_Sampling");
            idApply = Shader.PropertyToID("_GTAO_Apply");
            idApply2 = Shader.PropertyToID("_GTAO_Apply2");
            idGameNormals = Shader.PropertyToID("_GTAO_GameNormals");
            idDepth1 = Shader.PropertyToID("_GTAO_Depth1");
            idDepthSize = Shader.PropertyToID("_GTAO_DepthSize");
            idLod = Shader.PropertyToID("_GTAO_Lod");
            idTrees = Shader.PropertyToID("_GTAO_Trees");
            idTreeWide = Shader.PropertyToID("_GTAO_TreeWide");
            idDetail = Shader.PropertyToID("_GTAO_Detail");
            idDetail2 = Shader.PropertyToID("_GTAO_Detail2");
            idTemporal = Shader.PropertyToID("_GTAO_Temporal");
            idHistory = Shader.PropertyToID("_GTAO_History");
            idAcc = Shader.PropertyToID("_GTAO_Acc");
            idUpView = Shader.PropertyToID("_GTAO_UpView");
            idWidth = Shader.PropertyToID("_GTAO_Width");
            idMip3 = Shader.PropertyToID("_GTAO_Mip3");
            idMip4 = Shader.PropertyToID("_GTAO_Mip4");
            idMip5 = Shader.PropertyToID("_GTAO_Mip5");
            idMipSize = Shader.PropertyToID("_GTAO_MipSize");
            idMipSize5 = Shader.PropertyToID("_GTAO_MipSize5");
            idMipSrc = Shader.PropertyToID("_GTAO_MipSrc");
            idMipSrcSize = Shader.PropertyToID("_GTAO_MipSrcSize");
            idThin = Shader.PropertyToID("_GTAO_Thin");
            idBlueNoise = Shader.PropertyToID("_GTAO_BlueNoise");
            idToPrev = Shader.PropertyToID("_GTAO_ToPrev");
            idPrevProj = Shader.PropertyToID("_GTAO_PrevProj");

            // In deferred the depth texture is free (already rendered by the game)
            cam.depthTextureMode |= DepthTextureMode.Depth;

            // The rendering path is logged by OnPreCull (also when it changes later)
            Debug.Log("[GTAO] Active. HDR: " + cam.allowHDR +
                      ", resolution: " + cam.pixelWidth + "x" + cam.pixelHeight);
        }

        static Mesh BuildQuad()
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

        void Update()
        {
            GTAOSettings.Instance.SaveIfDirty();
            GTAOPanelHost.RefreshIfNeeded();
            // (while "Everything off" compares with the bare game, the AO stays off)
            if (!Input.GetKeyDown(KeyCode.Z) || RenderIt.MasterSwitch.Off) return;
            if ((Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt))
                && (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)))
            {
                var s = GTAOSettings.Instance;
                s.Enabled = !s.Enabled;
                s.Save();
                Debug.Log("[GTAO] " + (s.Enabled ? "enabled" : "disabled"));
            }
        }

        // Is "ambient light only" possible? It needs legacy deferred (as Cities: Skylines renders: the light buffer
        // before the final pass holds the direct light, the final pass adds the ambient and multiplies by the albedo)
        // and an HDR light buffer (in LDR Unity encodes light with exp2, and subtracting from it would be wrong).
        // The debug views draw over the scene, so they use the multiply path; except the ambient check, which is
        // the ambient-only pass itself.
        int CompositeMode(GTAOSettings s, RenderingPath path)
        {
            bool check = s.Debug == DebugView.AmbientCheck;   // needs the ambient-only pass, whatever the mode
            if (!check && (s.Mode != AOMode.AmbientOnly || s.Debug != DebugView.Off)) return CompMultiply;
            if (cam.allowHDR && path == RenderingPath.DeferredLighting) return CompAmbientLegacy;
            if (check)
            {
                if (!loggedCheckFallback)
                {
                    Debug.LogWarning("[GTAO] The ambient check needs legacy deferred + HDR (here: " + path +
                                     ", HDR " + cam.allowHDR + "): nothing drawn.");
                    loggedCheckFallback = true;
                }
                return CompMultiply;
            }
            if (!loggedFallback)
            {
                Debug.LogWarning("[GTAO] 'Ambient light only' needs legacy deferred + HDR (here: " + path +
                                 ", HDR " + cam.allowHDR + "). Using 'Multiply the scene'.");
                loggedFallback = true;
            }
            return CompMultiply;
        }

        // Render It! Plus's bounce light covers this AO's whole fade (it removes the ambient fully up to
        // where its own fade starts and ends, both no nearer than this AO's): the wide layer is needed nowhere (pass 0
        // gives the wide layer the weight F - b, and b >= F everywhere then). Its depth levels, width pass and (with the
        // fine layer unblurred) the blur are then not drawn. A few comparisons per frame.
        static bool BounceCoversAll(GTAOSettings s)
        {
            return GTAOSettings.BounceLightActive &&
                   s.FadeStart <= GTAOSettings.BounceLightFadeStart &&
                   Mathf.Max(s.FadeEnd, s.FadeStart + 1f) <= GTAOSettings.BounceLightFadeEnd;
        }

        // The bounce light is off on trees while they have an AO strength of their own ("AO on trees" below 1; DirectX 11:
        // BounceLight.cs, aoTrees): what it does on the other surfaces, the large-scale occlusion, is then done there by
        // this AO's wide layer, on the trees and the AO texels beside them, at that strength. At 0 nothing is computed.
        static bool TreesKeepWide(GTAOSettings s, bool gameNormals)
        {
            return GTAOSettings.BounceLightActive && gameNormals && s.Intensity > 0f && s.TreeIntensity > 0f && s.TreeIntensity < 0.999f &&
                   SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11;
        }

        // No wide layer anywhere: the bounce light covers it and no tree needs it, or its intensity is 0
        bool NoWide(GTAOSettings s)
        {
            return s.Intensity <= 0f || (BounceCoversAll(s) && !treesWide);
        }

        void Rebuild(GTAOSettings s, int w, int h, int ambient)
        {
            bool noWide = NoWide(s);
            bool blur = s.Blur && (!noWide || s.BlurFine);   // the blur only touches the wide layer unless BlurFine
            int divX = aoDiv, divY = aoDiv * rows;   // the AO's texels are square whatever the pixels are
            aoW = (w + divX - 1) / divX;
            aoH = (h + divY - 1) / divY;
            d1W = (w + 1) / 2; d1H = (h + 1) / 2;
            d2W = (d1W + 1) / 2; d2H = (d1H + 1) / 2;
            m3W = (d2W + 1) / 2; m3H = (d2H + 1) / 2;
            m4W = (m3W + 1) / 2; m4H = (m3H + 1) / 2;
            m5W = (m4W + 1) / 2; m5H = (m4H + 1) / 2;

            cb.Clear();
            cb.GetTemporaryRT(idAO, aoW, aoH, 0, FilterMode.Point, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            if (blur)
                cb.GetTemporaryRT(idTmp, aoW, aoH, 0, FilterMode.Point, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);

            // Reduced depth for distant samples: 1/2 (depth only), then 1/4 with the object width (RG: width,
            // depth; width 1e4 when thin objects are off), then 1/8, 1/16 and 1/32 (each a top-left subsample of
            // the previous level). All small passes: together about a third of the pixels of the 1/2 level.
            // Only the wide layer reads them (and the thin-object debug view the 1/4 one)
            if (!noWide)
            {
                cb.GetTemporaryRT(idDepth1, d1W, d1H, 0, FilterMode.Point, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear);
                cb.SetRenderTarget(idDepth1);
                cb.DrawMesh(quad, Matrix4x4.identity, mat, 0, PassDepthHalf);
                cb.GetTemporaryRT(idWidth, d2W, d2H, 0, FilterMode.Point, RenderTextureFormat.RGFloat, RenderTextureReadWrite.Linear);
                cb.SetRenderTarget(idWidth);
                cb.DrawMesh(quad, Matrix4x4.identity, mat, 0, PassWidth);
                MipDown(idWidth, d2W, d2H, idMip3, m3W, m3H);
                MipDown(idMip3, m3W, m3H, idMip4, m4W, m4H);
                MipDown(idMip4, m4W, m4H, idMip5, m5W, m5H);
            }

            cb.SetRenderTarget(idAO);
            cb.DrawMesh(quad, Matrix4x4.identity, mat, 0, PassGTAO);

            resetTemporal = true;   // new or changed history: start over
            if (s.TemporalEnabled)
            {
                EnsureHistory(aoW, aoH);
                cb.SetGlobalTexture(idHistory, history);
                cb.GetTemporaryRT(idAcc, aoW, aoH, 0, FilterMode.Point, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
                cb.SetRenderTarget(idAcc);
                cb.DrawMesh(quad, Matrix4x4.identity, mat, 0, PassAccumulate);   // reads _GTAO_AO and the history
                cb.Blit(idAcc, history);    // history for the next frame
                // From here on the accumulated result is the AO (blur, composite): _GTAO_AO now names it, instead of
                // a full-resolution copy back into the first RT. Nothing below targets idAO any more.
                cb.SetGlobalTexture(idAO, idAcc);
            }
            else ReleaseHistory();
            int aoRT = s.TemporalEnabled ? idAcc : idAO;   // the RT that _GTAO_AO names now

            if (blur)
            {
                cb.SetRenderTarget(idTmp);
                cb.DrawMesh(quad, Matrix4x4.identity, mat, 0, PassBlurH);   // reads _GTAO_AO
                cb.SetRenderTarget(aoRT);
                cb.DrawMesh(quad, Matrix4x4.identity, mat, 0, PassBlurV);   // reads _GTAO_Tmp
            }

            if (ambient == CompAmbientLegacy)
            {
                // Subtracts what the final pass adds, less AO x ambient, from the light buffer. The ambient's direction
                // comes from the copy of the game normals made before lighting (the normals buffer may be gone by now).
                cb.SetRenderTarget(BuiltinRenderTextureType.PrepassLight);
                cb.DrawMesh(quad, Matrix4x4.identity, mat, 0, PassAmbientLegacy);
                cb.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);   // leave the final pass its own target
            }
            else
            {
                int pass = s.Debug == DebugView.AOOnly ? PassDebugAO
                         : s.Debug == DebugView.Normals ? PassDebugNormals
                         : s.Debug == DebugView.TreeMask ? PassDebugTrees
                         : s.Debug == DebugView.Thin ? (s.ThinObjects && !noWide ? PassDebugThin : PassDebugAO)
                         : PassMultiply;
                cb.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
                // The ambient check without legacy deferred + HDR (logged by CompositeMode): draw nothing rather than
                // ordinary AO that could be read as the check
                if (s.Debug != DebugView.AmbientCheck) cb.DrawMesh(quad, Matrix4x4.identity, mat, 0, pass);
            }

            cb.ReleaseTemporaryRT(idAO);
            if (s.TemporalEnabled) cb.ReleaseTemporaryRT(idAcc);
            if (blur) cb.ReleaseTemporaryRT(idTmp);
            if (!noWide)
            {
                cb.ReleaseTemporaryRT(idDepth1);
                cb.ReleaseTemporaryRT(idWidth);
                cb.ReleaseTemporaryRT(idMip3);
                cb.ReleaseTemporaryRT(idMip4);
                cb.ReleaseTemporaryRT(idMip5);
            }

            builtW = w;
            builtH = h;
            builtVersion = s.Version;
            builtAmbient = ambient;
            builtDiv = aoDiv;
            builtRows = rows;
            builtNoWide = noWide;
        }

        void MipDown(int src, int sw, int sh, int dst, int w, int h)
        {
            cb.GetTemporaryRT(dst, w, h, 0, FilterMode.Point, RenderTextureFormat.RGFloat, RenderTextureReadWrite.Linear);
            cb.SetGlobalTexture(idMipSrc, src);
            cb.SetGlobalVector(idMipSrcSize, new Vector4(1f / sw, 1f / sh, 0f, 0f));
            cb.SetRenderTarget(dst);
            cb.DrawMesh(quad, Matrix4x4.identity, mat, 0, PassMipDown);
        }

        // The game normals exist only in legacy deferred: copied for the ambient light's direction (ambient only)
        // and for the tree mask
        static bool NeedGameNormals(GTAOSettings s, RenderingPath path, int ambient)
        {
            if (path != RenderingPath.DeferredLighting) return false;
            return ambient == CompAmbientLegacy || UseTrees(s);
        }

        static bool UseTrees(GTAOSettings s)
        {
            return s.TreeIntensity < 0.999f || s.Debug == DebugView.TreeMask;
        }

        void UpdateGameNormals(bool need, int w, int h)
        {
            if (!need) { DetachNormals(); ReleaseNormals(); return; }
            if (normalsRT == null || normalsRT.width != w || normalsRT.height != h)
            {
                DetachNormals();
                ReleaseNormals();
                // The source buffer is 8 bits per channel: ARGB32 keeps it exactly at half the memory of ARGBHalf
                normalsRT = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear)
                {
                    filterMode = FilterMode.Point,
                    hideFlags = HideFlags.HideAndDontSave,
                    name = "GTAO_GameNormals"
                };
                normalsRT.Create();
                cbNormals.Clear();
                cbNormals.Blit(BuiltinRenderTextureType.PrepassNormalsSpec, normalsRT);
                Shader.SetGlobalTexture(idGameNormals, normalsRT);
            }
            if (!normalsAttached)
            {
                cam.AddCommandBuffer(CameraEvent.BeforeLighting, cbNormals);
                normalsAttached = true;
                if (!loggedNormals) { Debug.Log("[GTAO] Using the game normals (legacy deferred)"); loggedNormals = true; }
            }
        }

        void ReleaseNormals()
        {
            if (normalsRT == null) return;
            normalsRT.Release();
            Destroy(normalsRT);
            normalsRT = null;
        }

        void DetachNormals()
        {
            if (normalsAttached && cam != null && cbNormals != null) cam.RemoveCommandBuffer(CameraEvent.BeforeLighting, cbNormals);
            normalsAttached = false;
        }

        void SetGlobals(GTAOSettings s, int w, int h, bool gameNormals)
        {
            Matrix4x4 p = cam.projectionMatrix;
            float fadeEnd = Mathf.Max(s.FadeEnd, s.FadeStart + 1f);

            Shader.SetGlobalVector(idScreen, new Vector4(1f / w, 1f / h, w, h));
            Shader.SetGlobalVector(idAOSize, new Vector4(1f / aoW, 1f / aoH, 0f, 0f));
            Shader.SetGlobalVector(idProj, new Vector4(1f / p.m00, 1f / p.m11, p.m02, p.m12));
            Shader.SetGlobalVector(idRadius, new Vector4(Mathf.Max(s.Radius, 0.05f), Mathf.Max(s.RadiusPerKm, 0f) / 1000f,
                                                         Mathf.Max(s.MaxRadiusPixels, 4f) * renderPerScreen, 1f / Mathf.Clamp(s.FalloffFraction, 0.05f, 1f)));
            Shader.SetGlobalVector(idSampling, new Vector4(s.Slices, s.Steps, aoDiv, 0.5f * h * p.m11 / rows));
            // With Render It! Plus' Bounce light the wide layer is purely geometric (exponent 1), everywhere: where the bounce
            // is not fully applied the two fade into one another (pass 0), so they must measure the same thing, the sky's visibility
            Shader.SetGlobalVector(idApply, new Vector4(Mathf.Clamp01(s.Intensity), GTAOSettings.BounceLightActive ? 1f : Mathf.Max(s.Power, 0.1f),
                                                        s.FadeStart, fadeEnd));
            Shader.SetGlobalTexture(idBlueNoise, blueNoise);   // every frame: another instance or mod cannot leave a stale one
            Shader.SetGlobalVector(idDetail, new Vector4(Mathf.Max(s.DetailRadius, 0.05f), Mathf.Max(s.DetailMaxPixels, 4f) * renderPerScreen,
                                                         s.DetailEnabled && s.DetailIntensity > 0f ? Mathf.Clamp(s.DetailSteps, 1, 8) : 0f,
                                                         s.DetailEnabled ? Mathf.Clamp01(s.DetailIntensity) : 0f));
            // w: the bounce light is on: its long search finds the far occluders and hands over the share of the sky left
            // open, so the wide layer keeps only the weight the bounce leaves (its distance fade, pass 0)
            Shader.SetGlobalVector(idDetail2, new Vector4(Mathf.Max(s.DetailPower, 0.1f),
                                                          GTAOSettings.BounceLightActive ? 0f : Mathf.Clamp(s.MinAmbient, 0f, 0.9f),
                                                          s.BlurFine ? 1f : 0f, builtNoWide ? 2f : GTAOSettings.BounceLightActive ? 1f : 0f));
            Shader.SetGlobalVector(idTrees, new Vector4(Mathf.Clamp01(s.TreeIntensity), Mathf.Clamp01(s.TreeThreshold),
                                                        gameNormals && (UseTrees(s) || s.AmbientNormalMaps) ? 1f : 0f, 0f));
            Shader.SetGlobalVector(idTreeWide, new Vector4(treesWide ? 1f : 0f, Mathf.Clamp(s.MinAmbient, 0f, 0.9f),
                                                           Mathf.Max(s.Power, 0.1f), 0f));
            // World "up" in view space, for the thin-object width pass
            if (s.ThinObjects) Shader.SetGlobalVector(idUpView, cam.worldToCameraMatrix.MultiplyVector(Vector3.up));
            Shader.SetGlobalVector(idDepthSize, new Vector4(1f / d1W, 1f / d1H, 1f / d2W, 1f / d2H));
            Shader.SetGlobalVector(idMipSize, new Vector4(1f / m3W, 1f / m3H, 1f / m4W, 1f / m4H));
            Shader.SetGlobalVector(idMipSize5, new Vector4(1f / m5W, 1f / m5H, 0f, 0f));
            // Within 16 screen px of the centre full depth, up to 48 px half, beyond that quarter
            Shader.SetGlobalVector(idLod, new Vector4(16f * renderPerScreen, 48f * renderPerScreen, renderPerScreen, rows));
            Shader.SetGlobalVector(idThin, new Vector4(s.ThinObjects ? 1f : 0f, Mathf.Clamp(s.ThinMaxWidth, 0.1f, 50f), 0f, 0f));
        }

        void Attach(CameraEvent e)
        {
            if (attached && attachedEvent == e) return;
            Detach();
            cam.AddCommandBuffer(e, cb);
            attached = true;
            attachedEvent = e;
        }

        // "Normal-map relief in the ambient light". The game's final pass adds the ambient light by the per-vertex normal,
        // without the normal maps, and nothing tells the AO's pass which normal that was. So while this camera draws, the
        // three ambient colours are one (the sky's): what the final pass adds is then the same on every surface, known
        // exactly, and the AO's pass takes it away and puts the real ambient light, by the per-pixel normal, in its
        // place (GTAO.shader, fragAmbientLegacy). Set after every OnPreCull (other effects read the real colours there)
        // and put back as soon as the camera has drawn. (Tried in Unity 5.6.7 on 2026-12-22: it holds for that same render,
        // Graphics.DrawMesh included, and the next one has the real colours again.) What the game draws without the
        // light buffer and lights with the ambient (water, power lines, rotors, some particles) gets the sky's colour also
        // on its sides and undersides.
        void OnPreRender()
        {
            // Only together with the pass that takes the one colour away again
            if (!FlatAmbient || !attached || attachedEvent != CameraEvent.BeforeFinalPass)
            {
                if (flatSent) SetFlatAmbient(false);
                return;
            }
            realEquator = RenderSettings.ambientEquatorColor;
            realGround = RenderSettings.ambientGroundColor;
            Color sky = RenderSettings.ambientSkyColor;
            RenderSettings.ambientEquatorColor = sky;
            RenderSettings.ambientGroundColor = sky;
            ambientReplaced = true;
            if (QualitySettings.activeColorSpace == ColorSpace.Linear) sky = sky.linear;
            Shader.SetGlobalVector(idFlatAmbient, new Vector4(sky.r, sky.g, sky.b, 1f));
        }

        void OnPostRender()
        {
            RestoreAmbient();
        }

        void RestoreAmbient()
        {
            if (!ambientReplaced) return;
            ambientReplaced = false;
            RenderSettings.ambientEquatorColor = realEquator;
            RenderSettings.ambientGroundColor = realGround;
        }

        // On: OnPreRender does it this frame. Off: the shader's flag is cleared, once. While it is on the ambient
        // light on every opaque surface is this AO's, so its harmonics follow the game's colours (UpdateAmbientSH)
        void SetFlatAmbient(bool on)
        {
            FlatAmbient = on;
            if (!on && flatSent) Shader.SetGlobalVector(idFlatAmbient, Vector4.zero);
            flatSent = on;
        }

        void Detach()
        {
            if (attached && cam != null && cb != null) cam.RemoveCommandBuffer(attachedEvent, cb);
            attached = false;
        }

        void OnPreCull()
        {
            FlatAmbient = false;    // until set below; if it stays so, OnPreRender clears the shader's flag
            if (cb == null) return;
            RestoreAmbient();       // (only if the camera's last frame was cut short)
            var s = GTAOSettings.Instance;
            if (!s.Enabled)
            {
                if (attached || normalsAttached || history != null || normalsRT != null)
                {
                    Detach(); DetachNormals();
                    ReleaseHistory(); ReleaseNormals();
                    builtW = -1;   // the command buffer referenced the released history: re-record when enabled again
                }
                resetTemporal = true;
                return;
            }

            // The accumulated wide layer is the whole long-range occlusion without the bounce light and only what it
            // leaves with it: the history cannot be mixed across a change
            if (GTAOSettings.BounceLightActive != lastBounce)
            {
                resetTemporal = true;
                lastBounce = GTAOSettings.BounceLightActive;
                reattach = 2;
            }
            // "Multiply" shares its event with the bounce light's capture of the scene, which is to come first, without this
            // AO: attached again after it, this frame and the next (which component runs first is not known)
            if (reattach > 0) { reattach--; Detach(); }

            int w = cam.pixelWidth, h = cam.pixelHeight;
            if (w < 8 || h < 8) { Detach(); DetachNormals(); return; }

            RenderingPath path = cam.actualRenderingPath;
            if (path != loggedPath)
            {
                Debug.Log("[GTAO] Actual rendering path: " + path);
                loggedPath = path;
            }

            int ambient = CompositeMode(s, path);
            // From the render target, not cam.pixelHeight: the strip the game leaves out under its toolbar (camera.rect) shrinks the latter
            RenderTexture rt = cam.targetTexture;
            rows = GTAOSettings.RowsPerColumn;
            renderPerScreen = rt != null ? Mathf.Max((float)rt.height / (Mathf.Max(Screen.height, 1) * rows), 1f) : 1f;
            aoDiv = (s.HalfResolution ? 2 : 1) * Mathf.Max(Mathf.RoundToInt(renderPerScreen), 1);
            bool gameNormals = NeedGameNormals(s, path, ambient);
            treesWide = TreesKeepWide(s, gameNormals);
            if (w != builtW || h != builtH || s.Version != builtVersion || ambient != builtAmbient || aoDiv != builtDiv || rows != builtRows ||
                NoWide(s) != builtNoWide)
                Rebuild(s, w, h, ambient);

            UpdateGameNormals(gameNormals, w, h);
            SetGlobals(s, w, h, gameNormals);
            SetFlatAmbient(s.AmbientNormalMaps && ambient == CompAmbientLegacy && RenderSettings.ambientMode == AmbientMode.Trilight);
            if (ambient == CompAmbientLegacy) UpdateAmbientSH();
            // The bounce light (Extras/BounceLight.cs) has its light and its share of the ambient light ready before
            // this event: the legacy ambient pass applies both, and the bounce light does not add its light itself.
            // By its own word (BounceLightForAO), not by this AO's settings: the two are read at different moments
            Shader.SetGlobalFloat(idBounce, ambient == CompAmbientLegacy && GTAOSettings.BounceLightForAO ? 1f : 0f);
            Shader.SetGlobalVector(idBounceFade, new Vector4(GTAOSettings.BounceLightFadeStart,
                                                             Mathf.Max(GTAOSettings.BounceLightFadeEnd, GTAOSettings.BounceLightFadeStart + 1f), 0f, 0f));
            UpdateTemporal(s);

            // Ambient only: before the final pass, once the direct light is in its buffer. Multiply: after opaque
            // objects and before fog, transparent objects and the UI.
            Attach(ambient == CompAmbientLegacy ? CameraEvent.BeforeFinalPass : CameraEvent.BeforeImageEffectsOpaque);
        }

        // Ambient light as the game's final pass adds it by itself (Unity's L2 spherical harmonics, RGB), in the layout of
        // Unity's unity_SHAr..unity_SHC; computed again when the mode or a colour changes. Flat: one colour.
        // Trilight (sky/equator/ground colours): the equator colour from everywhere plus two directional lights,
        // sky - equator from above and ground - equator from below. In L2 harmonics a directional light gives 1 to a surface facing it, 3/34 to one side
        // on and 1/17 to one facing away: 3/34 + 8/17 c + 15/34 c^2 for the cosine c. So up = sky + (ground -
        // equator)/17, sides = equator + (sky + ground - 2 equator) 3/34, down = ground + (sky - equator)/17, a
        // quadratic in the normal's y, packed in the same layout.
        // (Until 2026-12-15 this was the irradiance of a sky that fades through the three colours, up = sky +
        // (equator - sky)/3 and sides = (sky + 2 equator + ground)/4: on a surface facing up 10% too little green
        // and 13% too little blue with the colours in use, measured in the game: what is taken away from a floor
        // under a canopy left a cyan remainder that no occlusion could reach. The formula above is the one that
        // fits those measurements; the log line below prints Unity's own probes next to it.)
        // Static: Render It! Plus's bounce light (Extras/BounceLight.cs) removes ambient light too, and reads the same
        // _GTAO_SH* globals, and AmbientUp below, also while the ambient occlusion is off.
        static int shFrame = -1000, shSet = -1000;     // the last frame that looked, and that computed
        static AmbientMode shMode = (AmbientMode)(-1);  // what the harmonics were computed from
        static Color shSky, shEquator, shGround;
        static bool loggedSH;
        static readonly Vector4[] shA = new Vector4[3], shB = new Vector4[3];   // reused: no allocation
        static readonly int idSHAr = Shader.PropertyToID("_GTAO_SHAr"), idSHAg = Shader.PropertyToID("_GTAO_SHAg"),
                            idSHAb = Shader.PropertyToID("_GTAO_SHAb"), idSHBr = Shader.PropertyToID("_GTAO_SHBr"),
                            idSHBg = Shader.PropertyToID("_GTAO_SHBg"), idSHBb = Shader.PropertyToID("_GTAO_SHBb"),
                            idSHC = Shader.PropertyToID("_GTAO_SHC");
        static readonly int idFlatAmbient = Shader.PropertyToID("_GTAO_FlatAmbient");
        static readonly int idBounce = Shader.PropertyToID("_GTAO_Bounce"), idBounceFade = Shader.PropertyToID("_GTAO_BounceFade");
        // The same ambient light on a surface that faces up (linear), as of the last update: the light of the open
        // sky, for Render It! Plus's bounce light
        public static Color AmbientUp { get; private set; }
        // Exact comparison (Color's == lets a small difference through, which a slow change would add up)
        static bool Same(Color a, Color b) { return a.r == b.r && a.g == b.g && a.b == b.b; }

        public static void UpdateAmbientSH()
        {
            if (Time.frameCount == shFrame) return;
            AmbientMode mode = RenderSettings.ambientMode;
            Color c0 = mode == AmbientMode.Trilight ? RenderSettings.ambientSkyColor : RenderSettings.ambientLight;
            Color c1 = RenderSettings.ambientEquatorColor, c2 = RenderSettings.ambientGroundColor;
            // (Skybox or custom: a probe, not compared, read again every 30 frames)
            bool probe = mode != AmbientMode.Trilight && mode != AmbientMode.Flat;
            if (probe ? shMode == mode && Time.frameCount - shSet < 30
                      : shMode == mode && Same(c0, shSky) && Same(c1, shEquator) && Same(c2, shGround))
            {
                shFrame = Time.frameCount;
                return;
            }
            shFrame = shSet = Time.frameCount;
            shMode = mode;
            shSky = c0;
            shEquator = c1;
            shGround = c2;
            Vector4[] a = shA, b = shB;
            Vector4 c = new Vector4(0f, 0f, 0f, 1f);
            if (RenderSettings.ambientMode == AmbientMode.Trilight)
            {
                Color sky = RenderSettings.ambientSkyColor, eq = RenderSettings.ambientEquatorColor, gr = RenderSettings.ambientGroundColor;
                // In linear colour space Unity converts these sRGB colours to linear before lighting with them
                if (QualitySettings.activeColorSpace == ColorSpace.Linear) { sky = sky.linear; eq = eq.linear; gr = gr.linear; }
                for (int ch = 0; ch < 3; ch++)
                {
                    float spread = sky[ch] + gr[ch] - 2f * eq[ch];
                    float a0 = eq[ch] + spread * (3f / 34f), a1 = (sky[ch] - gr[ch]) * (8f / 17f), a2 = spread * (15f / 34f);
                    // a2*y^2 = a2/2 - a2/2*z^2 - a2/2*(x^2 - y^2)
                    a[ch] = new Vector4(0f, a1, 0f, a0 + 0.5f * a2);
                    b[ch] = new Vector4(0f, 0f, -0.5f * a2, 0f);
                    c[ch] = -0.5f * a2;
                }
            }
            else if (RenderSettings.ambientMode == AmbientMode.Flat)
            {
                // A single colour from every direction: only the constant term
                Color col = RenderSettings.ambientLight;
                if (QualitySettings.activeColorSpace == ColorSpace.Linear) col = col.linear;
                for (int ch = 0; ch < 3; ch++)
                {
                    a[ch] = new Vector4(0f, 0f, 0f, col[ch]);
                    b[ch] = Vector4.zero;   // c is created as zero on every call
                }
            }
            else
            {
                // Skybox or custom: Unity's own ambient probe
                var sh = RenderSettings.ambientProbe;
                for (int ch = 0; ch < 3; ch++)
                {
                    a[ch] = new Vector4(sh[ch, 3], sh[ch, 1], sh[ch, 2], sh[ch, 0] - sh[ch, 6]);
                    b[ch] = new Vector4(sh[ch, 4], sh[ch, 5], sh[ch, 6] * 3f, sh[ch, 7]);
                    c[ch] = sh[ch, 8];
                }
            }
            Shader.SetGlobalVector(idSHAr, a[0]); Shader.SetGlobalVector(idSHAg, a[1]); Shader.SetGlobalVector(idSHAb, a[2]);
            Shader.SetGlobalVector(idSHBr, b[0]); Shader.SetGlobalVector(idSHBg, b[1]); Shader.SetGlobalVector(idSHBb, b[2]);
            Shader.SetGlobalVector(idSHC, c);
            // The harmonics at the normal (0, 1, 0): A.y + A.w - C (every B term is zero there)
            AmbientUp = new Color(Mathf.Max(a[0].y + a[0].w - c.x, 0f), Mathf.Max(a[1].y + a[1].w - c.y, 0f),
                                  Mathf.Max(a[2].y + a[2].w - c.z, 0f));
            if (!loggedSH)
            {
                loggedSH = true;
                // Once, to check the harmonics above against Unity's own: the probe of the render settings and the
                // one Unity hands to an object without light probes, each for a normal facing up, sideways and down
                SphericalHarmonicsL2 own;
                LightProbes.GetInterpolatedProbe(Vector3.zero, null, out own);
                Debug.Log("[GTAO] Ambient light (legacy deferred): ambient mode " + RenderSettings.ambientMode +
                          ", RGB up | side | down: " + Describe(a[0].w - c.x, a[1].w - c.y, a[2].w - c.z, a[0].y, a[1].y, a[2].y, a[0].x + 2f * c.x, a[1].x + 2f * c.y, a[2].x + 2f * c.z) +
                          "; RenderSettings.ambientProbe: " + Describe(RenderSettings.ambientProbe) +
                          "; LightProbes.GetInterpolatedProbe: " + Describe(own));
            }
        }

        // For the log: a probe at the normals (0, 1, 0), (1, 0, 0) and (0, -1, 0)
        static string Describe(SphericalHarmonicsL2 sh)
        {
            return Describe(sh[0, 0] - sh[0, 6] - sh[0, 8], sh[1, 0] - sh[1, 6] - sh[1, 8], sh[2, 0] - sh[2, 6] - sh[2, 8],
                            sh[0, 1], sh[1, 1], sh[2, 1],
                            sh[0, 3] + 2f * sh[0, 8], sh[1, 3] + 2f * sh[1, 8], sh[2, 3] + 2f * sh[2, 8]);
        }

        // (r, g, b) = the part every normal gets; a normal facing up adds (upR, upG, upB) to it, one facing down takes
        // the same away, the normal (1, 0, 0) adds (sideR, sideG, sideB)
        static string Describe(float r, float g, float b, float upR, float upG, float upB, float sideR, float sideG, float sideB)
        {
            return Triple(r + upR, g + upG, b + upB) + " | " + Triple(r + sideR, g + sideG, b + sideB) + " | " +
                   Triple(r - upR, g - upG, b - upB);
        }

        static string Triple(float r, float g, float b)
        {
            return r.ToString("0.0000") + "/" + g.ToString("0.0000") + "/" + b.ToString("0.0000");
        }

        void OnDisable()
        {
            RestoreAmbient();
            SetFlatAmbient(false);
            Detach();
            DetachNormals();
            ReleaseHistory();
            ReleaseNormals();
            builtW = -1;     // re-record the command buffer (it referenced the released textures) when enabled again
        }

        void EnsureHistory(int w, int h)
        {
            if (history != null && history.width == w && history.height == h) return;
            ReleaseHistory();
            history = new RenderTexture(w, h, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave,
                name = "GTAO_History"
            };
            history.Create();
        }

        void ReleaseHistory()
        {
            if (history == null) return;
            history.Release();
            Destroy(history);
            history = null;
        }

        // Once per frame: has the camera moved since the previous frame, and where was it (for the reprojection)?
        // Comparisons and one 4x4 matrix product only.
        void UpdateTemporal(GTAOSettings s)
        {
            if (!s.TemporalEnabled)
            {
                // Off (default): fixed noise, nothing else to do
                stillFrames = 0;
                resetTemporal = false;
                prevValid = false;
                Shader.SetGlobalVector(idTemporal, new Vector4(0f, 0.5f, 0f, 0f));
                SetBlur(s, 1f);
                return;
            }
            Transform t = cam.transform;
            Vector3 pos = t.position;
            Quaternion rot = t.rotation;
            float fov = cam.fieldOfView;
            bool moved = (pos - lastCamPos).sqrMagnitude > 1e-6f || ((rot * Vector3.forward) - (lastCamRot * Vector3.forward)).sqrMagnitude > 1e-10f
                         || ((rot * Vector3.up) - (lastCamRot * Vector3.up)).sqrMagnitude > 1e-10f
                         || !Mathf.Approximately(fov, lastCamFov);
            lastCamPos = pos;
            lastCamRot = rot;
            lastCamFov = fov;
            // A second render of the same frame sees no movement: it keeps the first one's frame cap
            bool movingCap = moved || (Time.frameCount == lastTemporalFrame && movedThisFrame);
            movedThisFrame = movingCap;

            // stillFrames = frames accumulated since the last restart (still or, with TemporalWhileMoving, moving)
            // Lost with the device (Alt+Tab in full screen, driver reset): recreate it and start over
            bool lost = history != null && !history.IsCreated();
            if (lost) history.Create();
            bool newFrame = Time.frameCount != lastTemporalFrame;
            if (history == null || lost || resetTemporal || !prevValid || (moved && !s.TemporalWhileMoving)) stillFrames = 0;
            else if (newFrame) stillFrames = stillFrames >= 4096 ? 1 : stillFrames + 1;   // wraps (keeps the R2 offsets exact in float)
            lastTemporalFrame = Time.frameCount;
            resetTemporal = false;

            // This frame's view space -> the view space the history was written in (identity with a still camera)
            Matrix4x4 worldToCamera = cam.worldToCameraMatrix;
            Matrix4x4 proj = cam.projectionMatrix;
            if (!prevValid) { prevWorldToCamera = worldToCamera; prevProjection = proj; }
            // Still camera: exactly the identity (the product of two matrices with ~9 km translations is off by up to
            // 1 mm in float, which would shift the history by a fraction of a pixel every frame)
            Shader.SetGlobalMatrix(idToPrev, moved ? prevWorldToCamera * cam.cameraToWorldMatrix : Matrix4x4.identity);
            Shader.SetGlobalVector(idPrevProj, new Vector4(prevProjection.m00, prevProjection.m11, prevProjection.m02, prevProjection.m12));
            prevWorldToCamera = worldToCamera;
            prevProjection = proj;
            prevValid = true;

            float x = stillFrames > 0 ? 1f : 0f;
            int maxFrames = movingCap ? Mathf.Clamp(s.TemporalMovingFrames, 2, 16) : Mathf.Clamp(s.TemporalFrames, 2, 32);
            // R2 sequence (2D golden ratio): well-spread noise offsets from one frame to the next
            float zx = stillFrames > 0 ? Mathf.Repeat(stillFrames * 0.7548777f, 1f) : 0f;
            float zy = stillFrames > 0 ? Mathf.Repeat(stillFrames * 0.5698403f, 1f) : 0f;
            Shader.SetGlobalVector(idTemporal, new Vector4(x, 1f / maxFrames, zx, zy));

            // Blur only where the accumulation has not removed the noise yet: everywhere while the camera moves (few
            // frames, reprojected: grey-cubes test, shimmer 0.55% unblurred vs 0.23% blurred) and after a restart;
            // with a still camera each pixel by how few frames it holds (the shader reads its count), so the blur
            // fades out as the frames come in and stays on pixels that restart (moving objects). Only a uniform:
            // the blur passes stay in the command buffer.
            SetBlur(s, movingCap || stillFrames == 0 ? 1f : 0f);
        }

        // _GTAO_Apply2: x unused (was the multi-bounce albedo: 0 keeps an older shader working), y = blur depth
        // tolerance, z = 1 to blur everywhere, 0 to blur each pixel by its accumulated frames
        void SetBlur(GTAOSettings s, float strength)
        {
            // w = 1 for the ambient check view (exactly half of the ambient light taken away everywhere)
            Shader.SetGlobalVector(idApply2, new Vector4(0f, Mathf.Max(s.BlurDepthTolerancePercent, 0.1f) / 100f, strength,
                                                         s.Debug == DebugView.AmbientCheck ? 1f : 0f));
        }

        void OnDestroy()
        {
            GTAOSettings.Instance.SaveIfDirty(true);
            GTAOSettings.HasTicker = false;
            // Textures and command-buffer attachments were already released by OnDisable
            if (cbNormals != null) cbNormals.Release();
            if (mat != null) Destroy(mat);
            if (quad != null) Destroy(quad);
            if (blueNoise != null) Destroy(blueNoise);
            if (cb != null) cb.Release();
        }
    }
}
