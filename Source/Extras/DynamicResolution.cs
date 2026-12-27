// Dynamic resolution, written for Render It! Plus.
//
// The city camera renders into its own RenderTexture (colour + 24-bit depth) and an empty
// "presenter" camera copies it to the screen right after, before the UI.
// Intended effect: the scene has its own depth buffer, which ReShade finds by itself without
// "Copy depth buffer before clear operations".
//
// Format: ARGBHalf by default (16-bit float, like Lumina and the Dynamic Resolution mod).
// Reason: the city camera is HDR; with a target of the same format Unity can render the scene
// straight into the target (and so into its depth). With an 8-bit target Unity might use a
// temporary intermediate HDR buffer, and the "dedicated" depth would be useless to ReShade.
// The 8-bit option is kept for an in-game test: if ReShade still finds the depth, it is cheaper.
//
// Target of the screen's size (factor 1, 1 row): no tag or Camera.main change (mouse unaffected), just one copy per
// frame. Any other: the presenter camera becomes Camera.main and copies position and projection.
// (An automatic near/far factor was tried on 2026-12-10 and removed: at 4K factor 2 saturates the GPU in almost
// every view anyway, and each switch hitched because the deferred buffers and GTAO are re-created at the new size.)
// Extra rows: 2 to 4 rows of pixels per column, on top of the factor. Lines thinner than a pixel flicker while the
// camera moves because a row of pixels hits or misses them; in this game most of them are almost horizontal (cornices,
// beams, railings, far roads), and for those only the rows count. The pixels are then wider than they are tall: the
// camera's aspect is set by hand, and whoever counts in pixels reads CameraUtils.RowsPerColumn.
// Resolve (target not of the screen's size): separable cubic filter (Resolve.shader, one pass per axis that changes) that
// weights every source pixel under the output pixel, for any factor; "bilinear" keeps the old 2x2 halvings + bilinear copy.
using System;
using UnityEngine;
using UnityEngine.Rendering;
using RenderIt.Helpers;

namespace RenderIt.Extras
{
    public class DynamicResolution : MonoBehaviour
    {
        public const float MinFactor = 0.5f;
        public const float MaxFactor = 4f;
        public const int MaxRows = 4;
        // Video memory per rendered pixel of all the full-size buffers together (the game's, the effects', Real Glass's): 210
        // measured in game at 4K (1.7 GB more with 2 rows, 4.9 at factor 2, 9.3 at 1.5 with 3 rows). Of these, 60 are Real
        // Glass's reflections, which can stay at the screen's size (RealGlassScreenSize).
        private const float BytesPerPixel = 150f, GlassBytesPerPixel = 60f;
        // The share of the GPU's memory those buffers may take; the city's textures and models need the rest. Measured in game
        // with 12 GB, at 4K: 4.5 GB for the rest, and Windows left the game 10.9.
        private const float MemoryShare = 0.53f;
        private const string LuminaCameraName = "Lumina dynamic resolution";

        public static DynamicResolution Instance { get; private set; }

        // Tells the panel when dynamic resolution turns itself off.
        public static Action SelfDisabled;
        // Raised right after the factor or the rows in use change (new settings, destroy):
        // ModManager re-picks the antialiasing in the same frame.
        public static Action FactorChanged;

        private Camera _city;
        private Camera _presenter;
        private RenderTexture _target;

        private CommandBuffer _present;
        // With extra rows, for Intersection Marking Tool's paint: the picture's shape around the final pass (see SetShape)
        private CommandBuffer _shape, _shapeBack;
        private bool _shapeSet;
        private float _requestedFactor = -1f;   // as asked, before the GPU's limits (the cap must not cause a rebuild every frame)
        private float _factor = -1f;            // in use
        private int _requestedRows = 1;         // rows per column, as asked
        private int _rows = 1;                  // in use
        private bool _halfFloat;
        private bool _glassAtScreenSize;        // the memory limit depends on it
        private int _filter = -1;
        private Material _resolve;
        private static readonly int ResolveTmpId = Shader.PropertyToID("_RenderItPlusResolveV");
        private static readonly int ResolveSizeId = Shader.PropertyToID("_RIPRS_Size");
        private static readonly int ResolveKernelId = Shader.PropertyToID("_RIPRS_Kernel");
        private static readonly int ScreenParamsId = Shader.PropertyToID("_ScreenParams");
        private const float ResolveMax = 64f;   // largest value of a pixel (Resolve.shader)
        // Mitchell-Netravali (B, C) per filter index 1..3
        private static readonly Vector2[] Kernels = { Vector2.zero, new Vector2(0f, 0.5f), new Vector2(1f / 3f, 1f / 3f), new Vector2(1f, 0f) };
        private int _screenW, _screenH;
        private bool _tagsSwapped;
        private string _cityTag;
        private bool _clearOnce;
        private static readonly Rect UnitRect = new Rect(0f, 0f, 1f, 1f);
        private static readonly int[] DownIds =
        {
            Shader.PropertyToID("_RenderItPlusDown0"), Shader.PropertyToID("_RenderItPlusDown1"),
            Shader.PropertyToID("_RenderItPlusDown2")
        };

