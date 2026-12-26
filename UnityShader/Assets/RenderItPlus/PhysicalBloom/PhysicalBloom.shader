// Physical Bloom for Cities: Skylines 1 (Unity 5.6). Written from scratch for this project, MIT licence.
//
// Lens bloom on the HDR scene before tonemapping, energy conserving, no threshold by default.
// Method: Jimenez, "Next Generation Post Processing in Call of Duty: Advanced Warfare" (SIGGRAPH 2014):
// 13-tap downsampling (plain average on the first step), 3x3 tent upsampling. Each mip level enters with
// its own weight (a fixed ratio per octave), which shapes the glare like a lens point spread function
// (narrow core, long tail).
//
// All parameters are globals set from C# (PhysicalBloomBehaviour.cs); per-blit values are set inside the
// CommandBuffer right before each Blit.
Shader "Hidden/PhysicalBloom"
{
    Properties
    {
        _MainTex ("", 2D) = "black" {}
    }

    CGINCLUDE
    #include "UnityCG.cginc"

    sampler2D _MainTex;
    sampler2D _PB_SceneTex;    // copy path: a copy of the scene

    // x = intensity k (fraction of light scattered by the lens)
    // y = 1 if the HDR buffer is gamma encoded (gamma colour space): work in linear inside
    // z = debug view: 0 off, 1 bloom only, 2 bloom input (what spreads), 3 scene luminance in false colour,
    //     4 diffraction spikes only
    float4 _PB_Params;

    // Diffraction spikes (see the streak passes below)
    sampler2D _PB_StreakTex;   // the spikes, summed over all directions (black when they are off)
    // x = intensity (fraction of the light passing the threshold gate that goes into the rays), y = falloff exponent
    // of the energy per band (1 = brightness along the ray ~ 1/r^2), z = threshold (luminance after expansion),
    // w = rotation (radians)
    float4 _PB_Streak;
    // x = number of rays, y = colour fringes 0..1, z = log2 of the length ratio between bands, w = number of bands
    float4 _PB_Streak2;
    // Set per blit (passes 6-7, see there)
    float4 _PB_StreakPass;
    sampler2D _PB_StreakSrc;   // the spike source x, read by every step of a ray (bound by GetTemporaryRT)

    // Glint focus (passes 8-14): x = amount 0..1, y = luminance below which nothing is moved,
    // z = 1 to keep the brightness instead of the energy (spikes: a thinner ray must not look brighter)
    float4 _PB_FocusBloom;
    float4 _PB_FocusSpikes;
    // Set per blit: x = 0 bloom, 1 spikes; z,w = size of the thin-ray texture (enlargement pass)
    float4 _PB_FocusPass;
    sampler2D _PB_FocusSrc;    // focus passes 9, 12, 13: the image being focused
    // x = luminance where highlight expansion starts, y = expansion exponent (1 = off)
    float4 _PB_Highlights;
    // x = threshold (0 = physical), y = soft knee (fraction of threshold), z = max luminance into the bloom,
    // w = upsampling radius in texels of the smaller level
    float4 _PB_Prefilter;
    // Prefilters: x,y = 1/size of the base level. Spike source (5): 1/size of the half-texel grid it writes;
    // spike threshold (15): 1/size of the half-texel grid it reads. Downsampling: x,y = 1/size of the source level.
    // Upsampling: x,y = 1/size of the smaller level being read. Spike steps (6-7): x,y = 1/size. Focus (8-13):
    // x,y = 1/size, z,w = size of the texture worked on. Enlargement (14): the spike source grid's.
    float4 _PB_SrcTexel;
    // Final bloom texture: x,y = 1/size, z,w = size (for the B-spline upscale)
    float4 _PB_BloomTexel;
    // Sun test (pass 16 and SunLit): a sun reflection can only be where the sun reaches. The game's screen-space
    // shadow mask of the sun (1 = sunlit) is copied by pass 16 into a texture of ours when the game computes it.
    sampler2D _PB_SunSrc;      // pass 16: the game's mask, bound while it is the active target
    sampler2D _PB_SunMask;     // our copy: r = mask averaged over the texel, g = the stamp of the render that wrote it
    // x = strength of the test, 0..1 (0 = off: the copy is not read; it fades out with the sun near the horizon,
    // when the street lights come on), y = 1 while the city camera renders (pass 16 draws only then),
    // z = the mask's value in full shadow (1 - the light's shadow strength), w = 1 / (1 - z)
    float4 _PB_Sun;
    // x,y = 1 / size of the copy, z = this render's stamp (0..254, / 255): a copy with another stamp is old
    // (the game did not compute the mask this time) and is not used
    float4 _PB_SunMaskTexel;
    // x = tail (weight ratio from one level to the next, wider one, i.e. per octave of size on screen),
    // y = the base level's weight / the sum of the weights of every octave from 1/2048 of the screen width up
    // (set in OnPreCull): each octave on screen gets the same share at every Quality; octaves finer than the
    // base level stay in the sharp image. z = the share of the levels that exist (1 at High): only that
    // share is taken from the scene, so the missing finer octaves keep their light there.
    float4 _PB_Shape;
    // Bilinear taps over a texel, across and down: x,y = prefilter of the bloom (pass 0), z,w = the half-texel grid of
    // the spikes and the copy of the sun's mask (passes 5 and 16). Set in OnPreCull from the size of the scene:
    // at least 4 (2 for the grid) and never more than one pixel apart. A bilinear tap reaches one pixel around it, so
    // taps further apart would give a one-pixel glint anything from nothing to several times its light, depending
    // on where it falls, and its bloom and rays would flicker as the camera moves.
    float4 _PB_Taps;

    struct v2f
    {
        float4 pos : SV_POSITION;
        float2 uv : TEXCOORD0;
    };

    v2f vert(appdata_img v)
    {
        v2f o;
        o.pos = UnityObjectToClipPos(v.vertex);
        o.uv = v.texcoord.xy;
        return o;
    }

    float Luma(float3 c) { return dot(c, float3(0.2126, 0.7152, 0.0722)); }

    // How much the sun reaches this point of the screen, 0..1 (1 when the test is off or the copy is old).
    // Unity's mask is lerp(1 - strength, 1, visibility): the light's shadow strength is taken off again.
    float SunLit(float2 uv)
    {
        [branch] if (_PB_Sun.x <= 0.0) return 1.0;
        float2 m = tex2Dlod(_PB_SunMask, float4(uv, 0, 0)).rg;
        if (abs(m.g - _PB_SunMaskTexel.z) > 0.5 / 255.0) return 1.0;
        // (+1e-4: full sun gives exactly 1 despite the rounding of (1 - z) * w)
        return lerp(1.0, saturate((m.r - _PB_Sun.z) * _PB_Sun.w + 1e-4), _PB_Sun.x);
    }

    // Keeps a bilinear read inside the texture (texel = 1 / size): the edge texels are repeated, whatever wrap
    // mode the temporary render texture has (with "repeat" the bloom would leak from one edge to the other)
    float2 ClampUV(float2 uv, float2 texel) { return clamp(uv, 0.5 * texel, 1.0 - 0.5 * texel); }

    float3 ToLinear(float3 c)
    {
        // max() first removes NaN and negatives; min() removes Inf, which would otherwise turn into NaN
        // below (Inf * 0) and spread over the whole pyramid.
        c = min(max(c, 0.0), 65000.0);
        return _PB_Params.y > 0.5 ? min(pow(c, 2.2), 65000.0) : c;
    }

    float3 ToOutput(float3 c)
    {
        c = max(c, 0.0);
        return _PB_Params.y > 0.5 ? pow(c, 1.0 / 2.2) : c;
    }

    // Highlight expansion, for the bloom input only. Cities: Skylines lights its scene for an 8-bit screen:
    // sun reflections, white walls and the sky sit only a little above 1, where a real sunlit scene spans
    // many stops. Above the start value luminance grows as a power, L * (L / start)^(e - 1), so the
    // brightest parts get back the energy a real lens would scatter. The more a pixel is expanded, the more
    // its colour goes towards white (as film and sensors do when one channel saturates).
    float3 ExpandHighlights(float3 c)
    {
        float l = Luma(c);
        float start = _PB_Highlights.x;
        if (_PB_Highlights.y <= 1.0 || l <= start) return c;
        float f = pow(l / start, _PB_Highlights.y - 1.0);
        float white = 0.5 * (1.0 - 1.0 / f);
        return lerp(c, l.xxx, white) * f;
    }

    // Highlights expanded, luminance capped (sun reflections can be hundreds of times white and one pixel wide:
    // uncapped they switch a huge halo on and off as the camera moves). Used by the bloom and the spikes.
    // lit = SunLit: the expansion gives sun reflections the brightness the game lacks, so it applies only as far
    // as the sun reaches (a highlight drawn in the shade, such as a car window's reflection drawn without its
    // shadow, keeps its own brightness).
    float3 ExpandAndCap(float3 c, float lit)
    {
        float3 e = ExpandHighlights(c);
        c = lit >= 1.0 ? e : lerp(c, e, lit);   // in the sun exactly as without the test
        return c * min(1.0, _PB_Prefilter.z / max(Luma(c), 1e-4));
    }

    // What enters the bloom: expanded and capped, then the optional soft threshold. The scene pixel itself is
    // never changed.
    float3 BloomInput(float3 c, float lit)
    {
        c = ExpandAndCap(c, lit);
        float thr = _PB_Prefilter.x;
        if (thr > 0.0)
        {
            float knee = max(thr * _PB_Prefilter.y, 1e-4);
            float br = max(c.r, max(c.g, c.b));
            float rq = clamp(br - thr + knee, 0.0, 2.0 * knee);
            rq = rq * rq * 0.25 / knee;
            c *= max(rq, br - thr) / max(br, 1e-4);
        }
        return c;
    }

    // ---- Pass 0: prefilter. Full-resolution scene -> fixed-width base level (1024 px by default), so the
    // bloom looks the same at 1080p, 4K and with dynamic resolution. Plain average of bilinear taps spread evenly
    // over the destination texel (4x4 at 4K with Normal or High; more when it holds more scene pixels, see
    // _PB_Taps): every bit of light enters the bloom with its real energy, at every Quality.
    // (No Karis average: it weights each group by 1/(1+luma), which leaves a one-pixel glint a few percent of
    // its bloom at Fast and Normal and half of it at High. The Max luminance cap keeps glints stable instead.)
    float4 FragPrefilter(v2f i) : SV_Target
    {
        float2 taps = _PB_Taps.xy;
        float3 sum = 0.0;
        [loop] for (float y = 0.5; y < taps.y; y += 1.0)
        [loop] for (float x = 0.5; x < taps.x; x += 1.0)
        {
            float2 uv = i.uv + (float2(x, y) / taps - 0.5) * _PB_SrcTexel.xy;
            sum += BloomInput(ToLinear(tex2Dlod(_MainTex, float4(uv, 0, 0)).rgb), SunLit(uv));
        }
        return float4(sum / (taps.x * taps.y), 1.0);
    }

    // ---- Pass 1: 13-tap downsampling (Jimenez 2014): centre 2x2 box weight 0.5, four corner boxes 0.125 each.
    #define TAP(o) tex2D(_MainTex, ClampUV(uv + t * (o), t)).rgb
    float4 FragDown(v2f i) : SV_Target
    {
        float2 t = _PB_SrcTexel.xy;
        float2 uv = i.uv;
        float3 a = TAP(float2(-2, -2));
        float3 b = TAP(float2(0, -2));
        float3 c = TAP(float2(2, -2));
        float3 d = TAP(float2(-1, -1));
        float3 e = TAP(float2(1, -1));
        float3 f = TAP(float2(-2, 0));
        float3 g = TAP(float2(0, 0));
        float3 h = TAP(float2(2, 0));
        float3 j = TAP(float2(-1, 1));
        float3 k = TAP(float2(1, 1));
        float3 l = TAP(float2(-2, 2));
        float3 m = TAP(float2(0, 2));
        float3 n = TAP(float2(2, 2));
        float3 r = (d + e + j + k) * 0.125;
        r += (a + b + f + g) * 0.03125;
        r += (b + c + g + h) * 0.03125;
        r += (f + g + l + m) * 0.03125;
        r += (g + h + m + n) * 0.03125;
        return float4(r, 1.0);
    }

    // ---- Pass 2: upsampling, added (Blend One One) onto the larger level, which still holds its downsampled
    // image: U(i) = D(i) + tail * tent(U(i+1)). Level i then ends up with weight tail^i; the composite
    // scales the sum (_PB_Shape.y). 3x3 tent in texels of the smaller level.
    float4 FragUp(v2f i) : SV_Target
    {
        float2 t = _PB_SrcTexel.xy;
        float r = _PB_Prefilter.w;     // tap spacing in texels of the smaller level
        float2 uv = i.uv;
        float3 s = TAP(float2(0, 0)) * 4.0;
        s += (TAP(float2(-r, 0)) + TAP(float2(r, 0)) + TAP(float2(0, -r)) + TAP(float2(0, r))) * 2.0;
        s += TAP(float2(-r, -r)) + TAP(float2(r, -r)) + TAP(float2(-r, r)) + TAP(float2(r, r));
        return float4(s * (_PB_Shape.x / 16.0), 1.0);
    }

    // Cubic B-spline upscale of the final bloom with 4 bilinear taps: no blocky steps at full resolution.
    float3 SampleBloom(float2 uv)
    {
        float2 size = _PB_BloomTexel.zw;
        float2 p = uv * size - 0.5;
        float2 ip = floor(p);
        float2 f = p - ip;
        float2 f2 = f * f, f3 = f2 * f;
        float2 w0 = (1.0 - 3.0 * f + 3.0 * f2 - f3) / 6.0;
        float2 w1 = (4.0 - 6.0 * f2 + 3.0 * f3) / 6.0;
        float2 w2 = (1.0 + 3.0 * f + 3.0 * f2 - 3.0 * f3) / 6.0;
        float2 w3 = f3 / 6.0;
        float2 s0 = w0 + w1, s1 = w2 + w3;
        float2 uv0 = (ip - 0.5 + w1 / s0) * _PB_BloomTexel.xy;
        float2 uv1 = (ip + 1.5 + w3 / s1) * _PB_BloomTexel.xy;
        // tex2Dlod: no derivatives, so the D3D9 compiler accepts these reads inside the debug-view branches
        uv0 = ClampUV(uv0, _PB_BloomTexel.xy); uv1 = ClampUV(uv1, _PB_BloomTexel.xy);
        float3 b = s0.y * (s0.x * tex2Dlod(_MainTex, float4(uv0.x, uv0.y, 0, 0)).rgb + s1.x * tex2Dlod(_MainTex, float4(uv1.x, uv0.y, 0, 0)).rgb) +
                   s1.y * (s0.x * tex2Dlod(_MainTex, float4(uv0.x, uv1.y, 0, 0)).rgb + s1.x * tex2Dlod(_MainTex, float4(uv1.x, uv1.y, 0, 0)).rgb);
        // (capped: an overflowed half-float level must not turn into NaN when multiplied by intensity 0)
        return min(b * _PB_Shape.y, 65000.0);
    }

    // ---- Diffraction spikes (passes 5-7 and 15). The thin struts and blade edges of a real aperture spread very
    // bright points into straight rays whose brightness falls as a power of the distance (about 1/r^2): a small
    // or distant glint shows only a short ray, only big bright sources show long ones. Built cheaply in the
    // style of Kawase (GDC 2003): a chain of symmetric box blurs per pair of opposite rays, 4 bands on a
    // 1024-wide texture (tap spacing 1, 4, 16, 64 texels), 5 on the wider thin-ray texture; each band enters
    // with its own weight (most of the energy in the short ones), and their sum follows the power law.

    // Spike source, always 1024 texels wide whatever the Quality (about 4x4 screen pixels at 4K), in two steps.
    // The threshold: a glint must carry enough light (its brightness times its area, as a real lens sees it) to
    // make rays, so a one-pixel reflection on a distant car window does not, while big reflections and the sun
    // do. It only selects: what passes keeps all its light, as in a real lens, where the rays of a point are as
    // bright as the point (soft step from half to one and a half times the threshold).
    // Pass 5: full-resolution scene -> grid of half a texel (2048 wide), plain average of the taps as in pass 0
    // (2x2 at 4K). Where the sun does not reach (by day) nothing enters: there a real sun reflection cannot be, and
    // the rays of what the game draws there anyway would be the brightest thing in the shade.
    float4 FragStreakPrefilter(v2f i) : SV_Target
    {
        float2 taps = _PB_Taps.zw;
        float3 c = 0.0;
        [loop] for (float y = 0.5; y < taps.y; y += 1.0)
        [loop] for (float x = 0.5; x < taps.x; x += 1.0)
        {
            float2 uv = i.uv + (float2(x, y) / taps - 0.5) * _PB_SrcTexel.xy;
            float lit = SunLit(uv);
            c += lit * ExpandAndCap(ToLinear(tex2Dlod(_MainTex, float4(uv, 0, 0)).rgb), lit);
        }
        return float4(c / (taps.x * taps.y), 1.0);
    }

    // Pass 15: half-texel grid -> spike source. A texel's light = the mean of its 2x2 half texels (one bilinear
    // tap on their shared corner). The threshold looks at the brightest of the nine one-texel windows shifted by
    // 0 or half a texel: a small glint lying across two or four texels still counts with all its light, so its
    // rays do not flicker on and off as it moves by a pixel (with one fixed window a glint at the threshold
    // could change its rays by a hundred times).
    float4 FragStreakGate(v2f i) : SV_Target
    {
        float2 t = _PB_SrcTexel.xy;   // half texel
        // (At the screen border a clamped window is narrower, so a glint in the outermost half texel counts a
        // little more there; and the texels next to a glint pass with their own, dim, light: both negligible.)
        float3 c = tex2Dlod(_MainTex, float4(ClampUV(i.uv, t), 0, 0)).rgb;
        float g = Luma(c);
        [unroll] for (int y = -1; y <= 1; y++)
        [unroll] for (int x = -1; x <= 1; x++)
            if (x != 0 || y != 0)
                g = max(g, Luma(tex2Dlod(_MainTex, float4(ClampUV(i.uv + float2(x, y) * t, t), 0, 0)).rgb));
        float thr = _PB_Streak.z;
        return float4(c * smoothstep(0.5 * thr, 1.5 * thr, g), 1.0);
    }

    // ---- Glint focus (passes 8-14). Many surfaces in the game have few triangles: a sun reflection is spread
    // over a whole car window instead of sitting in one point, and its bloom and rays come out as wide as the
    // window. The light above a threshold that belongs to a small, compact bright spot is moved into the spot's
    // brightest texel, at the size of the bloom's base level (bloom) or of the 1024-wide spike source (spikes). Exact bookkeeping, so no light is lost or counted
    // twice: (1) each texel finds out whether it is the brightest of its 15x15 window (a peak) and how compact
    // the bright light around it is; (2) each texel counts the peaks whose window covers it; (3) a texel gives
    // its light in equal shares to those peaks, each peak taking only its own fraction w. Everything separable.
    // Not moved: large bright areas (sky, water, walls: they fill much of the window) and lines (sunlit edges:
    // light far from the centre), so neither ever turns into dots.
    #define FOCUS_R 7
    // relative tolerance of the peak test: far below the 3 % tie-break offsets, above float32 rounding
    #define FOCUS_TOL 1e-6

    sampler2D _PB_FocusPeak;   // x = w of a peak (0 elsewhere), y = 1 on peaks
    sampler2D _PB_FocusCover;  // x = sum of w of the peaks covering a texel, y = how many peaks cover it

    float4 FocusParams() { return _PB_FocusPass.x > 0.5 ? _PB_FocusSpikes : _PB_FocusBloom; }

    // The part of a colour above the threshold (same hue)
    float3 FocusPart(float3 c, float thr)
    {
        float l = Luma(c);
        return c * saturate(1.0 - thr / max(l, 1e-4));
    }

    // Brightness used to find the peak, with a tiny fixed per-texel offset (up to 3 %, a low-discrepancy
    // sequence) so that a flat patch has exactly one brightest texel instead of a tie
    float FocusKey(float l, float2 px)
    {
        px = fmod(px, 64.0);
        return l * (1.0 + 0.03 * frac(px.x * 0.7548776662 + px.y * 0.5698402910));
    }

    float InsideX(float2 uv) { return step(0.0, uv.x) * step(uv.x, 1.0); }
    float InsideY(float2 uv) { return step(0.0, uv.y) * step(uv.y, 1.0); }

    // Pass 8: horizontal. x = luminance above the threshold, y = the same times dx^2, z = largest key (float target)
    float4 FragFocusMaxH(v2f i) : SV_Target
    {
        float thr = FocusParams().y;
        float2 px = floor(i.uv * _PB_SrcTexel.zw);
        float4 o = 0.0;
        [unroll] for (int k = -FOCUS_R; k <= FOCUS_R; k++)
        {
            float2 uv = i.uv + float2(k * _PB_SrcTexel.x, 0.0);
            float l = Luma(FocusPart(tex2Dlod(_MainTex, float4(uv, 0, 0)).rgb, thr)) * InsideX(uv);
            o.x += l;
            o.y += l * k * k;
            o.z = max(o.z, FocusKey(l, px + float2(k, 0.0)));
        }
        return o;
    }

    // Pass 9: vertical, then the peak test. x = w on a peak, y = 1 on a peak. w = amount, faded out as the bright
    // light fills more of the window (15 % -> 30 %) and as it lies further from the centre (rms distance 2.5 -> 4
    // texels: a long line or a large spot).
    float4 FragFocusPeakV(v2f i) : SV_Target
    {
        float4 p = FocusParams();
        float sumL = 0.0, moment = 0.0, m = 0.0;
        [unroll] for (int k = -FOCUS_R; k <= FOCUS_R; k++)
        {
            float2 uv = i.uv + float2(0.0, k * _PB_SrcTexel.y);
            float4 h = tex2Dlod(_MainTex, float4(uv, 0, 0)) * InsideY(uv);
            sumL += h.x;
            moment += h.y + h.x * k * k;
            m = max(m, h.z);
        }
        float l = Luma(FocusPart(tex2Dlod(_PB_FocusSrc, float4(i.uv, 0, 0)).rgb, p.y));
        float key = FocusKey(l, floor(i.uv * _PB_SrcTexel.zw));
        if (key <= 0.0 || key < m * (1.0 - FOCUS_TOL)) return 0.0;
        const float area = (2.0 * FOCUS_R + 1.0) * (2.0 * FOCUS_R + 1.0);
        float fill = sumL / (l * area);
        float rms = sqrt(moment / max(sumL, 1e-6));
        float w = p.x * (1.0 - smoothstep(0.15, 0.30, fill)) * (1.0 - smoothstep(2.5, 4.0, rms));
        return float4(w, 1.0, 0.0, 0.0);
    }

    // Passes 10-11: plain box sums over the window, horizontal and vertical (outside the screen counts as 0)
    float4 FragBoxH(v2f i) : SV_Target
    {
        float4 s = 0.0;
        [unroll] for (int k = -FOCUS_R; k <= FOCUS_R; k++)
        {
            float2 uv = i.uv + float2(k * _PB_SrcTexel.x, 0.0);
            s += tex2Dlod(_MainTex, float4(uv, 0, 0)) * InsideX(uv);
        }
        return s;
    }

    float4 FragBoxV(v2f i) : SV_Target
    {
        float4 s = 0.0;
        [unroll] for (int k = -FOCUS_R; k <= FOCUS_R; k++)
        {
            float2 uv = i.uv + float2(0.0, k * _PB_SrcTexel.y);
            s += tex2Dlod(_MainTex, float4(uv, 0, 0)) * InsideY(uv);
        }
        return s;
    }

    // One texel's share for each peak covering it: its light above the threshold / number of covering peaks
    float3 FocusShare(float2 uv, float thr)
    {
        float n = tex2Dlod(_PB_FocusCover, float4(uv, 0, 0)).y;
        float3 e = FocusPart(tex2Dlod(_PB_FocusSrc, float4(uv, 0, 0)).rgb, thr);
        return n > 0.5 ? e / n : 0.0;
    }

    // Pass 12: horizontal sum of the shares (_MainTex unused)
    float4 FragFocusShareH(v2f i) : SV_Target
    {
        float thr = FocusParams().y;
        float3 s = 0.0;
        [unroll] for (int k = -FOCUS_R; k <= FOCUS_R; k++)
        {
            float2 uv = i.uv + float2(k * _PB_SrcTexel.x, 0.0);
            s += FocusShare(uv, thr) * InsideX(uv);
        }
        return float4(s, 0.0);
    }

    // Pass 13: vertical sum of the shares, then the move. A texel gives e * (sum of w of its peaks) / (number of
    // peaks); a peak takes w * (sum of the shares in its window). Bloom: same energy. Spikes: same brightness,
    // not energy: a ray drawn from a spot n texels wide is about sqrt(n) texels wide, so from one texel it gets
    // 1/sqrt(n) of the light and looks as bright as before, only thinner. Alpha = the part of the result that is a
    // gathered point (for the enlargement to the thin-ray texture).
    float4 FragFocusGatherV(v2f i) : SV_Target
    {
        float4 p = FocusParams();
        float3 g = 0.0;
        [unroll] for (int k = -FOCUS_R; k <= FOCUS_R; k++)
        {
            float2 uv = i.uv + float2(0.0, k * _PB_SrcTexel.y);
            g += tex2Dlod(_MainTex, float4(uv, 0, 0)).rgb * InsideY(uv);
        }
        float3 c = tex2Dlod(_PB_FocusSrc, float4(i.uv, 0, 0)).rgb;
        float3 e = FocusPart(c, p.y);
        float2 cover = tex2Dlod(_PB_FocusCover, float4(i.uv, 0, 0)).xy;
        float2 peak = tex2Dlod(_PB_FocusPeak, float4(i.uv, 0, 0)).xy;
        float3 given = cover.y > 0.5 ? e * (cover.x / cover.y) : 0.0;
        float3 gathered = g * peak.x;
        if (p.z > 0.5) gathered *= rsqrt(max(Luma(g) / max(Luma(e), 1e-6), 1.0));
        // (capped: up to 225 texels can be gathered; well below the half-float limit, since the levels above and
        // the thin-ray enlargement (x up to 2) add to it)
        float3 o = min(max(c - given, 0.0) + gathered, 16000.0);
        return float4(o, saturate(Luma(gathered) / max(Luma(o), 1e-6)));
    }

    // Pass 14: spike source (fixed 1024 grid) -> thin-ray texture. The spread light is enlarged bilinearly; a gathered
    // point goes into the single thin texel that holds its centre, scaled by the size ratio so the ray is as
    // bright as a normal one, only thinner. _PB_SrcTexel = source grid size, _PB_FocusPass.zw = thin size.
    float4 FragFocusEnlarge(v2f i) : SV_Target
    {
        float2 bs = _PB_SrcTexel.zw, ts = _PB_FocusPass.zw;
        float2 fp = i.uv * bs - 0.5;
        float2 i0 = floor(fp), f = fp - i0;
        float4 a = tex2Dlod(_MainTex, float4(ClampUV((i0 + float2(0.5, 0.5)) / bs, _PB_SrcTexel.xy), 0, 0));
        float4 b = tex2Dlod(_MainTex, float4(ClampUV((i0 + float2(1.5, 0.5)) / bs, _PB_SrcTexel.xy), 0, 0));
        float4 c = tex2Dlod(_MainTex, float4(ClampUV((i0 + float2(0.5, 1.5)) / bs, _PB_SrcTexel.xy), 0, 0));
        float4 d = tex2Dlod(_MainTex, float4(ClampUV((i0 + float2(1.5, 1.5)) / bs, _PB_SrcTexel.xy), 0, 0));
        float3 spread = lerp(lerp(a.rgb * (1.0 - a.a), b.rgb * (1.0 - b.a), f.x),
                             lerp(c.rgb * (1.0 - c.a), d.rgb * (1.0 - d.a), f.x), f.y);
        float2 ib = floor(i.uv * bs);
        float4 v = tex2Dlod(_MainTex, float4((ib + 0.5) / bs, 0, 0));
        float2 home = floor((ib + 0.5) / bs * ts);
        float here = all(home == floor(i.uv * ts)) ? 1.0 : 0.0;
        return float4(min(spread + v.rgb * v.a * (here * ts.x / bs.x), 65000.0), 1.0);
    }

    // Band weights q^(-falloff * band), normalised to 1 and divided by the number of rays, so all rays together
    // carry exactly the chosen fraction of the light. Each band is q times longer than the one before (q = 4 on a
    // 1024-wide texture; a little less on the wider thin-ray texture, which has one band more). Colour fringes:
    // diffraction scales with wavelength, so red gets a little more of the long bands and blue a little less
    // (reddish tips, bluish core); normalised per channel, so every channel carries the same total.
    float3 StreakBandWeight(float band)
    {
        float s = _PB_Streak.y * _PB_Streak2.z;
        float bands = _PB_Streak2.w;   // 4 or 5
        float3 len = lerp(float3(1.0, 1.0, 1.0), float3(1.18, 1.0, 0.82), _PB_Streak2.y);   // ~650 / 550 / 450 nm
        float3 norm = 0.0;
        [unroll] for (int k = 0; k < 5; k++)
            norm += k < bands ? exp2(-s * k) * pow(len, k * 3.0 / (bands - 1.0) - 1.5) : 0.0;
        float3 tint = pow(len, band * 3.0 / (bands - 1.0) - 1.5);
        // each chain draws two rays: it carries 2 / rays of the light
        return exp2(-s * band) * tint * 2.0 / (norm * _PB_Streak2.x);
    }

    // Passes 6-7: one step of a pair of opposite rays. A ray is the weighted sum of the bands
    // sum_k w_k F_0 F_1 ... F_k x, where F_k is a symmetric box of 7 taps with spacing q^k (the ray counts are even:
    // one chain draws a ray and its opposite). The boxes are convolutions along the same line, so they commute and
    // the sum can be nested from the longest band down (Horner):
    //     y = w_(n-2) x + F_(n-1)(w_(n-1) x),   y = w_k x + F_(k+1)(y) for k = n-3 .. 0,   ray = F_0(y)
    // one pass per band, no separate accumulation. Pass 6 writes y (and the first pair's finished rays straight
    // into the sum); pass 7 (Blend One One) adds the other pairs' finished rays to it.
    // _PB_StreakPass: x = index of the pair of rays, y = tap spacing in texels, z = band whose weight multiplies the box (first
    // step only, else -1), w = band of the x term (-1 = none). The weights are the same for every pixel: the
    // vertex shader computes them once per corner.
    struct v2fStreak
    {
        float4 pos : SV_POSITION;
        float2 uv : TEXCOORD0;
        float3 wBox : TEXCOORD1;
        float3 wX : TEXCOORD2;
        float2 dir : TEXCOORD3;
    };

    v2fStreak vertStreak(appdata_img v)
    {
        v2fStreak o;
        o.pos = UnityObjectToClipPos(v.vertex);
        o.uv = v.texcoord.xy;
        o.wBox = _PB_StreakPass.z > -0.5 ? StreakBandWeight(_PB_StreakPass.z) : 1.0;
        o.wX = _PB_StreakPass.w > -0.5 ? StreakBandWeight(_PB_StreakPass.w) : 0.0;
        float angle = _PB_Streak.w + _PB_StreakPass.x * 6.2831853 / _PB_Streak2.x;
        o.dir = float2(cos(angle), sin(angle)) * _PB_SrcTexel.xy * _PB_StreakPass.y;
        return o;
    }

    // Taps outside the screen count as black: clamped, the pixels on the edge would be smeared into false rays.
    float4 FragStreak(v2fStreak i) : SV_Target
    {
        float3 sum = 0.0;
        [unroll] for (int k = -3; k <= 3; k++)
        {
            float2 p = i.uv - i.dir * k;
            sum += tex2Dlod(_MainTex, float4(ClampUV(p, _PB_SrcTexel.xy), 0, 0)).rgb * (InsideX(p) * InsideY(p));
        }
        float3 x = tex2Dlod(_PB_StreakSrc, float4(i.uv, 0, 0)).rgb;
        return float4(sum * (i.wBox / 7.0) + x * i.wX, 1.0);
    }

    float3 SampleStreaks(float2 uv)
    {
        return tex2Dlod(_PB_StreakTex, float4(uv, 0, 0)).rgb * _PB_Streak.x;
    }

    // ---- Pass 3: composite by GPU blending, no frame copy (linear colour space).
    // No threshold: dst * (1 - k * c) + k * bloom (energy conserving; c = _PB_Shape.z, the share of the
    // octaves the bloom levels cover: the finer ones stay in the scene).
    // Threshold: dst + k * bloom (the classic look: only the parts above the threshold spread, nothing is
    // taken from the scene). The spikes are always added on top. Alpha of the scene is kept (separate alpha
    // blend).
    float4 FragCompositeBlend(v2f i) : SV_Target
    {
        float3 bloom = SampleBloom(i.uv);
        float3 spikes = SampleStreaks(i.uv);
        // debug views (alpha 1 replaces dst): 4 spikes only, 1 bloom only
        if (_PB_Params.z > 3.5) return float4(spikes, 1.0);
        if (_PB_Params.z > 0.5) return float4(bloom, 1.0);
        float k = _PB_Params.x;
        return float4(bloom * k + spikes, _PB_Prefilter.x > 0.0 ? 0.0 : k * _PB_Shape.z);
    }

    // Scene luminance in stops around 1.0, in false colour, to see how bright the game's highlights really
    // are before tonemapping: 0.25 and below dark blue, 0.5 blue, 1 green, 2 yellow, 4 orange, 8 red,
    // 16 magenta, 32 and above white.
    // (no local array: dynamic indexing is not allowed on every target Unity 5.6 compiles for)
    float3 Ramp(float i)
    {
        return i < 0.5 ? float3(0.0, 0.0, 0.3) : i < 1.5 ? float3(0.0, 0.3, 1.0) : i < 2.5 ? float3(0.0, 0.8, 0.2) :
               i < 3.5 ? float3(1.0, 1.0, 0.0) : i < 4.5 ? float3(1.0, 0.5, 0.0) : i < 5.5 ? float3(1.0, 0.0, 0.0) :
               i < 6.5 ? float3(1.0, 0.0, 1.0) : float3(1.0, 1.0, 1.0);
    }

    float3 FalseColour(float3 c)
    {
        float s = clamp(log2(max(Luma(c), 1e-4)) + 2.0, 0.0, 6.999);   // 0 = 0.25, 7 = 32
        float i0 = floor(s);
        float3 tint = lerp(Ramp(i0), Ramp(i0 + 1.0), s - i0);
        // keep a hint of the image so the scene stays readable
        return tint * (0.6 + 0.4 * saturate(Luma(c)));
    }

    // ---- Pass 4: composite from a copy of the scene (gamma colour space, or the input / luminance views).
    // Same result as pass 3, computed in linear.
    float4 FragCompositeCopy(v2f i) : SV_Target
    {
        float4 scene = tex2D(_PB_SceneTex, i.uv);
        float3 lin = ToLinear(scene.rgb);
        float3 bloom = SampleBloom(i.uv);
        float k = _PB_Params.x;
        float3 spikes = SampleStreaks(i.uv);
        float3 o = (_PB_Prefilter.x > 0.0 ? lin + k * bloom : lin * (1.0 - k * _PB_Shape.z) + k * bloom) + spikes;
        if (_PB_Params.z > 3.5) o = spikes;
        else if (_PB_Params.z > 2.5) o = FalseColour(lin);
        else if (_PB_Params.z > 1.5) o = BloomInput(lin, SunLit(i.uv));
        else if (_PB_Params.z > 0.5) o = bloom;
        return float4(ToOutput(o), scene.a);
    }

    // ---- Pass 16: the sun's shadow mask -> our copy (2 x the spike source grid). Drawn by a buffer on the sun
    // right after the game has computed the mask, whatever camera is rendering: for the city camera only (the
    // vertices collapse otherwise). The quad is already in clip space; the copy keeps the mask's orientation
    // (row for row), so it is read with the same coordinates as the scene. Plain average of the taps as in pass 5
    // (same size of texel).
    struct appdata_quad { float4 vertex : POSITION; };

    v2f vertSunMask(appdata_quad v)
    {
        v2f o;
        o.pos = _PB_Sun.y > 0.5 ? float4(v.vertex.xy, 0.5, 1.0) : float4(0, 0, 0, 0);
        o.uv = v.vertex.xy * 0.5 + 0.5;
    #if UNITY_UV_STARTS_AT_TOP
        o.uv.y = 1.0 - o.uv.y;
    #endif
        return o;
    }

    float4 FragSunMask(v2f i) : SV_Target
    {
        float2 taps = _PB_Taps.zw;
        float m = 0.0;
        [loop] for (float y = 0.5; y < taps.y; y += 1.0)
        [loop] for (float x = 0.5; x < taps.x; x += 1.0)
            m += tex2Dlod(_PB_SunSrc, float4(i.uv + (float2(x, y) / taps - 0.5) * _PB_SunMaskTexel.xy, 0, 0)).r;
        return float4(m / (taps.x * taps.y), _PB_SunMaskTexel.z, 0.0, 1.0);
    }
    ENDCG

    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        Pass // 0 prefilter
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment FragPrefilter
            #pragma target 3.0
            ENDCG
        }
        Pass // 1 downsample
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment FragDown
            #pragma target 3.0
            ENDCG
        }
        Pass // 2 upsample (added onto the larger level)
        {
            Blend One One
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment FragUp
            #pragma target 3.0
            ENDCG
        }
        Pass // 3 composite by blending (lerp, or additive with a threshold)
        {
            Blend One OneMinusSrcAlpha, Zero One
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment FragCompositeBlend
            #pragma target 3.0
            ENDCG
        }
        Pass // 4 composite from a copy
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment FragCompositeCopy
            #pragma target 3.0
            ENDCG
        }
        Pass // 5 spikes: average on the half-texel grid
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment FragStreakPrefilter
            #pragma target 3.0
            ENDCG
        }
        Pass // 6 spikes: one step of a pair of rays (also the first pair's last step, which writes the sum)
        {
            CGPROGRAM
            #pragma vertex vertStreak
            #pragma fragment FragStreak
            #pragma target 3.0
            ENDCG
        }
        Pass // 7 spikes: last step of the other pairs, added to the sum
        {
            Blend One One
            CGPROGRAM
            #pragma vertex vertStreak
            #pragma fragment FragStreak
            #pragma target 3.0
            ENDCG
        }
        Pass // 8 glint focus: horizontal sums and maxima
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment FragFocusMaxH
            #pragma target 3.0
            ENDCG
        }
        Pass // 9 glint focus: vertical, peak test
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment FragFocusPeakV
            #pragma target 3.0
            ENDCG
        }
        Pass // 10 glint focus: horizontal box sum
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment FragBoxH
            #pragma target 3.0
            ENDCG
        }
        Pass // 11 glint focus: vertical box sum
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment FragBoxV
            #pragma target 3.0
            ENDCG
        }
        Pass // 12 glint focus: horizontal sum of the shares
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment FragFocusShareH
            #pragma target 3.0
            ENDCG
        }
        Pass // 13 glint focus: vertical sum of the shares, then the move
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment FragFocusGatherV
            #pragma target 3.0
            ENDCG
        }
        Pass // 14 glint focus: enlargement to the thin-ray texture
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment FragFocusEnlarge
            #pragma target 3.0
            ENDCG
        }
        Pass // 15 spikes: threshold on sliding windows -> spike source
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment FragStreakGate
            #pragma target 3.0
            ENDCG
        }
        Pass // 16 the sun's shadow mask -> our copy (drawn by the buffer on the sun)
        {
            CGPROGRAM
            #pragma vertex vertSunMask
            #pragma fragment FragSunMask
            #pragma target 3.0
            ENDCG
        }
    }
    Fallback Off
}
