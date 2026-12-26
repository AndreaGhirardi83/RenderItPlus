// Local exposure for Render It! Plus - Cities: Skylines 1 (Unity 5.6, built-in). Written from scratch, MIT.
//
// The idea of Unreal Engine 5's "Local Exposure", done our own way: on the HDR image, BEFORE the tonemapper,
// the smooth brightness of large areas ("base") is compressed around the frame average, while the detail
// on top of it is kept. A sunlit facade is pulled down as a whole, so the tonemapper's shoulder no longer
// flattens its plaster, joints and window frames; mid tones (the average) stay where they are.
//
// Everything is on log2 luminance, so changes are ratios applied to the whole colour (hue and saturation kept):
//   L = log2(Y), base = edge-aware smoothing of L, detail = L - base, d = base - average
//   d' = highlights above "start" compressed by "highlight contrast" (soft knee), shadows below -start by
//        "shadow contrast"; L' = average + d' + detail * "detail strength"; colour *= 2^(L' - L)
// Base: fast guided filter (He & Sun 2015) of L, self-guided, at low resolution (about 270 px high), upsampled
// through its linear coefficients: where a step in brightness is much larger than the edge threshold (sun and
// shadow, a building against the sky) the base follows the edge, so there are no halos around it.
// Average: mean of log luminance (geometric mean), reduced 4x4 at a time down to 1x1 (pass 6), smoothed in
// time (pass 5), so the pivot does not jump when the camera moves.
Shader "Hidden/RenderItPlus/LocalExposure"
{
    Properties
    {
        _MainTex ("", 2D) = "black" {}
    }

    CGINCLUDE
    #include "UnityCG.cginc"

    sampler2D _MainTex;
    float4 _MainTex_TexelSize;
    sampler2D _RIPLE_Coeffs;    // low resolution: R = a, G = b
    sampler2D _RIPLE_Avg;       // 1x1: R = smoothed average of L
    sampler2D_float _CameraDepthTexture;

    // x = highlight contrast, y = shadow contrast, z = detail strength, w = 1 if the buffer is gamma encoded
    float4 _RIPLE_Params;
    // x = highlight start (stops above average), y = shadow start (stops below), z = knee width (stops),
    // w = debug view (0 off, 1 split screen, 2 change)
    float4 _RIPLE_Shape;
    // x = edge threshold squared (stops^2), y = unused, z = adaptation (0-1), w = unused
    float4 _RIPLE_Misc;
    // x,y = 1 / size of the low-resolution level, z = rows of pixels per column
    float4 _RIPLE_WorkTexel;
    // Blur: x = sigma (low-resolution texels), y = taps on each side
    float4 _RIPLE_Blur;
    // Average chain: xy = size of one destination texel in source uv (set before each step)
    float4 _RIPLE_DownTexel;
    // Weaker up close: x = 1 on, y = highlight contrast up close, z = near distance (m), w = 1 / (far - near)
    float4 _RIPLE_Near;
    // x,y = 1 / render size (depth read at the pixel being written, as the aerial perspective does)
    float4 _RIPLE_Screen;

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

    #define LE_EPS (1.0 / 4096.0)

    float Luma(float3 c)
    {
        c = max(c, 0.0);   // HDR: no upper clamp
        if (_RIPLE_Params.w > 0.5) c = pow(c, 2.2);
        return dot(c, float3(0.2126, 0.7152, 0.0722));
    }

    // Clamped: one inf/NaN pixel would otherwise spread through the blur and stick in the time-smoothed average
    float LogLuma(float3 c) { float l = log2(Luma(c) + LE_EPS); return l == l ? clamp(l, -12.0, 16.0) : -12.0; }

    // ---- Pass 0: full resolution -> low resolution, R = mean of L, G = mean of L^2 (4x4 taps per texel,
    // 4 more rows of them for each extra row of pixels per column)
    float4 FragPrefilter(v2f i) : SV_Target
    {
        float2 taps = float2(4.0, 4.0 * _RIPLE_WorkTexel.z);
        float2 m = 0;
        [loop] for (float y = 0.5; y < taps.y; y += 1.0)
        [unroll] for (int x = 0; x < 4; x++)
        {
            float2 o = float2(x + 0.5, y) / taps - 0.5;
            float l = LogLuma(tex2Dlod(_MainTex, float4(i.uv + o * _RIPLE_WorkTexel.xy, 0, 0)).rgb);
            m += float2(l, l * l);
        }
        return float4(m / (taps.x * taps.y), 0, 0);
    }

    // ---- Passes 1, 2: separable Gaussian on RG (low resolution)
    float4 Blur(float2 uv, float2 dir)
    {
        float s = _RIPLE_Blur.x;
        int n = (int)_RIPLE_Blur.y;
        float k = -0.5 / (s * s);
        float2 sum = tex2Dlod(_MainTex, float4(uv, 0, 0)).rg;
        float wsum = 1.0;
        // Two taps per bilinear fetch (texels t and t+1, the textures are bilinear): same weights, half the reads.
        [loop] for (int t = 1; t <= n; t += 2)
        {
            float w1 = exp(k * t * t);
            float w2 = t + 1 <= n ? exp(k * (t + 1) * (t + 1)) : 0.0;
            float w = w1 + w2;
            float2 d = dir * ((t * w1 + (t + 1) * w2) / w);
            sum += w * (tex2Dlod(_MainTex, float4(uv + d, 0, 0)).rg + tex2Dlod(_MainTex, float4(uv - d, 0, 0)).rg);
            wsum += 2.0 * w;
        }
        return float4(sum / wsum, 0, 0);
    }
    float4 FragBlurH(v2f i) : SV_Target { return Blur(i.uv, float2(_MainTex_TexelSize.x, 0)); }
    float4 FragBlurV(v2f i) : SV_Target { return Blur(i.uv, float2(0, _MainTex_TexelSize.y)); }

    // ---- Pass 3: guided filter coefficients
    float4 FragCoeffs(v2f i) : SV_Target
    {
        float2 m = tex2Dlod(_MainTex, float4(i.uv, 0, 0)).rg;
        float var = max(m.y - m.x * m.x, 0.0);
        float a = var / (var + _RIPLE_Misc.x);
        return float4(a, m.x - a * m.x, 0, 0);
    }

    // Soft-knee compressor on x (stops above the knee point): slope 1 below, slope s above, quadratic in between.
    float Knee(float x, float s, float w)
    {
        if (x <= -0.5 * w) return x;
        if (x >= 0.5 * w) return s * x;
        float u = x + 0.5 * w;
        return x + (s - 1.0) * u * u / (2.0 * w);
    }

    // ---- Pass 4: composite at full resolution
    float4 FragComposite(v2f i) : SV_Target
    {
        float4 src = tex2D(_MainTex, i.uv);
        float L = LogLuma(src.rgb);
        float2 ab = tex2D(_RIPLE_Coeffs, i.uv).rg;
        float base = ab.x * L + ab.y;
        float detail = L - base;
        float avg = tex2Dlod(_RIPLE_Avg, float4(0.5, 0.5, 0, 0)).r;

        float w = max(_RIPLE_Shape.z, 0.01);
        float d = base - avg;
        // Highlights: above +start. "Weaker up close": the slope goes from the up-close value (eye depth <= near)
        // to "Highlight contrast" (>= far); the sky (far plane) counts as far.
        float hc = _RIPLE_Params.x;
        [branch] if (_RIPLE_Near.x > 0.5)
        {
            float z = LinearEyeDepth(SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(i.pos.xy * _RIPLE_Screen.xy, 0, 0)));
            float t = saturate((z - _RIPLE_Near.z) * _RIPLE_Near.w);
            hc = lerp(_RIPLE_Near.y, hc, t * t * (3.0 - 2.0 * t));
        }
        d = _RIPLE_Shape.x + Knee(d - _RIPLE_Shape.x, hc, w);
        // Shadows: below -start (mirrored)
        d = -_RIPLE_Shape.y - Knee(-d - _RIPLE_Shape.y, _RIPLE_Params.y, w);

        float newL = avg + d + detail * _RIPLE_Params.z;
        float delta = clamp(newL - L, -4.0, 4.0);

        int view = (int)_RIPLE_Shape.w;
        if (view == 2) return float4(saturate(0.5 + 0.25 * delta).xxx, src.a);   // grey = no change, darker = pulled down
        if (view == 1 && i.uv.x < 0.5) return src;

        float ratio = exp2(delta);
        if (_RIPLE_Params.w > 0.5) ratio = pow(ratio, 1.0 / 2.2);   // gamma-encoded buffer
        return float4(src.rgb * ratio, src.a);
    }

    // ---- Pass 5: time-smoothed average of L, blended into a 1x1 target (alpha = adaptation of this frame)
    float4 FragAdapt(v2f i) : SV_Target
    {
        float avg = tex2Dlod(_MainTex, float4(0.5, 0.5, 0, 0)).r;
        avg = avg == avg ? clamp(avg, -12.0, 16.0) : 0.0;
        return float4(avg, 0, 0, _RIPLE_Misc.z);
    }

    // ---- Pass 6: average of the 4x4 source area covered by one destination texel (R and G)
    float4 FragDown(v2f i) : SV_Target
    {
        float2 m = 0;
        [unroll] for (int y = 0; y < 4; y++)
        [unroll] for (int x = 0; x < 4; x++)
        {
            float2 o = (float2(x, y) + 0.5) * 0.25 - 0.5;
            m += tex2Dlod(_MainTex, float4(saturate(i.uv + o * _RIPLE_DownTexel.xy), 0, 0)).rg;
        }
        return float4(m / 16.0, 0, 0);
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
        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment FragAdapt
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment FragDown
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG }
    }
    Fallback Off
}
