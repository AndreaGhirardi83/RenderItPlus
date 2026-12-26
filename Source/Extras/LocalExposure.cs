// Local exposure for Render It! Plus. Written from scratch, MIT (model: see LocalExposure.shader).
//
// CommandBuffer on the city camera at CameraEvent.BeforeImageEffects, kept after the aerial perspective
// (same event): the image is still HDR there, before the vanilla tonemapper, Render It's bloom/colour grading
// and AgX. Attached and detached only in LateUpdate; rebuilt in OnPreCull only when the render size or format
// changes; per frame only material properties. Off = detached = no GPU work.
using UnityEngine;
using UnityEngine.Rendering;

namespace RenderIt.Extras
{
    public class LocalExposure : MonoBehaviour
    {
        const CameraEvent Event = CameraEvent.BeforeImageEffects;
        const float WorkHeight = 270f;   // low-resolution level: about 1080p / 4
        const int MaxBlurTaps = 32;
        const int PassPrefilter = 0, PassBlurH = 1, PassBlurV = 2, PassCoeffs = 3, PassComposite = 4, PassAdapt = 5, PassDown = 6;
        const int MaxDownSteps = 8;

        Camera cam;
        Material mat;
        CommandBuffer cb;
        bool attached;
        int lastCommandBufferCount = -1;

        int builtW = -1, builtH = -1, builtRows = 1, workW, workH, factor;
        RenderTextureFormat builtCopyFormat;
        RenderTextureFormat workFormat;
        RenderTexture average;
        bool resetAverage = true;

        int idParams, idShape, idMisc, idNear, idScreen, idWorkTexel, idBlur, idCoeffs, idAvg, idCopy, idA, idB, idDownTexel;
        int[] idDown = new int[MaxDownSteps];

        void Awake()
        {
            cam = GetComponent<Camera>();
            idParams = Shader.PropertyToID("_RIPLE_Params");
            idShape = Shader.PropertyToID("_RIPLE_Shape");
            idMisc = Shader.PropertyToID("_RIPLE_Misc");
            idNear = Shader.PropertyToID("_RIPLE_Near");
            idScreen = Shader.PropertyToID("_RIPLE_Screen");
            idWorkTexel = Shader.PropertyToID("_RIPLE_WorkTexel");
            idBlur = Shader.PropertyToID("_RIPLE_Blur");
            idCoeffs = Shader.PropertyToID("_RIPLE_Coeffs");
            idDownTexel = Shader.PropertyToID("_RIPLE_DownTexel");
            for (int i = 0; i < MaxDownSteps; i++) idDown[i] = Shader.PropertyToID("_RIPLE_Down" + i);
            idAvg = Shader.PropertyToID("_RIPLE_Avg");
            idCopy = Shader.PropertyToID("_RIPLE_Copy");
            idA = Shader.PropertyToID("_RIPLE_WorkA");
            idB = Shader.PropertyToID("_RIPLE_WorkB");
        }

