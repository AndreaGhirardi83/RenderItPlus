// Physical Bloom: lens bloom on the HDR scene, before the game's tonemapper. Written from scratch, MIT.
//
// One CommandBuffer on the city camera at CameraEvent.BeforeImageEffects: after opaque and transparent
// objects (water, RealGlass glass) and after Render It! Plus's aerial perspective, before its local exposure
// (lens light first, then the tone operations), before the game's bloom, tonemapper and LUT and before Render
// It's anti-aliasing and colour grading.
// The buffer is rebuilt only when the level sizes, the composite path, the spikes' on/off, ray count and texture
// size, or the glint focus on/off change, outside rendering (LateUpdate). Everything the sliders change is a
// shader global set once per frame in OnPreCull.
// Sun test (option "only where the sun reaches", on by default): a reflection of the sun cannot be where the sun
// does not reach, but the game draws some (car windows, through Real Glass) without their shadow. A second
// buffer, on the game's sun at LightEvent.AfterScreenspaceMask, copies the sun's screen-space shadow mask into a
// small texture of ours (pass 16) while the city camera renders; the bloom then expands highlights and makes
// spike sources only as far as the sun reaches. By day only: the test fades out with the sun between 6 and 2
// degrees above the horizon, so street lights and lit windows keep their rays at dusk and at night. Recorded once
// (when the light or the texture changes), kept last among the light's buffers at that event (the copy changes
// the active target, which a buffer drawing into the mask after it would otherwise follow); per frame only
// globals. A copy the game did not refresh this time (no shadows drawn) is told apart by a stamp and not used.
using UnityEngine;
using UnityEngine.Rendering;

namespace PhysicalBloom
{
    public class PhysicalBloomBehaviour : MonoBehaviour
    {
        const CameraEvent Event = CameraEvent.BeforeImageEffects;
        const int MaxLevels = 8;
        const int MinLevelSize = 8;

        // Shader passes
        const int PassPrefilter = 0, PassDown = 1, PassUp = 2, PassBlend = 3, PassCopy = 4;
        const int PassStreakPrefilter = 5, PassStreak = 6, PassStreakAdd = 7;
        const int PassFocusMaxH = 8, PassFocusPeakV = 9, PassBoxH = 10, PassBoxV = 11, PassFocusShareH = 12,
                  PassFocusGatherV = 13, PassFocusEnlarge = 14, PassStreakGate = 15, PassSunMask = 16, PassCount = 17;

        // Diffraction spikes: the widest texture they work on, and the most bands per ray. On a 1024-wide texture
        // a ray is 4 bands with tap spacing 1, 4, 16, 64 texels; wider textures (up to 2048) keep the same length
        // on screen with 5 bands.
        const int MaxStreakWidth = 2048;
        const int MaxStreakBands = 5;
        // The spikes' threshold and focus always work on a grid this wide, whatever the bloom's Quality, so the
        // same glints make the same rays at every Quality
        const int SpikeSourceWidth = 1024;
        // Fewest bilinear taps across a texel of the bloom's base level and of the spikes' half-texel grid
        const int MinBloomTaps = 4, MinSpikeTaps = 2;

        // Sun test: sine of the sun's height where it starts (6 degrees: fully on above) and where it is gone
        // (2 degrees); below a light shadow strength there is no shadow to go by
        const float SunTestFullSin = 0.1045f, SunTestOffSin = 0.0349f, MinShadowStrength = 0.05f;
        const int SunOrderCheckFrames = 30;

        // Buffers of other mods that must run after the bloom on the same event (matched by name)
        static readonly string[] RunAfterBloom = { "local exposure" };

        enum Composite { Blend, Copy }

        Camera cam;
        Material mat;
        CommandBuffer cb;
        bool attached;
        int lastCommandBufferCount = -1;
        bool reportedAgain;

        // State the buffer was built for
        int builtBaseW = -1, builtBaseH = -1, levelCount;
        Composite builtComposite;
        int builtSpikes = -1;            // ray count the buffer was built with, 0 = no spikes
        int builtStreakW = -1, builtStreakH = -1;
        int builtSourceW = 1;            // width of the spikes' source grid
        bool builtBloomFocus, builtSpikeFocus;
        int streakBands = 4;
        float streakRatio = 4f;          // length ratio from one band to the next
        bool focusSupported;             // the focus needs a 32-bit float work texture (exact peak test)

        int nextOrderCheck;              // our place among the camera's buffers, looked at every 300 frames

        // Sun test: the buffer on the sun, the light it is on, our copy of the mask and a clip-space quad for it
        CommandBuffer cbSun;
        Light sunAttached;
        RenderTexture sunMask;
        RenderTexture sunRecorded;        // the copy the buffer on the sun was recorded with
        Mesh quad;
        int sunBufferCount = -1;          // the light's buffer count when ours was put last
        int nextSunOrderCheck;
        Vector4 sunGlobal;                // _PB_Sun as set for this render; y = pass 16 draws (cleared in OnPostRender)

