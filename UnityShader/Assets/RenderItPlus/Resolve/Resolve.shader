// Dynamic resolution resolve for Render It! Plus (written from scratch).
// Separable resampling with the Mitchell-Netravali family of cubic filters (Mitchell & Netravali 1988):
// pass 0 resamples horizontally, pass 1 vertically. Every source pixel inside the filter footprint is weighted,
// for any factor (1.5, 1.75, 2.5 ... not only powers of two), so thin straight lines (cornices, window sills)
// keep a steady width and brightness instead of flickering as they move across the pixel grid.
//   B = 0,   C = 0.5 : Catmull-Rom  (sharp, slight dark/bright rim on very hard edges)
//   B = 1/3, C = 1/3 : Mitchell     (balanced, the authors' recommendation)
//   B = 1,   C = 0   : cubic B-spline (soft, no rim, least shimmering)
// Radius 2 output pixels when downsampling (the footprint grows with the factor), 2 source pixels when upscaling.
Shader "Hidden/RenderItPlus/Resolve"
{
    Properties { _MainTex ("", 2D) = "white" {} }

    CGINCLUDE
    #include "UnityCG.cginc"

    sampler2D _MainTex;
    float4 _RIPRS_Size;     // xy = source size (px), zw = destination size (px) of this pass
    // x = B, y = C; z = lowest value read, w = lowest value written: 0 for the scene's pixels and for the screen. Between two
    // passes the kernel's negative lobes are kept: cut there, they would leave a rim too bright around lamps at night.
    float4 _RIPRS_Kernel;

    float Cubic(float x)
    {
        float B = _RIPRS_Kernel.x, C = _RIPRS_Kernel.y;
        x = abs(x);
        float x2 = x * x, x3 = x2 * x;
        if (x < 1.0) return ((12.0 - 9.0 * B - 6.0 * C) * x3 + (-18.0 + 12.0 * B + 6.0 * C) * x2 + (6.0 - 2.0 * B)) / 6.0;
        if (x < 2.0) return ((-B - 6.0 * C) * x3 + (6.0 * B + 30.0 * C) * x2 + (-12.0 * B - 48.0 * C) * x + (8.0 * B + 24.0 * C)) / 6.0;
        return 0.0;
    }

    // axis = (1,0) horizontal, (0,1) vertical. uv from the Blit quad (flip handled by Unity).
    float4 Resample(float2 uv, float2 axis)
    {
        float srcN = dot(_RIPRS_Size.xy, axis);
        float dstN = dot(_RIPRS_Size.zw, axis);
        float scale = max(srcN / dstN, 1.0);         // footprint of one output pixel, in source pixels
        float c = dot(uv, axis) * srcN;              // output pixel centre, in source pixel units
        float r = 2.0 * scale;
        float first = floor(c - r + 0.5);            // first source pixel whose centre is inside the footprint
        int n = (int)min(ceil(2.0 * r), 64.0);       // 4 taps x scale: 8 at factor 2, 64 at factor 4 with 4 rows per column
        float other = dot(uv, axis.yx);
        float4 sum = 0.0;
        float wsum = 0.0;
        [loop] for (int k = 0; k < n; k++)
        {
            float ci = first + k + 0.5;              // source pixel centre
            float w = Cubic((ci - c) / scale);
            float t = clamp(ci, 0.5, srcN - 0.5) / srcN;   // edge pixels repeated
            float2 suv = axis.x > 0.5 ? float2(t, other) : float2(other, t);
            // Clamp each tap: a NaN/Inf pixel of the scene would otherwise spread over the whole footprint as a black square.
            float4 s = tex2Dlod(_MainTex, float4(suv, 0, 0));
            sum += w * min(max(s, _RIPRS_Kernel.z), 64.0);
            wsum += w;
        }
        return max(sum / max(wsum, 1e-4), _RIPRS_Kernel.w);
    }

    float4 fragH(v2f_img i) : SV_Target { return Resample(i.uv, float2(1, 0)); }
    float4 fragV(v2f_img i) : SV_Target { return Resample(i.uv, float2(0, 1)); }
    ENDCG

    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment fragH
            #pragma target 3.0
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment fragV
            #pragma target 3.0
            ENDCG
        }
    }
    Fallback Off
}