        void Start()
        {
            Shader shader = RenderItPlusBundle.LoadShader("Assets/RenderItPlus/LocalExposure.shader");
            if (shader == null || cam == null) { enabled = false; return; }
            mat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            cb = new CommandBuffer { name = "Render It! Plus - local exposure" };
            // 32-bit floats: var = mean(L^2) - mean(L)^2 cancels badly in half precision.
            workFormat = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGFloat) ? RenderTextureFormat.RGFloat
                       : SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBFloat) ? RenderTextureFormat.ARGBFloat
                       : RenderTextureFormat.ARGBHalf;
        }

        void OnDisable()
        {
            Detach();
        }

        void OnDestroy()
        {
            ReleaseTextures();
            if (cb != null) { cb.Release(); cb = null; }
            if (mat != null) { Destroy(mat); mat = null; }
        }

        void Detach()
        {
            if (attached && cam != null && cb != null) cam.RemoveCommandBuffer(Event, cb);
            attached = false;
        }

        void ReleaseTextures()
        {
            if (average != null) { average.Release(); Destroy(average); average = null; }
        }

        // A new render texture has undefined content, and the adaptation pass blends into it: a NaN or infinity
        // there would survive even a blend weight of 1 (0 x NaN = NaN) and stay in the average for good.
        void ClearAverage()
        {
            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = average;
            GL.Clear(false, true, Color.clear);
            RenderTexture.active = prev;
        }

        // Attach and detach only here, outside rendering.
        void LateUpdate()
        {
            if (cb == null) return;
            ModConfig c = ModConfig.Instance;
            bool want = c.LocalExposureEnabled && !MasterSwitch.Off;
            if (!want) { Detach(); return; }

            // The persistent 1x1 average is lost with the device (Alt+Tab in exclusive full screen): create it again,
            // cleared (see ClearAverage), and let the first measurement replace it at once.
            if (average != null && !average.IsCreated()) { average.Create(); ClearAverage(); resetAverage = true; }

            if (!attached)
            {
                cam.AddCommandBuffer(Event, cb);
                attached = true;
                // "Weaker up close" reads the depth (free in deferred, already requested by GTAO/AA): ask for it anyway
                cam.depthTextureMode |= DepthTextureMode.Depth;
                resetAverage = true;
                lastCommandBufferCount = cam.commandBufferCount;
            }
            else if (cam.commandBufferCount != lastCommandBufferCount)
            {
                // Another buffer was added or removed (e.g. the aerial perspective switched on): move ours to the
                // end of the list, so local exposure always runs after the aerial perspective.
                cam.RemoveCommandBuffer(Event, cb);
                cam.AddCommandBuffer(Event, cb);
                lastCommandBufferCount = cam.commandBufferCount;
            }
        }

        void OnPreCull()
        {
            if (!attached) return;
            ModConfig c = ModConfig.Instance;

            int w = cam.pixelWidth, h = cam.pixelHeight;
            // HDR camera: the intermediate buffer is HDR even when the target (e.g. 8-bit dynamic resolution) is not
            RenderTextureFormat copyFormat = cam.allowHDR ? RenderTextureFormat.DefaultHDR
                                           : (cam.targetTexture != null ? cam.targetTexture.format : RenderTextureFormat.Default);
            int rows = CameraUtils.RowsPerColumn;
            if (w != builtW || h != builtH || rows != builtRows || copyFormat != builtCopyFormat) Build(w, h, rows, copyFormat);

            float scale = builtH / (1080f * builtRows);
            bool gamma = QualitySettings.activeColorSpace != ColorSpace.Linear;
            mat.SetVector(idParams, new Vector4(
                Mathf.Clamp(c.LocalExposureHighlightContrast, 0.1f, 1.5f),
                Mathf.Clamp(c.LocalExposureShadowContrast, 0.1f, 1.5f),
                Mathf.Clamp(c.LocalExposureDetail, 0f, 3f),
                gamma ? 1f : 0f));
            mat.SetVector(idShape, new Vector4(
                Mathf.Clamp(c.LocalExposureHighlightStart, -2f, 4f),
                Mathf.Clamp(c.LocalExposureShadowStart, 0f, 4f),
                1f,
                Mathf.Clamp(c.LocalExposureView, 0, 2)));

            float edge = Mathf.Clamp(c.LocalExposureEdge, 0.1f, 4f);
            float tau = Mathf.Max(c.LocalExposureAdaptation, 0.01f);
            float adapt = resetAverage ? 1f : 1f - Mathf.Exp(-Time.unscaledDeltaTime / tau);
            resetAverage = false;
            mat.SetVector(idMisc, new Vector4(edge * edge, 0f, adapt, 0f));

            // Weaker highlight compression near the camera: a sunlit wall right in front of the viewer may stay a little
            // dazzling (street view), while seen from the air it is pulled down fully. Blend on eye depth (m), smoothstep
            // from NearDistance (up-close contrast) to FarDistance ("Highlight contrast"). x = 0 skips the depth read.
            float nearD = Mathf.Clamp(c.LocalExposureNearDistance, 0f, 5000f);
            float farD = Mathf.Max(Mathf.Clamp(c.LocalExposureFarDistance, 1f, 10000f), nearD + 1f);
            mat.SetVector(idNear, new Vector4(
                c.LocalExposureNearEnabled ? 1f : 0f,
                Mathf.Clamp(c.LocalExposureNearHighlightContrast, 0.1f, 1.5f),
                nearD,
                1f / (farD - nearD)));

            // Radius = 2 sigma, in pixels at 1080p, converted to low-resolution texels
            float sigma = Mathf.Max(0.5f, Mathf.Clamp(c.LocalExposureRadius, 8f, 80f) * 0.5f * scale / factor);
            int taps = Mathf.Min(MaxBlurTaps, Mathf.CeilToInt(3f * sigma));
            mat.SetVector(idBlur, new Vector4(sigma, taps, 0f, 0f));
        }

        // rows: rows of pixels per column (CameraUtils.RowsPerColumn); the low-resolution texels are square
        void Build(int w, int h, int rows, RenderTextureFormat copyFormat)
        {
            bool logIt = builtW < 0;   // log the first build only (resizes happen with dynamic resolution)
            factor = Mathf.Max(2, Mathf.RoundToInt(h / (WorkHeight * rows)));
            int factorY = factor * rows;
            workW = Mathf.Max(1, (w + factor - 1) / factor);
            workH = Mathf.Max(1, (h + factorY - 1) / factorY);
            builtW = w; builtH = h; builtRows = rows; builtCopyFormat = copyFormat;
            // Persistent 1x1 average (its history is the time smoothing). RFloat: in half precision small
            // per-frame steps would be lost and the pivot would stick.
            ReleaseTextures();
            RenderTextureFormat avgFormat = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RFloat) ? RenderTextureFormat.RFloat : workFormat;
            average = new RenderTexture(1, 1, 0, avgFormat, RenderTextureReadWrite.Linear)
            {
                name = "RenderItPlus LocalExposure average",
                filterMode = FilterMode.Point,
                hideFlags = HideFlags.HideAndDontSave
            };
            average.Create();
            ClearAverage();
            resetAverage = true;

            mat.SetVector(idWorkTexel, new Vector4(1f / workW, 1f / workH, rows, 0f));
            mat.SetVector(idScreen, new Vector4(1f / w, 1f / h, 0f, 0f));
            mat.SetTexture(idAvg, average);

            cb.Clear();
            cb.GetTemporaryRT(idCopy, -1, -1, 0, FilterMode.Bilinear, copyFormat);
            cb.GetTemporaryRT(idA, workW, workH, 0, FilterMode.Bilinear, workFormat);
            cb.GetTemporaryRT(idB, workW, workH, 0, FilterMode.Bilinear, workFormat);
            cb.Blit(BuiltinRenderTextureType.CameraTarget, idCopy);

            // Low resolution: moments (mean L, mean L^2) and guided filter coefficients
            cb.Blit(idCopy, idA, mat, PassPrefilter);

            // Frame average: 4x4 reductions down to 1x1, then blended into the persistent average
            int dw = workW, dh = workH, steps = 0;
            RenderTargetIdentifier src = idA;
            while ((dw > 1 || dh > 1) && steps < MaxDownSteps)
            {
                int nw = Mathf.Max(1, (dw + 3) / 4), nh = Mathf.Max(1, (dh + 3) / 4);
                cb.GetTemporaryRT(idDown[steps], nw, nh, 0, FilterMode.Bilinear, workFormat);
                cb.SetGlobalVector(idDownTexel, new Vector4(1f / nw, 1f / nh, 0f, 0f));
                cb.Blit(src, idDown[steps], mat, PassDown);
                src = idDown[steps];
                dw = nw; dh = nh; steps++;
            }
            cb.Blit(src, average, mat, PassAdapt);
            for (int i = 0; i < steps; i++) cb.ReleaseTemporaryRT(idDown[i]);

            cb.Blit(idA, idB, mat, PassBlurH);
            cb.Blit(idB, idA, mat, PassBlurV);
            cb.Blit(idA, idB, mat, PassCoeffs);
            cb.Blit(idB, idA, mat, PassBlurH);
            cb.Blit(idA, idB, mat, PassBlurV);

            cb.SetGlobalTexture(idCoeffs, idB);
            cb.Blit(idCopy, BuiltinRenderTextureType.CameraTarget, mat, PassComposite);

            cb.ReleaseTemporaryRT(idA);
            cb.ReleaseTemporaryRT(idB);
            cb.ReleaseTemporaryRT(idCopy);

            if (logIt) Debug.Log("[Render It! Plus] Local exposure: " + w + "x" + h + ", low resolution " + workW + "x" + workH + " (1/" + factor + ")");
        }
    }
}