        // The game's own bloom (UnityStandardAssets.ImageEffects.Bloom), turned off while ours is on
        Behaviour gameBloom;
        bool gameBloomTouched, gameBloomWasEnabled;

        int idParams, idPrefilter, idSrcTexel, idBloomTexel, idShape, idTaps, idHighlights, idSceneTex;
        int idStreak, idStreak2, idStreakPass, idStreakTex, idStreakSrc, idStreakA, idStreakB, idStreakSum, idStreakBase, idStreakHalf;
        int idFocusBloom, idFocusSpikes, idFocusPass, idFocusSrc, idPrefiltered, idFocusPeak, idFocusCover, idFocusOut;
        int idSun, idSunSrc, idSunMask, idSunMaskTexel;
        readonly int[] idLevel = new int[MaxLevels];
        // Work textures of the glint focus, one name for each of its two runs (0 bloom, 1 spikes): see Focus
        readonly int[] idWorkTmp = new int[2], idWorkPeak = new int[2], idWorkBox = new int[2],
            idWorkCover = new int[2], idWorkShare = new int[2];

        void Awake()
        {
            cam = GetComponent<Camera>();
            PhysicalBloomSettings.Instance.View = BloomDebugView.Off;   // a debug view is not kept from one city to the next
            idParams = Shader.PropertyToID("_PB_Params");
            idPrefilter = Shader.PropertyToID("_PB_Prefilter");
            idSrcTexel = Shader.PropertyToID("_PB_SrcTexel");
            idBloomTexel = Shader.PropertyToID("_PB_BloomTexel");
            idShape = Shader.PropertyToID("_PB_Shape");
            idTaps = Shader.PropertyToID("_PB_Taps");
            idHighlights = Shader.PropertyToID("_PB_Highlights");
            idSceneTex = Shader.PropertyToID("_PB_SceneTex");
            idStreak = Shader.PropertyToID("_PB_Streak");
            idStreak2 = Shader.PropertyToID("_PB_Streak2");
            idStreakPass = Shader.PropertyToID("_PB_StreakPass");
            idStreakTex = Shader.PropertyToID("_PB_StreakTex");
            idStreakSrc = Shader.PropertyToID("_PB_StreakSrc");
            idStreakA = Shader.PropertyToID("_PB_StreakA");
            idStreakB = Shader.PropertyToID("_PB_StreakB");
            idStreakSum = Shader.PropertyToID("_PB_StreakSum");
            idStreakBase = Shader.PropertyToID("_PB_StreakBase");
            idStreakHalf = Shader.PropertyToID("_PB_StreakHalf");
            idFocusBloom = Shader.PropertyToID("_PB_FocusBloom");
            idFocusSpikes = Shader.PropertyToID("_PB_FocusSpikes");
            idFocusPass = Shader.PropertyToID("_PB_FocusPass");
            idFocusSrc = Shader.PropertyToID("_PB_FocusSrc");
            idPrefiltered = Shader.PropertyToID("_PB_Prefiltered");
            idFocusPeak = Shader.PropertyToID("_PB_FocusPeak");
            idFocusCover = Shader.PropertyToID("_PB_FocusCover");
            idFocusOut = Shader.PropertyToID("_PB_FocusOut");
            for (int i = 0; i < 2; i++)
            {
                string run = i == 0 ? "_PB_Bloom" : "_PB_Spike";
                idWorkTmp[i] = Shader.PropertyToID(run + "FocusTmp");
                idWorkPeak[i] = Shader.PropertyToID(run + "FocusPeak");
                idWorkBox[i] = Shader.PropertyToID(run + "FocusBox");
                idWorkCover[i] = Shader.PropertyToID(run + "FocusCover");
                idWorkShare[i] = Shader.PropertyToID(run + "FocusShare");
            }
            for (int i = 0; i < MaxLevels; i++) idLevel[i] = Shader.PropertyToID("_PB_Level" + i);
            idSun = Shader.PropertyToID("_PB_Sun");
            idSunSrc = Shader.PropertyToID("_PB_SunSrc");
            idSunMask = Shader.PropertyToID("_PB_SunMask");
            idSunMaskTexel = Shader.PropertyToID("_PB_SunMaskTexel");
        }

        void Start()
        {
            Shader shader = PhysicalBloomModule.LoadShader();
            if (shader == null || cam == null) { enabled = false; return; }
            mat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            if (mat.passCount != PassCount)
            {
                // a bundle from another version of the mod: its pass numbers would not match these
                Debug.LogError("[Physical Bloom] The shader has " + mat.passCount + " passes, " + PassCount + " expected: reinstall the mod");
                Destroy(mat); mat = null; enabled = false; return;
            }
            cb = new CommandBuffer { name = "Physical Bloom" };
            cbSun = new CommandBuffer { name = "Physical Bloom - sun mask" };
            quad = RenderIt.Extras.ContactShadows.BuildQuad();
            Shader.SetGlobalVector(idSun, Vector4.zero);
            gameBloom = FindGameBloom(cam);
            // The focus compares exact maxima: without a 32-bit float texture several texels of one spot could
            // pass as its peak, so it stays off
            focusSupported = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBFloat);
            if (!focusSupported) Debug.LogWarning("[Physical Bloom] No 32-bit float render textures: glint focus is off");
            PhysicalBloomModule.LogCameraReport(cam);
            if (!cam.allowHDR)
                Debug.LogWarning("[Physical Bloom] The camera is not HDR: the bloom only sees values up to 1 and will mostly soften the image");
        }

