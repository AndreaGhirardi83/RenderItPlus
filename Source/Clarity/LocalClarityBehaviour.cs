// Local Clarity: local contrast and texture on the final image. Written from scratch, MIT.
//
// The effect is the LAST OnRenderImage image effect of the city camera (the CameraController's camera, not
// Camera.main): after the game's tonemapper and LUT, bloom, Render It's anti-aliasing and colour grading, so
// clarity works on the display-referred image like a ReShade effect.
// It used to be a CommandBuffer at CameraEvent.AfterImageEffects reading and writing CameraTarget: when the
// camera draws to the screen that is the D3D backbuffer, and Unity's flip decision for those blits changed when
// the targets were recreated (Alt+Tab), turning the image upside down. Inside OnRenderImage, Graphics.Blit
// handles the orientation of src/dst (dst == null = the screen) itself, and src shares Unity's UV convention
// with _CameraDepthTexture.
//
// This component is the controller (settings, depth mode, ordering); LocalClarityImageEffect is a tiny
// component that only forwards OnRenderImage here, so it can be destroyed and added again to move it to the
// end of the camera's components without losing any state. It is disabled when nothing is to be drawn, so Unity
// skips it and adds no copy.
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace LocalClarity
{
    public class LocalClarityBehaviour : MonoBehaviour
    {
        // Low-resolution level height: about 270 px (1080p / 4), whatever the render size
        const float WorkHeight = 270f;
        const int MaxBlurTaps = 32;
        const int MaxLargeBlurTaps = 48;
        const float LargeRadiusScale = 4f;   // the large level: 4x the radius, computed at half the low resolution
        const float MinTapOffset = 2.15f;     // texture taps at least 3 px apart on the diagonal (2.15 * sqrt 2)
        const float OrderCheckInterval = 1f;

        // Shader passes
        const int PassPrefilter = 0, PassBlurH = 1, PassBlurV = 2, PassCoeffs = 3, PassComposite = 4;

        Camera cam;
        Material mat;
        Material matLarge;   // same shader, own blur size and texel size for the half-size level
        LocalClarityImageEffect effect;
        bool ready;
        float nextOrderCheck;
        bool reportedMove;
        int moves;
        const int MaxMoves = 5;   // another "stay last" effect would make us swap places forever: at most 5 a minute
        const float MoveMemory = 60f;
        float lastMove;
        readonly List<MonoBehaviour> components = new List<MonoBehaviour>();
        static readonly Dictionary<Type, bool> hasOnRenderImage = new Dictionary<Type, bool>();

        // Size the levels were computed for
        int builtW = -1, builtH = -1, builtRows = 1, workW, workH, largeW, largeH, factor;
        RenderTextureFormat workFormat;

        int idParams, idFar, idShape, idDistance, idWorkTexel, idBlur, idCoeffsTex, idCoeffsLargeTex;

        void Awake()
        {
            cam = GetComponent<Camera>();
            idParams = Shader.PropertyToID("_LC_Params");
            idFar = Shader.PropertyToID("_LC_Far");
            idShape = Shader.PropertyToID("_LC_Shape");
            idDistance = Shader.PropertyToID("_LC_Distance");
            idWorkTexel = Shader.PropertyToID("_LC_WorkTexel");
            idBlur = Shader.PropertyToID("_LC_Blur");
            idCoeffsTex = Shader.PropertyToID("_LC_Coeffs");
            idCoeffsLargeTex = Shader.PropertyToID("_LC_CoeffsL");
        }

        void Start()
        {
            Shader shader = LocalClarityModule.LoadShader(LocalClarityModule.ClarityShaderName);
            if (shader == null || cam == null) { enabled = false; return; }
            mat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            matLarge = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            // 32-bit floats: var = mean(L^2) - mean(L)^2 cancels, and with half floats (L^2 up to ~100, step
            // ~0.06) the error in dark areas is as large as the edge threshold itself. Three channels: the means
            // and the share of non-sky pixels they were taken over. The buffers are tiny.
            workFormat = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBFloat) ? RenderTextureFormat.ARGBFloat
                       : RenderTextureFormat.ARGBHalf;
            ready = true;
            AddEffect();
            LocalClarityModule.LogCameraReport(cam);
        }

        void AddEffect()
        {
            effect = cam.gameObject.AddComponent<LocalClarityImageEffect>();
            effect.Owner = this;
            effect.enabled = false;   // LateUpdate turns it on when there is something to draw
        }

        void RemoveEffect()
        {
            if (effect == null) return;
            effect.enabled = false;    // Destroy is deferred to the end of the frame: no second run meanwhile
            effect.Owner = null;
            Destroy(effect);
            effect = null;
        }

        void OnDisable()
        {
            if (effect != null) effect.enabled = false;
        }

        void OnDestroy()
        {
            RemoveEffect();
            if (mat != null) { Destroy(mat); mat = null; }
            if (matLarge != null) { Destroy(matLarge); matLarge = null; }
        }

        static bool Wanted(LocalClaritySettings s)
        {
            return s.Enabled && (s.LocalContrast != 0f || s.LargeContrast != 0f || s.Texture != 0f || s.HighlightDetail != 0f || s.View != ClarityDebugView.Off
                                 || (s.DistanceFade && (s.FarLocalContrast != 0f || s.FarTexture != 0f)));
        }

        // Enable, disable and reorder only here, outside rendering.
        void LateUpdate()
        {
            if (!ready) return;
            LocalClaritySettings s = LocalClaritySettings.Instance;

            if (effect == null) AddEffect();   // destroyed by someone else

            // Nothing to draw: the image effect is disabled, Unity skips it (no copy, no GPU work)
            if (!Wanted(s) || (LocalClarityModule.Suspended != null && LocalClarityModule.Suspended()))
            { effect.enabled = false; return; }

            // The composite skips the sky by its depth. Free in the game's legacy deferred path; the flag is never
            // taken back: SMAA, FXAA Plus and GTAO on the same camera set it once and rely on it.
            if ((cam.depthTextureMode & DepthTextureMode.Depth) == 0) cam.depthTextureMode |= DepthTextureMode.Depth;
            effect.enabled = true;

            if (moves > 0 && Time.unscaledTime - lastMove > MoveMemory) moves = 0;   // quiet for a minute: allowed again
            if (moves < MaxMoves && Time.unscaledTime >= nextOrderCheck)
            {
                nextOrderCheck = Time.unscaledTime + OrderCheckInterval;
                if (EffectAfterOurs())
                {
                    // Another image effect was added after ours: move ours to the end, so clarity stays the last step.
                    RemoveEffect();
                    AddEffect();
                    effect.enabled = true;
                    lastMove = Time.unscaledTime;
                    if (++moves == MaxMoves)
                        Debug.LogWarning("[Local Clarity] Moved to the end " + MaxMoves + " times in a row: another effect keeps moving itself last; pausing for a minute");
                    if (!reportedMove)
                    {
                        reportedMove = true;
                        Debug.Log("[Local Clarity] Another image effect was added after clarity: moved clarity back to the end");
                        LocalClarityModule.LogCameraReport(cam);
                    }
                }
            }
        }

        // Is any image effect (a MonoBehaviour declaring OnRenderImage) after ours on the camera? Disabled ones count
        // too (Render It! Plus adds SMAA and FXAA Plus disabled and turns them on later): clarity stays after them.
        bool EffectAfterOurs()
        {
            cam.GetComponents(components);
            bool after = false, found = false;
            for (int i = 0; i < components.Count; i++)
            {
                MonoBehaviour mb = components[i];
                if (mb == null) continue;
                if (mb == effect) { found = true; continue; }
                if (found && HasOnRenderImage(mb.GetType())) { after = true; break; }
            }
            components.Clear();
            return after;
        }

        internal static bool HasOnRenderImage(Type t)
        {
            bool has;
            if (hasOnRenderImage.TryGetValue(t, out has)) return has;
            has = false;
            for (Type k = t; k != null && k != typeof(MonoBehaviour); k = k.BaseType)
            {
                if (k.GetMethod("OnRenderImage", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly) != null)
                {
                    has = true;
                    break;
                }
            }
            hasOnRenderImage[t] = has;
            return has;
        }

        // The distance fade is applied only when the far gains differ from the near ones (or to show the Weight view)
        static bool UsesFade(LocalClaritySettings s)
        {
            return s.FarDiffers || (s.DistanceFade && s.View == ClarityDebugView.Weight);
        }

        // Inside OnRenderImage src and _CameraDepthTexture share Unity's UV convention: Auto = Normal.
        // Flipped stays as a manual override if the Weight view shows blue at the bottom of the screen.
        static bool FlipDepth(LocalClaritySettings s)
        {
            return s.DepthOrientation == DepthOrientation.Flipped;
        }

        // rows: rows of pixels per column (CameraUtils.RowsPerColumn); the low-resolution texels are square
        void UpdateSize(int w, int h, int rows)
        {
            if (w == builtW && h == builtH && rows == builtRows) return;
            factor = Mathf.Max(2, Mathf.RoundToInt(h / (WorkHeight * rows)));
            int factorY = factor * rows;
            workW = Mathf.Max(1, (w + factor - 1) / factor);
            workH = Mathf.Max(1, (h + factorY - 1) / factorY);
            largeW = Mathf.Max(1, (workW + 1) / 2);
            largeH = Mathf.Max(1, (workH + 1) / 2);
            builtW = w; builtH = h; builtRows = rows;
            mat.SetVector(idWorkTexel, new Vector4(1f / workW, 1f / workH, 1f / w, (float)rows / h));
            matLarge.SetVector(idWorkTexel, new Vector4(1f / largeW, 1f / largeH, 0f, 0f));
            sizeChangedAt = Time.realtimeSinceStartup;
            sizeLogPending = true;
        }

        // The size is logged once it has been stable for a second (no spam while dynamic resolution is dragged)
        float sizeChangedAt;
        bool sizeLogPending;
        void LogSizeIfSettled()
        {
            if (!sizeLogPending || Time.realtimeSinceStartup - sizeChangedAt < 1f) return;
            sizeLogPending = false;
            Debug.Log("[Local Clarity] Size: " + builtW + "x" + builtH + ", low resolution " + workW + "x" + workH + " (1/" + factor + "), large "
                + largeW + "x" + largeH);
        }

        // The large level is computed only when its gain is not zero (near or far: the far one is a ratio of it)
        bool useLarge;

        void SetProperties(LocalClaritySettings s)
        {
            float scale = builtH / (1080f * builtRows);   // sizes are given at 1080p and follow the render height

            mat.SetVector(idParams, new Vector4(
                Mathf.Clamp(s.LocalContrast, LocalClaritySettings.GainMin, LocalClaritySettings.GainMax),
                Mathf.Clamp(s.Texture, LocalClaritySettings.GainMin, LocalClaritySettings.GainMax),
                Mathf.Clamp01(s.ShadowProtection),
                QualitySettings.activeColorSpace == ColorSpace.Linear ? 0f : 1f));

            float edge = Mathf.Clamp(s.EdgeThreshold, LocalClaritySettings.EdgeMin, LocalClaritySettings.EdgeMax);
            // Texture taps: about 1 px at 1080p scaled with the height, but never closer than 3 px on the diagonal
            // (finer detail only aliases and crawls without TAA)
            mat.SetVector(idShape, new Vector4(edge * edge, Mathf.Max(MinTapOffset, scale), Mathf.Clamp01(s.HighlightDetail), (float)s.View));

            float start = Mathf.Max(0f, s.FadeStart);
            float range = Mathf.Max(LocalClaritySettings.FadeMinRange, s.FadeEnd - start);
            // The large scale follows the local contrast with distance: scaled by far / near local contrast
            float lc = Mathf.Clamp(s.LocalContrast, LocalClaritySettings.GainMin, LocalClaritySettings.GainMax);
            float farLc = Mathf.Clamp(s.FarLocalContrast, LocalClaritySettings.GainMin, LocalClaritySettings.GainMax);
            float large = Mathf.Clamp(s.LargeContrast, LocalClaritySettings.GainMin, LocalClaritySettings.GainMax);
            useLarge = large != 0f;
            // faded in with |lc|, so the ratio does not jump while dragging Local contrast through zero
            float farRatio = Mathf.Abs(lc) > 1e-4f
                ? Mathf.Lerp(1f, Mathf.Clamp(farLc / lc, -1f, 2f), Mathf.InverseLerp(0.02f, 0.1f, Mathf.Abs(lc)))
                : 1f;
            mat.SetVector(idFar, new Vector4(
                farLc,
                Mathf.Clamp(s.FarTexture, LocalClaritySettings.GainMin, LocalClaritySettings.GainMax),
                large, large * farRatio));
            mat.SetVector(idDistance, new Vector4(UsesFade(s) ? 1f : 0f, start, 1f / range, FlipDepth(s) ? 1f : 0f));

            // Radius = 2 sigma, in pixels at 1080p; converted to low-resolution texels
            float sigma = Mathf.Max(0.5f, Mathf.Clamp(s.Radius, LocalClaritySettings.RadiusMin, LocalClaritySettings.RadiusMax) * 0.5f * scale / factor);
            int taps = Mathf.Min(MaxBlurTaps, Mathf.CeilToInt(3f * sigma));
            mat.SetVector(idBlur, new Vector4(sigma, taps, 0f, 0f));

            // Large level: 4x the radius, in texels of the half-size level. A tighter edge threshold: its wide
            // window would otherwise leak a faint halo onto the sky beside dark buildings.
            float sigmaL = Mathf.Max(0.5f, Mathf.Clamp(s.Radius, LocalClaritySettings.RadiusMin, LocalClaritySettings.RadiusMax) * LargeRadiusScale * 0.5f * scale / (2f * factor));
            int tapsL = Mathf.Min(MaxLargeBlurTaps, Mathf.CeilToInt(3f * sigmaL));
            matLarge.SetVector(idShape, new Vector4(edge * edge * 0.25f, 0f, 0f, 0f));
            matLarge.SetVector(idBlur, new Vector4(sigmaL, tapsL, 0f, 0f));
        }

        // Called by LocalClarityImageEffect.OnRenderImage: reads src, writes dst (null = the screen)
        internal void Render(RenderTexture src, RenderTexture dst)
        {
            if (!ready || mat == null || src == null) { Graphics.Blit(src, dst); return; }
            LocalClaritySettings s = LocalClaritySettings.Instance;
            UpdateSize(src.width, src.height, RenderIt.CameraUtils.RowsPerColumn);
            LogSizeIfSettled();
            SetProperties(s);

            RenderTexture a = RenderTexture.GetTemporary(workW, workH, 0, workFormat, RenderTextureReadWrite.Linear);
            RenderTexture b = RenderTexture.GetTemporary(workW, workH, 0, workFormat, RenderTextureReadWrite.Linear);
            a.filterMode = b.filterMode = FilterMode.Bilinear;
            // Clamp: a pooled temporary keeps whatever wrap mode it had; Repeat would blend the opposite screen border into
            // the composite's bilinear reads along the edges (the shader also keeps its own taps inside)
            a.wrapMode = b.wrapMode = TextureWrapMode.Clamp;
            RenderTexture c = null, d = null;

            // Guided filter at low resolution, over non-sky pixels only: weighted mean and mean of squares and
            // their weight, blurred; then a, b (weighted again), blurred again
            Graphics.Blit(src, a, mat, PassPrefilter);
            if (useLarge)
            {
                c = RenderTexture.GetTemporary(largeW, largeH, 0, workFormat, RenderTextureReadWrite.Linear);
                d = RenderTexture.GetTemporary(largeW, largeH, 0, workFormat, RenderTextureReadWrite.Linear);
                c.filterMode = d.filterMode = FilterMode.Bilinear;
                c.wrapMode = d.wrapMode = TextureWrapMode.Clamp;
                Graphics.Blit(a, c);   // half size, bilinear: the 2x2 average of the weighted means
            }
            Graphics.Blit(a, b, mat, PassBlurH);
            Graphics.Blit(b, a, mat, PassBlurV);
            Graphics.Blit(a, b, mat, PassCoeffs);
            Graphics.Blit(b, a, mat, PassBlurH);
            Graphics.Blit(a, b, mat, PassBlurV);

            if (useLarge)
            {
                // The same guided filter on the half-size level, with the large blur
                Graphics.Blit(c, d, matLarge, PassBlurH);
                Graphics.Blit(d, c, matLarge, PassBlurV);
                Graphics.Blit(c, d, matLarge, PassCoeffs);
                Graphics.Blit(d, c, matLarge, PassBlurH);
                Graphics.Blit(c, d, matLarge, PassBlurV);
            }

            mat.SetTexture(idCoeffsTex, b);
            mat.SetTexture(idCoeffsLargeTex, d);   // null when not used: the shader does not read it then
            Graphics.Blit(src, dst, mat, PassComposite);
            mat.SetTexture(idCoeffsTex, null);
            mat.SetTexture(idCoeffsLargeTex, null);

            RenderTexture.ReleaseTemporary(a);
            RenderTexture.ReleaseTemporary(b);
            if (c != null) RenderTexture.ReleaseTemporary(c);
            if (d != null) RenderTexture.ReleaseTemporary(d);
        }
    }

    // Only forwards OnRenderImage to the controller; destroyed and added again to stay the last image effect.
    public class LocalClarityImageEffect : MonoBehaviour
    {
        internal LocalClarityBehaviour Owner;

        void OnRenderImage(RenderTexture src, RenderTexture dst)
        {
            if (Owner != null) Owner.Render(src, dst);
            else Graphics.Blit(src, dst);
        }
    }
}