        // The factor in use now is 2 or more (supersampling already smooths the edges).
        public static bool SupersamplingAtLeast2
        {
            get { return Instance != null && Instance._target != null && Instance._factor >= 1.99f; }
        }

        // The city camera while the presenter is Camera.main in its place, else null
        public static Camera ReplacedMainCamera
        {
            get { return Instance != null && Instance._tagsSwapped ? Instance._city : null; }
        }

        // Pixels per screen pixel along the two sides of what the city camera draws on ((1, 1) when it is not our target)
        public static Vector2 TargetOverScreen
        {
            get
            {
                DynamicResolution dr = Instance;
                if (dr == null || dr._target == null || dr._city == null || dr._city.targetTexture != dr._target) return Vector2.one;
                return new Vector2((float)dr._target.width / dr._screenW, (float)dr._target.height / dr._screenH);
            }
        }

        // Creates, updates or destroys the component according to the configuration.
        public static void Sync(GameObject host)
        {
            bool wanted = ModConfig.Instance.DynamicResolutionEnabled;
            if (wanted && Instance == null)
            {
                if (LuminaActive())
                {
                    Debug.Log("[Render It! Plus] Dynamic resolution not enabled: Lumina's is active. Turn it off in Lumina.");
                    DisableInConfig();
                    return;
                }
                host.AddComponent<DynamicResolution>();
            }
            else if (!wanted && Instance != null)
            {
                Destroy(Instance);
            }
            else if (wanted && Instance != null)
            {
                Instance.Apply();
            }
        }

        private static bool LuminaActive()
        {
            Camera main = Camera.main;
            if (main != null && main.name == LuminaCameraName) return true;
            return GameObject.Find(LuminaCameraName) != null;
        }

        private static void DisableInConfig()
        {
            if (!ModConfig.Instance.DynamicResolutionEnabled) return;
            ModConfig.Instance.DynamicResolutionEnabled = false;
            ModConfig.Instance.Save();
            if (SelfDisabled != null) SelfDisabled();
        }

        public void Awake()
        {
            Instance = this;
        }

        public void Start()
        {
            _city = CameraUtils.GetCityCamera();
            if (_city == null || !_city.enabled)
            {
                Debug.Log("[Render It! Plus] Dynamic resolution: city camera not found or disabled by another mod");
                StopSelf();
                return;
            }
            // Another mod already renders the city into its own texture (a dynamic resolution or resolution mod):
            // taking its camera would break that mod.
            if (_city.targetTexture != null)
            {
                Debug.LogWarning("[Render It! Plus] Dynamic resolution not enabled: another mod already renders the city camera into a texture (" +
                                 _city.targetTexture.width + "x" + _city.targetTexture.height + "). Turn off that mod's dynamic resolution.");
                StopSelf();
                return;
            }

            GameObject go = new GameObject("Render It Plus - present");
            go.transform.parent = transform;
            _presenter = go.AddComponent<Camera>();
            _presenter.cullingMask = 0;
            _presenter.clearFlags = CameraClearFlags.Nothing;
            _presenter.renderingPath = RenderingPath.Forward;
            _presenter.allowHDR = false;
            _presenter.useOcclusionCulling = false;
            _presenter.allowMSAA = false;
            // Right after the city camera, before the UI.
            _presenter.depth = _city.depth + 0.01f;

            Shader resolve = RenderItPlusBundle.LoadShader("Assets/RenderItPlus/Resolve/Resolve.shader");
            if (resolve != null) _resolve = new Material(resolve) { hideFlags = HideFlags.HideAndDontSave };
            else Debug.Log("[Render It! Plus] Dynamic resolution: resolve shader not found, bilinear copy used");

            LogCameras();
            Apply();
        }