        // By full type name: GetComponent("Bloom") would match any class called Bloom
        static Behaviour FindGameBloom(Camera c)
        {
            foreach (MonoBehaviour mb in c.GetComponents<MonoBehaviour>())
            {
                if (mb != null && mb.GetType().FullName == "UnityStandardAssets.ImageEffects.Bloom") return mb;
            }
            return null;
        }

        void OnDisable()
        {
            Detach();
            AttachSun(null);
            RestoreGameBloom();
        }

        void OnDestroy()
        {
            Detach();
            AttachSun(null);
            RestoreGameBloom();
            if (cb != null) { cb.Release(); cb = null; }
            if (cbSun != null) { cbSun.Release(); cbSun = null; }
            if (quad != null) { Destroy(quad); quad = null; }
            if (mat != null) { Destroy(mat); mat = null; }
        }

        void Detach()
        {
            if (attached && cam != null && cb != null) cam.RemoveCommandBuffer(Event, cb);
            attached = false;
        }

        void RestoreGameBloom()
        {
            if (gameBloomTouched && gameBloom != null) gameBloom.enabled = gameBloomWasEnabled;
            gameBloomTouched = false;
        }

        // Attach, detach and rebuild only here, outside rendering.
        void LateUpdate()
        {
            if (cb == null) return;
            PhysicalBloomSettings s = PhysicalBloomSettings.Instance;

            // Nothing to draw: no GPU work at all
            int spikes = SpikesWanted(s);
            bool want = s.Enabled && (s.Intensity > 0f || spikes > 0 || s.View != BloomDebugView.Off);

            // The game's bloom: off while ours is on (the option can be unticked to compare)
            if (gameBloom != null)
            {
                if (want && s.DisableGameBloom)
                {
                    if (!gameBloomTouched) { gameBloomWasEnabled = gameBloom.enabled; gameBloomTouched = true; }
                    // Found on again: someone else (e.g. a Render It! Plus profile) wants it, so restore it on later.
                    // (Turned off elsewhere while ours is on cannot be told apart: it is restored as it was found.)
                    if (gameBloom.enabled) { gameBloomWasEnabled = true; gameBloom.enabled = false; }
                }
                else RestoreGameBloom();
            }

            if (!want) { Detach(); AttachSun(null); return; }

            bool orderCheck = Time.frameCount >= nextOrderCheck;
            if (orderCheck) nextOrderCheck = Time.frameCount + 300;

            int w = cam.pixelWidth, h = RenderIt.CameraUtils.SquareHeight(cam);   // the bloom's own textures have square texels
            int baseW = Mathf.Max(1, Mathf.Min(s.BaseWidth, w));
            int baseH = Mathf.Max(1, Mathf.RoundToInt(h * (float)baseW / Mathf.Max(w, 1)));
            Composite comp = ChooseComposite(s);
            int srcW, srcH, streakW, streakH;
            SpikeSourceSize(w, h, out srcW, out srcH);
            StreakSize(s, w, h, srcW, srcH, out streakW, out streakH);
            bool bloomFocus = focusSupported && s.BloomFocus > 0f;
            bool spikeFocus = focusSupported && spikes > 0 && s.SpikeFocus > 0f;
            UpdateSun(s.SunlitOnly && (spikes > 0 || s.HighlightExpansion > 1f), 2 * srcW, 2 * srcH);
            if (baseW != builtBaseW || baseH != builtBaseH || comp != builtComposite || spikes != builtSpikes ||
                (spikes > 0 && (streakW != builtStreakW || streakH != builtStreakH)) ||
                bloomFocus != builtBloomFocus || spikeFocus != builtSpikeFocus)
                Build(baseW, baseH, comp, spikes, srcW, srcH, streakW, streakH, bloomFocus, spikeFocus);

            if (!attached)
            {
                cam.AddCommandBuffer(Event, cb);
                attached = true;
                PlaceInOrder();
                lastCommandBufferCount = cam.commandBufferCount;
            }
            else if (cam.commandBufferCount != lastCommandBufferCount || (orderCheck && !InOrder()))
            {
                // Another mod added or removed a buffer (for example the aerial perspective, switched on later), or
                // moved its own (same count, noticed by the check every 300 frames): put ours back in place.
                PlaceInOrder();
                lastCommandBufferCount = cam.commandBufferCount;
                if (!reportedAgain)
                {
                    // Other mods may have attached their buffers after our Start: log the order once more
                    reportedAgain = true;
                    PhysicalBloomModule.LogCameraReport(cam);
                }
            }
        }

