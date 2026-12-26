// Local Clarity for Cities: Skylines 1 (Unity 5.6). Written from scratch for this project, MIT licence.
//
// Photographic "clarity": local contrast and fine texture, on the final image (after tonemapping, colour
// grading and anti-aliasing), like a ReShade effect but inside the game.
// Everything is done on log2 luminance, so a change is a ratio (exposure independent) and the colour keeps
// its hue: out = colour * 2^(delta).
//
// Base = an edge-aware smoothing of L: a fast guided filter (He & Sun 2015, "Fast Guided Filter"), self-guided,
// computed at low resolution:
//   mean, mean of squares -> a = var / (var + e^2), b = mean - a * mean -> mean of a, b -> base = a * L + b.
// Across strong edges (variance much larger than e^2) a -> 1 and base follows L: little detail, so halos are
// much weaker than an unsharp mask's (lower Edge threshold = fewer halos, but also less effect).
// Texture = the finest band, L minus the mean of 4 diagonal taps (at least 3 px apart on the diagonal), with a
// noise floor of about one 8-bit step (as in NVIDIA NIS / Adaptive Sharpen), a soft limit so edges do not ring,
// and (when sharpening) held near the range of its own taps (the idea of AMD CAS's limit): it cannot overshoot
// far past its neighbours, so thin lines and stair steps crawl much less without TAA.
// Large scale = the small base against a second guided filter of that base with 4x the radius (half resolution).
// The sky (nothing drawn: depth at the far plane) is left untouched and kept out of the statistics: every
// low-resolution value is a weighted mean over non-sky pixels only, with the coverage in the third channel.
// Local contrast = the band between the two (detail minus the share of texture the guided filter kept in it).
// The bands do not overlap, so -1 on both softens (texture only approximately, because of its noise floor
// and soft limit) and never inverts.
// Highlights: tonemapper shoulders flatten bright facades. There the positive gains rise (up to 2x) and the
// smooth base gets a gentle curve that dips below white and returns to it (the idea of UE5 Local Exposure, here
// on the display image): bright surfaces get room below white and steeper contrast near it; white stays white.
// Any brightening goes softly into the room left below white (as CAS / RCAS limit their lobes to the
// available headroom) instead of being cut flat. Where the effect changes a pixel, a triangular dither of one
// 8-bit step keeps smooth gradients (fog, water, plain walls) from banding.
//
// Runs as the last OnRenderImage image effect of the city camera. Parameters and the two coefficient textures
// are material properties set from C# (LocalClarityBehaviour.cs).
Shader "Hidden/LocalClarity"
{
    Properties
    {
        _MainTex ("", 2D) = "black" {}
    }

    CGINCLUDE
    #include "UnityCG.cginc"

    sampler2D _MainTex;
    float4 _MainTex_TexelSize;
    // low resolution, after the last blur: R = a * cover, G = b * cover, B = cover (share of non-sky pixels around)
    sampler2D _LC_Coeffs;
    sampler2D _LC_CoeffsL;              // the same at half that resolution with 4x the radius (large scale)
    sampler2D_float _CameraDepthTexture;

    // x = local contrast gain, y = texture gain (near, or everywhere without the distance fade), z = shadow protection (0-1),
    // w = 1 if the buffer is gamma encoded (gamma colour space)
    float4 _LC_Params;
    // x = edge threshold squared (e^2, in stops^2), y = texture tap offset in pixels,
    // z = highlight detail (0-1), w = debug view (0 off, 1 split screen, 2 change, 3 weight)
    float4 _LC_Shape;
    // x = local contrast gain, y = texture gain far away (the gains blend from _LC_Params.xy between the fade distances),
    // z = large-scale gain near, w = large-scale gain far (both 0: the large level is not computed nor read)
    float4 _LC_Far;
    // x = 1 if the distance fade is used, y = fade start (m), z = 1 / (fade end - fade start), w = 1 to flip depth
    float4 _LC_Distance;
    // x,y = 1 / size of the low-resolution level, z,w = one column of the image, and as much vertically
    float4 _LC_WorkTexel;
    // Blur: x = sigma (low-resolution texels), y = number of taps on each side
    float4 _LC_Blur;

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

    // 1/1024 keeps near-black pixels (noise, deep shadows) from being amplified as huge log differences
    #define LC_EPS (1.0 / 1024.0)
    #define LC_PIVOT (-2.3219)          // log2(0.2): highlights start above this luminance (perceptual ~0.45)
    #define LC_NOISE 0.012              // stops at white (about one 8-bit step), scaled up in darker tones
    #define LC_TEXTURE_LIMIT 0.25       // stops: soft limit of the texture at strong edges
    #define LC_HIGHLIGHT_CURVE 1.0      // highlight base curve: K * hl * t^2 (1 - t), peak 0.074 stops at hl 0.5
    #define LC_MIN_COVER 1e-3           // below this share of non-sky pixels a low-resolution value carries no information
    #define LC_NO_SKY 0.9999            // cover at or above this: no sky anywhere near (the depth taps are skipped)

    float LinearLuma(float3 c)
    {
        c = saturate(c);   // the image is display referred here
        if (_LC_Params.w > 0.5) c = pow(c, 2.2);
        return dot(c, float3(0.2126, 0.7152, 0.0722));
    }

    float LogOf(float y) { return log2(y + LC_EPS); }
    float LogLuma(float3 c) { return LogOf(LinearLuma(c)); }

    float IsSky(float raw)
    {
        #if defined(UNITY_REVERSED_Z)
        return raw <= 1e-7 ? 1.0 : 0.0;
        #else
        return raw >= 1.0 - 1e-7 ? 1.0 : 0.0;
        #endif
    }

    // The depth texture's coordinates for an image coordinate (manual flip, and Unity's documented D3D case of a
    // source upside down against the depth texture: forward path with MSAA)
    float2 DepthUV(float2 uv)
    {
        float2 duv = _LC_Distance.w > 0.5 ? float2(uv.x, 1.0 - uv.y) : uv;
        #if UNITY_UV_STARTS_AT_TOP
        if (_MainTex_TexelSize.y < 0) duv.y = 1.0 - duv.y;
        #endif
        return duv;
    }

    // Keeps a read inside the texture (the centre of its edge texels), whatever the texture's wrap mode: taps past the
    // screen border (blur, texture taps, depth taps, the prefilter of a size that does not divide) would otherwise
    // wrap around to the opposite border with Repeat addressing. In the prefilter and composite passes _MainTex is
    // the camera image, which has the size of the depth texture; in the blur passes it is the low-resolution level.
    // The two coefficient textures (_LC_Coeffs, _LC_CoeffsL) are read at pixel centres and rely on the C# Clamp.
    float2 Inside(float2 uv)
    {
        float2 h = 0.5 * abs(_MainTex_TexelSize.xy);
        return clamp(uv, h, 1.0 - h);
    }

    float RawDepth(float2 duv) { return tex2Dlod(_CameraDepthTexture, float4(Inside(duv), 0, 0)).r; }

    // Soft threshold of about one 8-bit step: steps and dithering are not amplified (x^3 / (x^2 + n^2))
    float NoiseFloor(float x, float n)
    {
        float x2 = x * x;
        return x * x2 / (x2 + n * n);
    }

    // ---- Pass 0: full resolution -> low resolution, over non-sky pixels only (4x4 taps per texel):
    // R = mean of w L, G = mean of w L^2, B = mean of w (w = 0 on the sky)
    float4 FragPrefilter(v2f i) : SV_Target
    {
        // 4 rows of taps for each row of pixels in a column (dynamic resolution's extra rows; _MainTex: the image)
        float2 taps = float2(4.0, 4.0 * round(_LC_WorkTexel.w * _MainTex_TexelSize.w));
        float3 m = 0;
        [loop] for (float y = 0.5; y < taps.y; y += 1.0)
        [unroll] for (int x = 0; x < 4; x++)
        {
            float2 o = float2(x + 0.5, y) / taps - 0.5;   // from the centre of the low-resolution texel, in texels
            float2 uv = i.uv + o * _LC_WorkTexel.xy;
            float w = 1.0 - IsSky(RawDepth(DepthUV(uv)));
            float l = LogLuma(tex2Dlod(_MainTex, float4(Inside(uv), 0, 0)).rgb);
            m += w * float3(l, l * l, 1.0);
        }
        return float4(m / (taps.x * taps.y), 0);
    }

    // ---- Passes 1, 2: separable Gaussian on RGB (low resolution). Taps are taken in pairs between two texels,
    // at the offset where bilinear filtering returns their weighted sum: half the fetches.
    float4 Blur(float2 uv, float2 dir)
    {
        float s = _LC_Blur.x;
        int n = (int)_LC_Blur.y;
        float k = -0.5 / (s * s);
        float3 sum = tex2Dlod(_MainTex, float4(uv, 0, 0)).rgb;
        float wsum = 1.0;
        [loop] for (int t = 1; t <= n; t += 2)
        {
            float w1 = exp(k * t * t);
            float w2 = t + 1 <= n ? exp(k * (t + 1) * (t + 1)) : 0.0;
            float w = w1 + w2;
            float2 d = dir * ((t * w1 + (t + 1) * w2) / w);
            sum += w * (tex2Dlod(_MainTex, float4(Inside(uv + d), 0, 0)).rgb + tex2Dlod(_MainTex, float4(Inside(uv - d), 0, 0)).rgb);
            wsum += 2.0 * w;
        }
        return float4(sum / wsum, 0);
    }
    // The low-resolution texel size comes from C# (one value for each of the two levels)
    float4 FragBlurH(v2f i) : SV_Target { return Blur(i.uv, float2(_LC_WorkTexel.x, 0)); }
    float4 FragBlurV(v2f i) : SV_Target { return Blur(i.uv, float2(0, _LC_WorkTexel.y)); }

    // ---- Pass 3: guided filter coefficients from the weighted means, weighted again by the cover for the next blur
    float4 FragCoeffs(v2f i) : SV_Target
    {
        float3 m = tex2Dlod(_MainTex, float4(i.uv, 0, 0)).rgb;
        float cover = m.b;
        if (cover < LC_MIN_COVER) return 0;               // only sky here: no information
        float mean = m.r / cover;
        float var = max(m.g / cover - mean * mean, 0.0);
        float a = var / (var + _LC_Shape.x);
        return float4(a * cover, (mean - a * mean) * cover, cover, 0);
    }

    // a, b of a coefficient texel; with no information, a = 1, b = 0 (base = L: no detail is taken out)
    float2 Coeffs(float3 c) { return c.b > LC_MIN_COVER ? c.rg / c.b : float2(1.0, 0.0); }

    // Triangular noise in -1..1, fixed to the screen (no temporal shimmer)
    float Dither(float2 p)
    {
        float r1 = frac(52.9829189 * frac(dot(p, float2(0.06711056, 0.00583715))));
        float r2 = frac(sin(dot(p, float2(12.9898, 78.233))) * 43758.5453);   // independent of r1
        return r1 + r2 - 1.0;
    }

    // ---- Pass 4: composite at full resolution (far = 0 near, 1 beyond the fade end; amount < 1 at the sky's edge)
    // tapOther: 1 for each diagonal texture tap (order l1..l4) on the other side of a sky silhouette (sky against
    // ground or ground against sky); 0 away from the sky
    float4 Composite(float2 uv, float2 pixel, float far, float amount, float3 c, float4 tapOther)
    {
        float4 src = tex2Dlod(_MainTex, float4(uv, 0, 0));
        float3 lin = _LC_Params.w > 0.5 ? pow(saturate(src.rgb), 2.2) : saturate(src.rgb);
        float Y = dot(lin, float3(0.2126, 0.7152, 0.0722));
        float L = LogOf(Y);

        // Edge-aware base and the detail above it
        float2 ab = Coeffs(c);
        float base = ab.x * L + ab.y;
        float detail = L - base;
        // Near the sky (the cover drops towards 0.5 at the horizon) the base terms fade out, so the treated ground
        // meets the untouched sky without a step
        float skyFade = smoothstep(0.5, 1.0, c.b);

        // Finest band: L minus the mean of 4 diagonal taps, and their range for the CAS-style limit
        float2 o = _LC_Shape.y * _LC_WorkTexel.zw;
        float l1 = LogLuma(tex2Dlod(_MainTex, float4(Inside(uv + float2(-o.x, -o.y)), 0, 0)).rgb);
        float l2 = LogLuma(tex2Dlod(_MainTex, float4(Inside(uv + float2( o.x, -o.y)), 0, 0)).rgb);
        float l3 = LogLuma(tex2Dlod(_MainTex, float4(Inside(uv + float2(-o.x,  o.y)), 0, 0)).rgb);
        float l4 = LogLuma(tex2Dlod(_MainTex, float4(Inside(uv + float2( o.x,  o.y)), 0, 0)).rgb);
        // A tap across a sky silhouette takes the pixel's own value: the low-resolution statistics leave the sky out,
        // so the sky must not enter the fine band either (it gave a 2-3 px rim of the wrong sign along silhouettes)
        l1 = lerp(l1, L, tapOther.x);
        l2 = lerp(l2, L, tapOther.y);
        l3 = lerp(l3, L, tapOther.z);
        l4 = lerp(l4, L, tapOther.w);
        float lo = min(min(min(l1, l2), min(l3, l4)), L);
        float hi = max(max(max(l1, l2), max(l3, l4)), L);
        float fineRaw = L - 0.25 * (l1 + l2 + l3 + l4);
        // Local contrast band (between texture and base). Near edges the guided filter keeps only (1 - a) of
        // the fine band in the detail, so only that share is taken out (taking all of it would invert edges)
        float coarse = detail - (1.0 - ab.x) * fineRaw;

        float yp = sqrt(Y);                             // ~ perceptual luma (gamma 2)
        // Noise floor of about one 8-bit step (texture; lower on the smoother bands): steps and dithering are not amplified
        float n = LC_NOISE / max(yp, 0.05);
        float fine = NoiseFloor(fineRaw, n);
        fine /= 1.0 + abs(fine) / LC_TEXTURE_LIMIT;    // soft limit at strong edges
        coarse = NoiseFloor(coarse, 0.3 * n);         // smoother bands: much less quantisation in them

        // Tonal weights. Shadows: from the pixel itself (deep shadows keep their look).
        // Highlights: from the smooth base, so a bright facade is treated as a whole; only positive gains rise.
        float shadow = lerp(1.0, smoothstep(0.0, 0.3, yp), _LC_Params.z);
        float hl = _LC_Shape.z;
        float boost = 1.0 + hl * smoothstep(0.45, 0.85, sqrt(saturate(exp2(base))));
        float2 g = lerp(_LC_Params.xy, _LC_Far.xy, far);   // negative far gains soften the distance
        g *= g > 0.0 ? boost : 1.0;

        // Large scale: the small base against the large filter of that base (whole facades and blocks); zero at
        // edges the large filter keeps (a -> 1), so it never cancels the local bands there. No highlight boost: it
        // would eat the room below white on bright facades.
        float big = 0.0;
        float gL = 0.0;
        UNITY_BRANCH if (_LC_Far.z != 0.0 || _LC_Far.w != 0.0)
        {
            float2 abL = Coeffs(tex2Dlod(_LC_CoeffsL, float4(uv, 0, 0)).rgb);
            big = NoiseFloor((1.0 - abL.x) * base - abL.y, 0.1 * n);
            gL = lerp(_LC_Far.z, _LC_Far.w, far) * skyFade;
        }

        // Texture: when sharpening, the result stays within the range of its own taps widened by half of it
        // (overshoot is limited, grain and lines keep their texture)
        float tex = amount * shadow * g.y * fine;
        float r = 0.5 * (hi - lo);
        if (g.y > 0.0) tex = clamp(L + tex, lo - r, hi + r) - L;
        float delta = amount * shadow * (g.x * coarse + gL * big) + tex;

        // Highlight curve on the base: dips below white and returns to it (t = 0 at the pivot, 1 at white)
        float t = saturate((base - LC_PIVOT) / -LC_PIVOT);
        float lower = LC_HIGHLIGHT_CURVE * hl * t * t * (1.0 - t) * skyFade * amount;

        // Brightening goes softly into the room left below white (no flat clipped dots)
        float mx = max(max(lin.r, lin.g), max(lin.b, 1e-5));
        float room = max(-log2(mx), 1e-4);
        float total = delta - lower;
        if (total > 0.0) total = room * (1.0 - exp(-total / room));

        int view = (int)_LC_Shape.w;
        if (view >= 2)
        {
            // Grey levels meant as displayed values (change view: detail only, without the highlight curve;
            // weight view: mid grey = normal strength, white = double, turning blue with distance): in linear
            // colour space the write encodes them to sRGB
            float v = view == 2 ? saturate(0.5 + delta) : saturate(shadow * boost * 0.5);
            float3 col = view == 3 ? lerp(v.xxx, float3(0.15, 0.35, 1.0), 0.8 * far) : v.xxx;
            if (_LC_Params.w < 0.5) col = pow(col, 2.2);
            return float4(col, src.a);
        }
        if (view == 1 && uv.x < 0.5) return src;

        float ratio = exp2(total);
        // In gamma space, scaling the linear colour by r = scaling the encoded colour by r^(1/2.2)
        if (_LC_Params.w > 0.5) ratio = pow(ratio, 1.0 / 2.2);
        float3 outc = src.rgb * ratio;
        // One 8-bit step of triangular dither where the effect changed the pixel: in linear colour space a step
        // of the sRGB output is about 2 sqrt(c) / 255 (gamma ~2)
        if (abs(total) > 1e-4)
        {
            float3 step = _LC_Params.w > 0.5 ? (1.0 / 255.0).xxx : 2.0 * sqrt(max(outc, 0.0)) / 255.0;
            outc = max(outc + Dither(pixel) * step, 0.0);
        }
        return float4(outc, src.a);
    }

    // The sky (nothing drawn, depth at the far plane) is returned untouched. The pixel's own depth is always
    // read; the 4 diagonal neighbours only where the low-resolution cover says sky is near, or the pixel itself
    // is sky (a sliver too thin for the low-resolution level).
    float4 FragComposite(v2f i) : SV_Target
    {
        float3 c = tex2Dlod(_LC_Coeffs, float4(i.uv, 0, 0)).rgb;
        float2 duv = DepthUV(i.uv);
        float raw = RawDepth(duv);
        float sky = IsSky(raw);
        float centreSky = sky;
        float4 tapOther = 0.0;
        UNITY_BRANCH if (sky > 0.5 || c.b < LC_NO_SKY)
        {
            // The pixel and its 4 diagonal neighbours: only all-sky returns early; a silhouette pixel is treated
            // in proportion, so slightly moving edges (foliage) do not flip between treated and untouched
            float2 d = _MainTex_TexelSize.xy;
            sky += IsSky(RawDepth(duv + float2(-d.x, -d.y))) + IsSky(RawDepth(duv + float2(d.x, -d.y)))
                 + IsSky(RawDepth(duv + float2(-d.x, d.y))) + IsSky(RawDepth(duv + float2(d.x, d.y)));
            UNITY_BRANCH if (sky >= 4.5)
            {
                float4 src = tex2Dlod(_MainTex, float4(i.uv, 0, 0));
                int view = (int)_LC_Shape.w;
                if (view >= 2)
                {
                    // debug views: the sky is neutral (no change: mid grey; weight: black)
                    float v = view == 2 ? 0.5 : 0.0;
                    if (_LC_Params.w < 0.5) v = pow(v, 2.2);
                    return float4(v.xxx, src.a);
                }
                return src;
            }
            // (after the all-sky return) The texture taps of Composite (same offsets): which of them lie across the silhouette
            float2 o = _LC_Shape.y * _LC_WorkTexel.zw;
            // Through DepthUV, as the centre: with a flipped depth (setting, or a flipped source) the y offsets mirror
            float4 tapSky = float4(IsSky(RawDepth(DepthUV(i.uv + float2(-o.x, -o.y)))), IsSky(RawDepth(DepthUV(i.uv + float2(o.x, -o.y)))),
                                   IsSky(RawDepth(DepthUV(i.uv + float2(-o.x, o.y)))), IsSky(RawDepth(DepthUV(i.uv + float2(o.x, o.y)))));
            tapOther = abs(tapSky - centreSky);
        }
        float f = 0.0;
        UNITY_BRANCH if (_LC_Distance.x > 0.5)
        {
            // the centre is sky but not all around: a finite (very far) depth
            #if defined(UNITY_REVERSED_Z)
            if (IsSky(raw) > 0.5) raw = 1e-6;
            #else
            if (IsSky(raw) > 0.5) raw = 1.0 - 1e-6;
            #endif
            f = saturate((LinearEyeDepth(raw) - _LC_Distance.y) * _LC_Distance.z);
        }
        return Composite(i.uv, i.pos.xy, f, 1.0 - sky / 5.0, c, tapOther);
    }
    ENDCG

    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment FragPrefilter
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
        ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment FragBlurH
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
        ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment FragBlurV
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
        ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment FragCoeffs
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
        ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment FragComposite
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
        ENDCG }
    }
    Fallback Off
}