        private void Apply()
        {
            if (_city == null || _presenter == null) return;   // Start has not run yet

            ModConfig cfg = ModConfig.Instance;
            float factor = ClampFactor(cfg.DynamicResolutionFactor);
            int rows = Mathf.Clamp(cfg.DynamicResolutionRows, 1, MaxRows);
            bool halfFloat = cfg.DynamicResolutionHalfFloat;
            int filter = Mathf.Clamp(cfg.DynamicResolutionFilter, 0, 3);
            bool glassAtScreenSize = RealGlassScreenSize.Active;
            bool sameTarget = _target != null && factor == _requestedFactor && rows == _requestedRows &&
                              halfFloat == _halfFloat && glassAtScreenSize == _glassAtScreenSize && Screen.width == _screenW && Screen.height == _screenH;
            _requestedFactor = factor;
            _requestedRows = rows;
            if (sameTarget)
            {
                // Only the filter changed (or nothing): rebuild the copy command, keep the target.
                if (filter != _filter) { _filter = filter; BuildPresentCommand(); }
                return;
            }
            _filter = filter;

            _screenW = Screen.width;
            _screenH = Screen.height;
            _halfFloat = halfFloat;
            _glassAtScreenSize = glassAtScreenSize;

            if (rows != 1 && !RenderManagerUpdateCameraInfoPatch.Applied)
            {
                Debug.LogWarning("[Render It! Plus] Dynamic resolution: no extra rows, the game's camera update could not be patched.");
                rows = 1;
            }

            float askedFactor = factor;
            int askedRows = rows;
            Limit(ref factor, ref rows);
            if (factor != askedFactor || rows != askedRows)
                Debug.Log("[Render It! Plus] Dynamic resolution: factor " + askedFactor + " with " + askedRows + " rows per column is too much for this GPU (" + SystemInfo.graphicsMemorySize + " MB): factor " + factor + ", " + rows + " rows used instead");

            ReleaseTargets();
            _target = CreateTarget(factor, rows);
            if (!_target.IsCreated() && (factor != 1f || rows != 1))
            {
                // Not enough video memory, or larger than one D3D11 resource may be (a quarter of the VRAM, at most
                // 2 GB): an uncreated target would leave the screen black. Screen size instead (no retry until the
                // settings or the screen change).
                Debug.LogWarning("[Render It! Plus] Dynamic resolution: the GPU could not create a " + _target.width + "x" + _target.height +
                                 " target (factor " + factor + ", " + rows + " rows per column): screen size used instead. Lower the factor or the rows.");
                Free(ref _target);
                factor = 1f;
                rows = 1;
                _target = CreateTarget(factor, rows);
            }
            _factor = factor;
            _rows = rows;
            _city.targetTexture = _target;
            UseRows();
            _clearOnce = true;
            BuildPresentCommand();
            SetMainCameraSwap(Scaled);
            if (FactorChanged != null) FactorChanged();

            Debug.Log("[Render It! Plus] Dynamic resolution: " + _target.width + "x" + _target.height + " (factor " + factor + ", " + rows + " rows per column, " +
                      (halfFloat ? "16 bit" : "8 bit") + "), about " + MemoryGB(_target.width, _target.height).ToString("0.0") +
                      " GB of video memory for all the buffers of this size");
        }

        public static float MemoryGB(int width, int height)
        {
            float pixels = (float)width * height;
            float glassPixels = OtherMods.RealGlass == null ? 0f
                              : RealGlassScreenSize.Active ? Mathf.Min(pixels, (float)Screen.width * Screen.height) : pixels;
            return (pixels * BytesPerPixel + glassPixels * GlassBytesPerPixel) / (1024f * 1024f * 1024f);
        }

        // Lowers the factor and, only if factor 1 (or the lower one asked) is still too much, the rows, to what the GPU can hold.
        // The tolerance is for the slider's rounding.
        public static void Limit(ref float factor, ref int rows)
        {
            while (rows > 1 && MaxFactorFor(rows) < Mathf.Min(factor, 1f) - 0.001f) rows--;
            float max = MaxFactorFor(rows);
            if (factor > max + 0.001f) factor = max;
        }

        // Largest factor for texture size and video memory; without extra rows, memory never asks for less than the screen's size.
        private static float MaxFactorFor(int rows)
        {
            int maxSize = SystemInfo.maxTextureSize;
            float bySize = Mathf.Min((float)maxSize / Screen.width, (float)maxSize / (Screen.height * rows));
            // Memory at factor 1 and at factor 2, which has 4 times the pixels: the part that grows with them, and the rest
            float one = MemoryGB(Screen.width, Screen.height * rows);
            float growing = (MemoryGB(Screen.width * 2, Screen.height * 2 * rows) - one) / 3f;
            float left = SystemInfo.graphicsMemorySize / 1024f * MemoryShare - (one - growing);
            float byMemory = Mathf.Sqrt(Mathf.Max(left, 0f) / growing);
            if (rows == 1) byMemory = Mathf.Max(byMemory, 1f);
            return Mathf.Floor(Mathf.Min(bySize, byMemory) * 20f) / 20f;
        }