        // Ours goes after every other buffer on the event (aerial perspective, RealGlass's finished picture), except
        // the ones in RunAfterBloom (Render It! Plus's local exposure), which are moved back behind it. Those
        // mods move themselves to the end when the count changes, which keeps them after us as well.
        static bool RunsAfterBloom(CommandBuffer b)
        {
            if (b.name == null) return false;
            string n = b.name.ToLowerInvariant();
            foreach (string key in RunAfterBloom)
                if (n.Contains(key)) return true;
            return false;
        }

        // Ours is last on the event except for the RunAfterBloom buffers, which all come after it
        bool InOrder()
        {
            CommandBuffer[] list = cam.GetCommandBuffers(Event);
            int mine = System.Array.IndexOf(list, cb);
            if (mine < 0) return false;
            for (int i = 0; i < list.Length; i++)
                if (i != mine && (i > mine) != RunsAfterBloom(list[i])) return false;
            return true;
        }

        void PlaceInOrder()
        {
            CommandBuffer[] list = cam.GetCommandBuffers(Event);
            var after = new System.Collections.Generic.List<CommandBuffer>();
            foreach (CommandBuffer b in list)
                if (b != cb && RunsAfterBloom(b)) after.Add(b);
            cam.RemoveCommandBuffer(Event, cb);
            foreach (CommandBuffer b in after) cam.RemoveCommandBuffer(Event, b);
            cam.AddCommandBuffer(Event, cb);
            foreach (CommandBuffer b in after) cam.AddCommandBuffer(Event, b);
        }

        // Where the spikes' threshold and focus work: SpikeSourceWidth wide (less on smaller screens)
        static void SpikeSourceSize(int w, int h, out int fw, out int fh)
        {
            fw = Mathf.Max(1, Mathf.Min(SpikeSourceWidth, w));
            fh = Mathf.Max(1, Mathf.RoundToInt(h * (float)fw / Mathf.Max(w, 1)));
        }

        // Size of the spike texture: half the screen (thin rays, at most 2048 wide), or the source grid. Thin
        // rays start from exactly the same glints as normal ones.
        static void StreakSize(PhysicalBloomSettings s, int w, int h, int fw, int fh, out int sw, out int sh)
        {
            if (s.SpikeThin && w / 2 > fw)
            {
                sw = Mathf.Min(w / 2, MaxStreakWidth);
                sh = Mathf.Max(1, Mathf.RoundToInt(h * (float)sw / Mathf.Max(w, 1)));
                return;
            }
            sw = fw; sh = fh;
        }

        // Ray count (always even: one chain draws a pair of opposite rays), 0 = no spikes
        static int SpikesWanted(PhysicalBloomSettings s)
        {
            bool on = s.SpikesEnabled && s.SpikeIntensity > 0f;   // (LateUpdate checks Enabled)
            return on ? s.SpikeCount & ~1 : 0;
        }

        static Composite ChooseComposite(PhysicalBloomSettings s)
        {
            // A frame copy only when blending cannot do it: gamma-encoded buffer, or the input / luminance views
            bool copy = QualitySettings.activeColorSpace != ColorSpace.Linear ||
                        s.View == BloomDebugView.Input || s.View == BloomDebugView.Luminance;
            return copy ? Composite.Copy : Composite.Blend;
        }

        void OnPreCull()
        {
            if (!attached) return;
            PhysicalBloomSettings s = PhysicalBloomSettings.Instance;
            // (the values are already within the controls' ranges: Sanitize on load, the controls clamp)
            Shader.SetGlobalVector(idParams, new Vector4(
                s.Intensity,
                QualitySettings.activeColorSpace == ColorSpace.Linear ? 0f : 1f,
                (float)s.View,
                0f));
            Shader.SetGlobalVector(idHighlights, new Vector4(s.HighlightStart, s.HighlightExpansion, 0f, 0f));
            Shader.SetGlobalVector(idPrefilter, new Vector4(s.Threshold, s.SoftKnee, s.MaxLuminance, s.Radius));
            // Level i ends up with weight tail^i. The weights are counted per octave of size on screen: octave 0 is
            // 1/2048 of the screen width, the base level is octave o0 (0 at High, 1 at Normal, 2 at Fast). The
            // sum also counts the octaves finer than the base level, whose light then simply stays sharp, so every
            // octave gets the same share at every Quality (a real lens does not depend on the bloom's resolution).
            // z = the share the levels cover: the composite takes only that much light from the scene.
            float tail = s.Tail;
            float o0 = Mathf.Log(2048f / builtBaseW, 2f);
            float baseWeight = Mathf.Pow(tail, o0);
            float sum = 0f, wgt = baseWeight;
            for (int i = 0; i < levelCount; i++) { sum += wgt; wgt *= tail; }
            float present = sum;
            wgt = baseWeight;
            for (int j = Mathf.RoundToInt(o0); j > 0; j--) { wgt /= tail; sum += wgt; }
            Shader.SetGlobalVector(idShape, new Vector4(tail, baseWeight / sum, present / sum, 0f));

            // Taps of the prefilters: at most one pixel apart, as many more down as there are rows per column
            int rows = RenderIt.CameraUtils.RowsPerColumn;
            int bloomTaps = Mathf.Max(MinBloomTaps, Mathf.CeilToInt((float)cam.pixelWidth / builtBaseW));
            int spikeTaps = Mathf.Max(MinSpikeTaps, Mathf.CeilToInt(0.5f * cam.pixelWidth / builtSourceW));
            Shader.SetGlobalVector(idTaps, new Vector4(bloomTaps, bloomTaps * rows, spikeTaps, spikeTaps * rows));

            // Spikes: falloff of the energy per band = 1 / Length; Length 1 = brightness ~ 1/r^2 along the ray
            float falloff = 1f / s.SpikeLength;
            Shader.SetGlobalVector(idStreak, new Vector4(
                s.SpikeIntensity, falloff, s.SpikeThreshold, s.SpikeRotation * Mathf.Deg2Rad));
            Shader.SetGlobalVector(idStreak2, new Vector4(builtSpikes, s.SpikeColour,
                Mathf.Log(streakRatio, 2f), streakBands));
            // Glint focus: the bloom moves only what is clearly above the expansion start (white walls stay put; in
            // the classic mode the bloom input has the threshold taken off already); the spike source holds only
            // light that passed the spike threshold (glints and, next to them, a little dim light), so it may all move. z = 1: spikes keep the brightness.
            float bloomFocusFrom = Mathf.Max(2f * s.HighlightStart - s.Threshold, 0.05f);
            Shader.SetGlobalVector(idFocusBloom, new Vector4(s.BloomFocus, bloomFocusFrom, 0f, 0f));
            Shader.SetGlobalVector(idFocusSpikes, new Vector4(s.SpikeFocus, 0f, 1f, 0f));
            // Without spikes the composite reads a black texture (the buffer sets the real one when they are on);
            // the spike values above are then unused
            if (builtSpikes == 0) Shader.SetGlobalTexture(idStreakTex, Texture2D.blackTexture);

            // Sun test: its strength from the sun's height, the stamp of this render (0..254; the copy is
            // created with 255, never a stamp), pass 16 on until OnPostRender
            float test = 0f, dark = 0f;
            if (sunAttached != null && sunMask != null)
            {
                float sin = -sunAttached.transform.forward.y;
                test = Mathf.Clamp01((sin - SunTestOffSin) / (SunTestFullSin - SunTestOffSin));
                test = test * test * (3f - 2f * test);
                dark = 1f - Mathf.Clamp01(sunAttached.shadowStrength);
                if (dark > 1f - MinShadowStrength || sunAttached.intensity <= 0f) test = 0f;
            }
            sunGlobal = new Vector4(test, test > 0f ? 1f : 0f, dark, 1f / Mathf.Max(1f - dark, MinShadowStrength));
            Shader.SetGlobalVector(idSun, sunGlobal);
            if (sunMask != null)
            {
                Shader.SetGlobalTexture(idSunMask, sunMask);
                Shader.SetGlobalVector(idSunMaskTexel, new Vector4(1f / sunMask.width, 1f / sunMask.height, (Time.frameCount % 255) / 255f, 0f));
            }
        }

        // Pass 16 draws for the city camera only: the buffer on the sun runs for every camera that draws its shadows.
        // Only y goes back to 0: Unity calls OnPostRender BEFORE CameraEvent.BeforeImageEffects, so the bloom's own
        // buffer still has to read the rest.
        void OnPostRender()
        {
            if (sunGlobal.y == 0f) return;
            sunGlobal.y = 0f;
            Shader.SetGlobalVector(idSun, sunGlobal);
        }