        private static float ClampFactor(float f)
        {
            f = Mathf.Clamp(f, MinFactor, MaxFactor);
            return Mathf.Abs(f - 1f) < 0.01f ? 1f : f;
        }

        // The target is not of the screen's size.
        private bool Scaled
        {
            get { return _factor != 1f || _rows != 1; }
        }

        // Also called by the game's camera update (RenderManagerUpdateCameraInfoPatch).
        public static void SyncRows()
        {
            if (Instance != null && Instance._rows != 1) Instance.UseRows();
        }

        // The extra rows are in force only while the city camera renders into our target: another mod may give it one of its
        // own, with square pixels (the game's thumbnails use Camera.main, which with extra rows is the presenter). With them
        // Unity's own aspect (the target's width over its height) would be too narrow; it changes with the camera's rect
        // (free camera).
        private void UseRows()
        {
            if (_city == null) return;
            int rows = _city.targetTexture == _target ? _rows : 1;
            if (rows != CameraUtils.RowsPerColumn)
            {
                CameraUtils.SetRowsPerColumn(rows);
                if (rows == 1) SquareRows();
            }
            if (rows == 1) return;
            float aspect = (float)_city.pixelWidth * rows / Mathf.Max(_city.pixelHeight, 1);
            if (_city.aspect == aspect && _shapeSet) return;
            _city.aspect = aspect;
            SetShape(rows);
        }

        private void SquareRows()
        {
            _city.ResetAspect();
            if (_shapeSet && _shape != null)
            {
                _city.RemoveCommandBuffer(CameraEvent.BeforeFinalPass, _shape);
                _city.RemoveCommandBuffer(CameraEvent.AfterFinalPass, _shapeBack);
            }
            _shapeSet = false;
        }

        // Intersection Marking Tool's shader (Custom/Marking: lines, crosswalks, flat fillers) finds the place of each pixel on
        // the road from the camera's vertical angle and the picture's shape, width / height in pixels. With extra rows each pixel
        // would take the paint of a place nearer to the middle of the screen, and none where that is out of the marking. In the
        // final pass, where it draws, _ScreenParams holds the shape with square pixels; no shader of the game or of Real Glass
        // reads it there.
        private void SetShape(int rows)
        {
            if (!_shapeSet && Loading.StandaloneModEnabled("IntersectionMarkingTool"))
            {
                if (_shape == null)
                {
                    _shape = new CommandBuffer { name = "Render It! Plus - square pixels for Intersection Marking Tool" };
                    _shapeBack = new CommandBuffer { name = "Render It! Plus - rendered pixels again" };
                }
                _city.AddCommandBuffer(CameraEvent.BeforeFinalPass, _shape);
                // First: Real Glass's buffers of the same event need the true size (Unity only appends)
                CommandBuffer[] others = _city.GetCommandBuffers(CameraEvent.AfterFinalPass);
                _city.RemoveCommandBuffers(CameraEvent.AfterFinalPass);
                _city.AddCommandBuffer(CameraEvent.AfterFinalPass, _shapeBack);
                foreach (CommandBuffer other in others) _city.AddCommandBuffer(CameraEvent.AfterFinalPass, other);
            }
            _shapeSet = true;
            if (_shape == null) return;
            float w = _city.pixelWidth, h = _city.pixelHeight;
            _shape.Clear();
            _shape.SetGlobalVector(ScreenParamsId, new Vector4(w * rows, h, 1f + 1f / (w * rows), 1f + 1f / h));
            _shapeBack.Clear();
            _shapeBack.SetGlobalVector(ScreenParamsId, new Vector4(w, h, 1f + 1f / w, 1f + 1f / h));
        }

        private RenderTexture CreateTarget(float factor, int rows)
        {
            int w = Mathf.Max(16, Mathf.RoundToInt(_screenW * factor));
            int h = Mathf.Max(16, Mathf.RoundToInt(_screenH * factor)) * rows;
            RenderTexture rt = _halfFloat
                ? new RenderTexture(w, h, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
                : new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default);
            rt.name = "RenderItPlus_SceneTarget";
            rt.antiAliasing = 1;
            rt.useMipMap = false;
            rt.filterMode = factor == 1f && rows == 1 ? FilterMode.Point : FilterMode.Bilinear;
            rt.Create();
            return rt;
        }