        // Sun test: the game's sun when the test is wanted (the option is on and there are spikes or an expansion to
        // limit) and it casts shadows, our copy of its mask at the given size (twice the spike source grid), the buffer
        // on it. Outside rendering, changed only when needed.
        void UpdateSun(bool wanted, int w, int h)
        {
            Light light = null;
            if (wanted && QualitySettings.shadows != ShadowQuality.Disable && QualitySettings.shadowDistance > 0f)
            {
                DayNightProperties dnp = DayNightProperties.instance;
                Light l = dnp != null ? dnp.sunLightSource : null;
                if (l != null && l.isActiveAndEnabled && l.shadows != LightShadows.None) light = l;
            }
            if (light != null && (sunMask == null || sunMask.width != w || sunMask.height != h || !sunMask.IsCreated()))
            {
                ReleaseSunMask();
                // r = mask, g = stamp: two 8-bit channels (four where RG16 is missing)
                RenderTextureFormat f = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RG16) ? RenderTextureFormat.RG16 : RenderTextureFormat.ARGB32;
                sunMask = new RenderTexture(w, h, 0, f, RenderTextureReadWrite.Linear)
                {
                    name = "PhysicalBloom_SunMask", hideFlags = HideFlags.HideAndDontSave,
                    filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, useMipMap = false
                };
                sunMask.Create();
                ClearSunMask();
            }
            // A copy the game stopped refreshing would match the stamp again 255 frames later: wiped before that
            else if (sunMask != null && Time.frameCount % 255 == 0) ClearSunMask();
            AttachSun(light);
        }

        // Stamp 255, which no render has: not used until the next copy
        void ClearSunMask()
        {
            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = sunMask;
            GL.Clear(false, true, Color.white);
            RenderTexture.active = prev;
        }

        void AttachSun(Light light)
        {
            // (A light that was destroyed compares equal to null: its buffer went with it)
            bool same = light == sunAttached && (light != null || (object)sunAttached == null) && sunRecorded == sunMask;
            if (same)
            {
                if (light == null) return;
                // Kept last on its event: another buffer added later (a count change), or one removed and added
                // again (same count: looked at every SunOrderCheckFrames frames)
                bool check = Time.frameCount >= nextSunOrderCheck;
                if (light.commandBufferCount == sunBufferCount && !(check && !SunBufferLast(light))) return;
                light.RemoveCommandBuffer(LightEvent.AfterScreenspaceMask, cbSun);
                light.AddCommandBuffer(LightEvent.AfterScreenspaceMask, cbSun);
                sunBufferCount = light.commandBufferCount;
                return;
            }
            if (sunAttached != null) sunAttached.RemoveCommandBuffer(LightEvent.AfterScreenspaceMask, cbSun);
            sunAttached = light;
            sunRecorded = null;
            if (light == null)
            {
                ReleaseSunMask();
                return;
            }
            // When the game has computed the mask it is the active target: bound by name, then copied (pass 16)
            cbSun.Clear();
            cbSun.SetGlobalTexture(idSunSrc, BuiltinRenderTextureType.CurrentActive);
            cbSun.SetRenderTarget(sunMask);
            cbSun.DrawMesh(quad, Matrix4x4.identity, mat, 0, PassSunMask);
            light.AddCommandBuffer(LightEvent.AfterScreenspaceMask, cbSun);
            sunRecorded = sunMask;
            sunBufferCount = light.commandBufferCount;
            nextSunOrderCheck = Time.frameCount + SunOrderCheckFrames;
            Debug.Log("[Physical Bloom] Sun test on light " + light.name + " (mask copy " + sunMask.width + "x" + sunMask.height + ")");
        }

        bool SunBufferLast(Light light)
        {
            nextSunOrderCheck = Time.frameCount + SunOrderCheckFrames;
            CommandBuffer[] list = light.GetCommandBuffers(LightEvent.AfterScreenspaceMask);
            return list.Length > 0 && list[list.Length - 1] == cbSun;
        }

        void ReleaseSunMask()
        {
            if (sunMask == null) return;
            sunMask.Release();
            Destroy(sunMask);
            sunMask = null;
        }

        void Build(int baseW, int baseH, Composite comp, int spikes, int fw, int fh, int sw, int sh, bool bloomFocus, bool spikeFocus)
        {
            bool logIt = baseW != builtBaseW || baseH != builtBaseH || spikes != builtSpikes || sw != builtStreakW;
            builtBaseW = baseW; builtBaseH = baseH; builtComposite = comp; builtSpikes = spikes;
            builtStreakW = sw; builtStreakH = sh; builtSourceW = fw; builtBloomFocus = bloomFocus; builtSpikeFocus = spikeFocus;
            cb.Clear();

            // Level sizes: base level at a fixed width, then halvings down to about 8 pixels
            var lw = new int[MaxLevels];
            var lh = new int[MaxLevels];
            lw[0] = baseW; lh[0] = baseH;
            int n = 1;
            while (n < MaxLevels && Mathf.Min(lw[n - 1], lh[n - 1]) / 2 >= MinLevelSize)
            {
                lw[n] = lw[n - 1] / 2; lh[n] = lh[n - 1] / 2;
                n++;
            }
            levelCount = n;

            RenderTextureFormat fmt = RenderTextureFormat.DefaultHDR;
            for (int i = 0; i < n; i++)
                cb.GetTemporaryRT(idLevel[i], lw[i], lh[i], 0, FilterMode.Bilinear, fmt);

            // Prefilter: scene (any size) -> base level, through the glint focus if it is on
            cb.SetGlobalVector(idSrcTexel, new Vector4(1f / lw[0], 1f / lh[0], 0f, 0f));
            if (bloomFocus)
            {
                cb.GetTemporaryRT(idPrefiltered, lw[0], lh[0], 0, FilterMode.Point, fmt);   // read at texel centres only
                cb.Blit(BuiltinRenderTextureType.CameraTarget, idPrefiltered, mat, PassPrefilter);
                Focus(idPrefiltered, idLevel[0], lw[0], lh[0], 0);
                cb.ReleaseTemporaryRT(idPrefiltered);
            }
            else cb.Blit(BuiltinRenderTextureType.CameraTarget, idLevel[0], mat, PassPrefilter);

            // Downsampling
            for (int i = 1; i < n; i++)
            {
                cb.SetGlobalVector(idSrcTexel, new Vector4(1f / lw[i - 1], 1f / lh[i - 1], 0f, 0f));
                cb.Blit(idLevel[i - 1], idLevel[i], mat, PassDown);
            }

            // Diffraction spikes, straight from the scene into their own texture (SpikeSourceSize, StreakSize)
            if (spikes > 0)
            {
                // Bands: as on a 1024-wide texture (4 bands, ratio 4, longest spacing 64), scaled to this width;
                // wider textures get one more band with a ratio a little under 4.
                float scale = sw / 1024f;
                streakBands = Mathf.Clamp(Mathf.CeilToInt(Mathf.Log(256f * scale, 4f) - 0.001f), 4, MaxStreakBands);
                streakRatio = Mathf.Pow(64f * scale, 1f / (streakBands - 1));

                cb.GetTemporaryRT(idStreakSrc, sw, sh, 0, FilterMode.Bilinear, fmt);
                cb.GetTemporaryRT(idStreakA, sw, sh, 0, FilterMode.Bilinear, fmt);
                cb.GetTemporaryRT(idStreakB, sw, sh, 0, FilterMode.Bilinear, fmt);
                cb.GetTemporaryRT(idStreakSum, sw, sh, 0, FilterMode.Bilinear, fmt);
                // The threshold works on the source grid (a small glint must carry enough light over a texel of
                // about 4x4 screen pixels at 4K, in the best of the windows shifted by half a texel: SpikeSource),
                // and so does the focus. Thin rays: that result is then enlarged to
                // the spike texture, each gathered point into one thin texel.
                bool thin = sw != fw || sh != fh;
                if (!thin)
                {
                    if (spikeFocus)
                    {
                        SpikeSource(idStreakA, fw, fh, fmt);
                        Focus(idStreakA, idStreakSrc, sw, sh, 1);
                    }
                    else SpikeSource(idStreakSrc, fw, fh, fmt);
                }
                else
                {
                    cb.GetTemporaryRT(idStreakBase, fw, fh, 0, FilterMode.Bilinear, fmt);
                    SpikeSource(idStreakBase, fw, fh, fmt);
                    if (spikeFocus)
                    {
                        cb.GetTemporaryRT(idFocusOut, fw, fh, 0, FilterMode.Point, RenderTextureFormat.ARGBHalf);   // alpha = gathered share
                        Focus(idStreakBase, idFocusOut, fw, fh, 1);   // leaves _PB_SrcTexel at the source grid size
                        cb.SetGlobalVector(idFocusPass, new Vector4(1f, 0f, sw, sh));
                        cb.Blit(idFocusOut, idStreakSrc, mat, PassFocusEnlarge);
                        cb.ReleaseTemporaryRT(idFocusOut);
                    }
                    else cb.Blit(idStreakBase, idStreakSrc);
                    cb.ReleaseTemporaryRT(idStreakBase);
                }
                cb.SetGlobalVector(idSrcTexel, new Vector4(1f / sw, 1f / sh, 0f, 0f));
                // One chain per pair of opposite rays (the ray counts are even), the bands nested from the longest
                // down (see the shader): one pass per band; the first pair writes the sum (no clear needed), the
                // others are added onto it
                int chains = spikes / 2;
                int nb = streakBands;
                for (int d = 0; d < chains; d++)
                {
                    int from = idStreakSrc;
                    for (int k = nb - 1; k >= 0; k--)
                    {
                        bool first = k == nb - 1, last = k == 0;
                        // box of band k (on the first step its input is x itself, weighted as band k), then band
                        // k-1's x added; the last step goes onto the sum
                        cb.SetGlobalVector(idStreakPass, new Vector4(d, Mathf.Pow(streakRatio, k), first ? k : -1f, last ? -1f : k - 1));
                        if (last) { cb.Blit(from, idStreakSum, mat, d == 0 ? PassStreak : PassStreakAdd); break; }
                        int to = (nb - 1 - k) % 2 == 0 ? idStreakA : idStreakB;
                        cb.Blit(from, to, mat, PassStreak);
                        from = to;
                    }
                }
                cb.SetGlobalTexture(idStreakTex, idStreakSum);
                cb.ReleaseTemporaryRT(idStreakSrc);
                cb.ReleaseTemporaryRT(idStreakA);
                cb.ReleaseTemporaryRT(idStreakB);
            }

            // Upsampling, added onto each larger level (no second set of textures)
            for (int i = n - 2; i >= 0; i--)
            {
                cb.SetGlobalVector(idSrcTexel, new Vector4(1f / lw[i + 1], 1f / lh[i + 1], 0f, 0f));
                cb.Blit(idLevel[i + 1], idLevel[i], mat, PassUp);
            }

            // Composite onto the scene
            cb.SetGlobalVector(idBloomTexel, new Vector4(1f / lw[0], 1f / lh[0], lw[0], lh[0]));
            if (comp == Composite.Copy)
            {
                // -1 = the camera's size at render time (also right for screenshots at another size)
                cb.GetTemporaryRT(idSceneTex, -1, -1, 0, FilterMode.Point, fmt);
                cb.Blit(BuiltinRenderTextureType.CameraTarget, idSceneTex);
                cb.Blit(idLevel[0], BuiltinRenderTextureType.CameraTarget, mat, PassCopy);
                cb.ReleaseTemporaryRT(idSceneTex);
            }
            else
            {
                cb.Blit(idLevel[0], BuiltinRenderTextureType.CameraTarget, mat, PassBlend);
            }

            for (int i = 0; i < n; i++) cb.ReleaseTemporaryRT(idLevel[i]);
            if (spikes > 0) cb.ReleaseTemporaryRT(idStreakSum);

            if (logIt) Debug.Log("[Physical Bloom] Built: " + n + " levels from " + baseW + "x" + baseH + ", composite " + comp +
                                 (spikes > 0 ? ", " + spikes + " spikes at " + sw + "x" + sh + " px, " + streakBands + " bands" : ", no spikes") +
                                 ", focus " + (!focusSupported ? "unavailable" : bloomFocus || spikeFocus ?
                                     (bloomFocus ? "bloom " : "") + (spikeFocus ? "spikes" : "") : "off"));
        }

        // Scene -> spike source (fw x fh) through a grid of half a texel, so that the threshold can look at windows
        // shifted by half a texel (see passes 5 and 15)
        void SpikeSource(int dst, int fw, int fh, RenderTextureFormat fmt)
        {
            cb.GetTemporaryRT(idStreakHalf, 2 * fw, 2 * fh, 0, FilterMode.Bilinear, fmt);
            cb.SetGlobalVector(idSrcTexel, new Vector4(0.5f / fw, 0.5f / fh, 0f, 0f));
            cb.Blit(BuiltinRenderTextureType.CameraTarget, idStreakHalf, mat, PassStreakPrefilter);
            cb.Blit(idStreakHalf, dst, mat, PassStreakGate);
            cb.ReleaseTemporaryRT(idStreakHalf);
        }

        // Glint focus: src -> dst (same size), six separable passes (see the shader): peaks, how many peaks cover
        // each texel, then the shares gathered into the peaks. which: 0 bloom, 1 spikes (selects the amount and
        // threshold set in OnPreCull). Each run has work textures of its own, and the two that the shader reads
        // by name are bound here: with the same names asked for twice in one command buffer, the second run read
        // other textures than the ones it had just drawn (Unity 5.6; the spikes then changed with the quality).
        void Focus(int src, int dst, int w, int h, int which)
        {
            int tmp = idWorkTmp[which], peak = idWorkPeak[which], box = idWorkBox[which],
                cover = idWorkCover[which], share = idWorkShare[which];
            // 32-bit: the exact peak test, and the 15-texel sums of the shares (a saturated colour channel can be
            // several times the capped luminance)
            RenderTextureFormat f32 = RenderTextureFormat.ARGBFloat, half = RenderTextureFormat.DefaultHDR;
            cb.GetTemporaryRT(tmp, w, h, 0, FilterMode.Point, f32);
            cb.GetTemporaryRT(peak, w, h, 0, FilterMode.Point, half);
            cb.GetTemporaryRT(box, w, h, 0, FilterMode.Point, half);
            cb.GetTemporaryRT(cover, w, h, 0, FilterMode.Point, half);
            cb.GetTemporaryRT(share, w, h, 0, FilterMode.Point, f32);
            cb.SetGlobalVector(idSrcTexel, new Vector4(1f / w, 1f / h, w, h));
            cb.SetGlobalVector(idFocusPass, new Vector4(which, 0f, 0f, 0f));
            cb.SetGlobalTexture(idFocusSrc, src);
            cb.Blit(src, tmp, mat, PassFocusMaxH);
            cb.Blit(tmp, peak, mat, PassFocusPeakV);
            cb.Blit(peak, box, mat, PassBoxH);
            cb.Blit(box, cover, mat, PassBoxV);
            cb.SetGlobalTexture(idFocusPeak, peak);
            cb.SetGlobalTexture(idFocusCover, cover);
            cb.Blit(src, share, mat, PassFocusShareH);
            cb.Blit(share, dst, mat, PassFocusGatherV);
            cb.ReleaseTemporaryRT(tmp);
            cb.ReleaseTemporaryRT(peak);
            cb.ReleaseTemporaryRT(box);
            cb.ReleaseTemporaryRT(cover);
            cb.ReleaseTemporaryRT(share);
        }
    }
}