        // Copies the scene to the screen, run by the presenter camera (no target: CameraTarget is
        // the back buffer). Graphics.Blit(.., null) is not used: with the city camera still being
        // Camera.main and having a target, Unity would write into that same texture.
        private void BuildPresentCommand()
        {
            // Created and attached once; afterwards only cleared and refilled (no new buffer per switch).
            bool attach = _present == null;
            if (attach) _present = new CommandBuffer { name = "Render It Plus - copy to screen" };
            else _present.Clear();

            if (Scaled && _filter > 0 && _resolve != null)
            {
                int tw = _target.width, th = _target.height;
                float b = Kernels[_filter].x, c = Kernels[_filter].y;
                if (tw != _screenW && th != _screenH)
                {
                    // Vertical pass first (with extra rows it leaves the fewest pixels to the other), into a 16-bit buffer:
                    // the filter's negative values must reach the second pass.
                    _present.GetTemporaryRT(ResolveTmpId, tw, _screenH, 0, FilterMode.Bilinear, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
                    _present.SetGlobalVector(ResolveSizeId, new Vector4(tw, th, tw, _screenH));
                    _present.SetGlobalVector(ResolveKernelId, new Vector4(b, c, 0f, -ResolveMax));
                    _present.Blit(_target, ResolveTmpId, _resolve, 1);
                    _present.SetGlobalVector(ResolveSizeId, new Vector4(tw, _screenH, _screenW, _screenH));
                    _present.SetGlobalVector(ResolveKernelId, new Vector4(b, c, -ResolveMax, 0f));
                    _present.Blit(ResolveTmpId, BuiltinRenderTextureType.CameraTarget, _resolve, 0);
                    _present.ReleaseTemporaryRT(ResolveTmpId);
                }
                else
                {
                    // One side is the screen's already (extra rows at factor 1): a pass there would only blur it.
                    _present.SetGlobalVector(ResolveSizeId, new Vector4(tw, th, _screenW, _screenH));
                    _present.SetGlobalVector(ResolveKernelId, new Vector4(b, c, 0f, 0f));
                    _present.Blit(_target, BuiltinRenderTextureType.CameraTarget, _resolve, th != _screenH ? 1 : 0);
                }
            }
            else
            {
                RenderTextureFormat fmt = _halfFloat ? RenderTextureFormat.ARGBHalf : RenderTextureFormat.ARGB32;
                RenderTextureReadWrite rw = _halfFloat ? RenderTextureReadWrite.Linear : RenderTextureReadWrite.Default;
                RenderTargetIdentifier src = _target;
                int step = 0;
                // Supersampling: bilinear halvings (= 2x2 average) of each side while above twice the screen's;
                // the last step to the screen is bilinear too (exact at 2:1).
                int w = _target.width, h = _target.height;
                while ((w / 2 > _screenW || h / 2 > _screenH) && step < DownIds.Length)
                {
                    if (w / 2 > _screenW) w /= 2;
                    if (h / 2 > _screenH) h /= 2;
                    _present.GetTemporaryRT(DownIds[step], w, h, 0, FilterMode.Bilinear, fmt, rw);
                    _present.Blit(src, DownIds[step]);
                    src = DownIds[step];
                    step++;
                }
                _present.Blit(src, BuiltinRenderTextureType.CameraTarget);
                for (int i = 0; i < step; i++) _present.ReleaseTemporaryRT(DownIds[i]);
            }

            if (attach) _presenter.AddCommandBuffer(CameraEvent.AfterEverything, _present);
        }

        // With a target of another size the presenter camera takes the MainCamera tag (mouse at screen size).
        private void SetMainCameraSwap(bool swap)
        {
            if (swap == _tagsSwapped || _presenter == null || _city == null) return;
            if (swap)
            {
                _cityTag = _city.tag;
                _city.tag = "Untagged";
                _presenter.tag = "MainCamera";
            }
            else
            {
                _presenter.tag = "Untagged";
                // Restore the tag only if no other camera (e.g. Lumina's) has taken it in the meantime.
                if (Camera.main == null)
                    _city.tag = string.IsNullOrEmpty(_cityTag) ? "MainCamera" : _cityTag;
            }
            _tagsSwapped = swap;
        }

        // Before anything reads the rows in this frame's LateUpdate
        public void Update()
        {
            SyncRows();
        }

        public void LateUpdate()
        {
            if (_city == null || _target == null) return;

            RenderTexture current = _city.targetTexture;
            if (!_city.enabled || current != _target)
            {
                if (!_city.enabled || current != null)
                {
                    // Another mod (e.g. Lumina's DR started later) has taken the city camera.
                    Debug.Log("[Render It! Plus] The city camera was taken by another mod (Lumina?): dynamic resolution turned off");
                    StopSelf();
                    return;
                }
                // For the thumbnail of every save the game gives Camera.main another target and then none: at screen size
                // that is the city camera. It gets ours back before it draws again.
                _city.targetTexture = _target;
                UseRows();
            }

            // Screen or setting changes (also from wheel/keyboard); never while dragging.
            ModConfig cfg = ModConfig.Instance;
            if (Screen.width != _screenW || Screen.height != _screenH ||
                (!Input.GetMouseButton(0) &&
                 (cfg.DynamicResolutionHalfFloat != _halfFloat || Mathf.Clamp(cfg.DynamicResolutionRows, 1, MaxRows) != _requestedRows ||
                  Mathf.Clamp(cfg.DynamicResolutionFilter, 0, 3) != _filter ||
                  Mathf.Abs(ClampFactor(cfg.DynamicResolutionFactor) - _requestedFactor) > 0.011f)))
            {
                Apply();
                if (_target == null) return;
            }

            if (_tagsSwapped)
            {
                Transform src = _city.transform, dst = _presenter.transform;
                dst.position = src.position;
                dst.rotation = src.rotation;
                _presenter.fieldOfView = _city.fieldOfView;
                _presenter.nearClipPlane = _city.nearClipPlane;
                _presenter.farClipPlane = _city.farClipPlane;
                // The city camera draws only its rect (the game leaves out the strip under its toolbar), the presenter
                // covers the screen: the city's projection, with its rect placed in the whole. So a point of the screen
                // gives the game's tools the ray of what is drawn there.
                Rect r = _city.rect;
                _presenter.projectionMatrix = Matrix4x4.TRS(new Vector3(2f * r.x + r.width - 1f, 2f * r.y + r.height - 1f, 0f),
                    Quaternion.identity, new Vector3(r.width, r.height, 1f)) * _city.projectionMatrix;
            }

            // Out of the free camera the game leaves out the strip under its toolbar (rect). That part of the texture is
            // not redrawn, so it is cleared every frame while the rect is reduced.
            if (_clearOnce || _city.rect != UnitRect)
            {
                _clearOnce = false;
                RenderTexture previous = RenderTexture.active;
                RenderTexture.active = _target;
                GL.Clear(true, true, Color.black);
                RenderTexture.active = previous;
            }
        }

        private void StopSelf()
        {
            DisableInConfig();
            Destroy(this);
        }

        private void LogCameras()
        {
            foreach (Camera c in Camera.allCameras)
            {
                Debug.Log("[Render It! Plus] Camera '" + c.name + "' depth " + c.depth + ", target " +
                          (c.targetTexture != null ? c.targetTexture.width + "x" + c.targetTexture.height : "screen") +
                          ", tag " + c.tag);
            }
        }

        private void ReleaseTargets()
        {
            if (_city != null)
            {
                if (_city.targetTexture == _target) _city.targetTexture = null;
                if (_rows != 1) SquareRows();
            }
            _rows = 1;
            CameraUtils.SetRowsPerColumn(1);
            Free(ref _target);
        }

        private static void Free(ref RenderTexture rt)
        {
            if (rt == null) return;
            rt.Release();
            Destroy(rt);
            rt = null;
        }

        public void OnDestroy()
        {
            try
            {
                SetMainCameraSwap(false);
                if (_presenter != null && _present != null) _presenter.RemoveCommandBuffer(CameraEvent.AfterEverything, _present);
                if (_present != null) { _present.Release(); _present = null; }
                ReleaseTargets();
                if (_shape != null) { _shape.Release(); _shapeBack.Release(); _shape = _shapeBack = null; }
                if (_presenter != null) Destroy(_presenter.gameObject);
                if (_resolve != null) { Destroy(_resolve); _resolve = null; }
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] DynamicResolution:OnDestroy -> Exception: " + e.Message);
            }
            if (Instance == this)
            {
                Instance = null;
                if (FactorChanged != null) FactorChanged();   // AA back if it was off for the supersampling
            }
        }
    }
}
