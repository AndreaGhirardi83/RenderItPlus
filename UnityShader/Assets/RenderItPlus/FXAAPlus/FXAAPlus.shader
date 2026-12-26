// FXAA Plus for Render It! Plus - Cities: Skylines 1 (Unity 5.6, built-in).
//
// The FXAA 3.11 "Quality" preset 39 of PostProcessing v1 (the "FXAA" of Render It!), with two changes:
//  - luma from all three channels (Rec. 709 weights, sqrt of the linear luminance), instead of the green channel
//    only: edges between colours with similar green (red roofs on green trees, blue glass on grey) are found too;
//  - the sub-pixel blur changes with the distance: little near the camera, full on thin, distant detail such as
//    trees (the edge thresholds are the same everywhere, from the Quality menu). The distance blend is done in
//    log2 of the eye depth using the nearest of 5 depth samples (the silhouette of a near object keeps the near
//    value on both sides), and only on the pixels FXAA actually changes (after its early exit).
// Runs at the very end of the camera's image effects, after PostProcessing v1 (tonemapping, colour grading).

Shader "Hidden/RenderItPlus/FXAAPlus"
{
    Properties { _MainTex ("", 2D) = "black" {} }

    CGINCLUDE
    #include "UnityCG.cginc"

    sampler2D _MainTex;
    float4 _MainTex_TexelSize;
    sampler2D_float _CameraDepthTexture;

    float4 _FXAAPlus_Params;  // x = sub-pixel near, y = sub-pixel far, z = edge threshold, w = edge threshold min
    float4 _FXAAPlus_Range;   // x = log2(near distance), y = 1 / (log2(far) - log2(near)), z = rows of pixels per column

    // rgb + perceptual luma in alpha: sqrt of the luminance (the game renders in linear colour space). Close to the
    // gamma luma, cheaper than converting the colour, and only luma differences matter to FXAA.
    float4 FxaaPlusFetch(float2 p)
    {
        float4 c = tex2Dlod(_MainTex, float4(p, 0.0, 0.0));
        c.a = sqrt(dot(saturate(c.rgb), float3(0.2126, 0.7152, 0.0722)));
        return c;
    }

    float EyeDepth(float2 uv)
    {
        return LinearEyeDepth(SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uv, 0, 0)));
    }

    // Sub-pixel amount at uv: near value up to the near distance, far value from the far distance.
    float FxaaPlusSubpix(float2 uv)
    {
        float2 o = _MainTex_TexelSize.xy;
        float d = min(min(EyeDepth(uv), min(EyeDepth(uv + float2(o.x, 0)), EyeDepth(uv - float2(o.x, 0)))),
                      min(EyeDepth(uv + float2(0, o.y)), EyeDepth(uv - float2(0, o.y))));
        float t = saturate((log2(max(d, 1e-3)) - _FXAAPlus_Range.x) * _FXAAPlus_Range.y);
        return lerp(_FXAAPlus_Params.x, _FXAAPlus_Params.y, t);
    }

    #define FXAA_PLUS_SUBPIX(uv) FxaaPlusSubpix(uv)   // used by FXAA3.cginc instead of fxaaQualitySubpix
    #define FXAA_PLUS_ROWS _FXAAPlus_Range.z          // used by FXAA3.cginc for the search along vertical edges
    #define FXAA_PC 1
    #define FXAA_HLSL_3 1
    #define FXAA_QUALITY__PRESET 39
    #define FXAA_GREEN_AS_LUMA 0
    #define FXAA_GATHER4_ALPHA 0   // every read must go through FxaaPlusFetch (gather would read the raw alpha)
    #include "FXAA3.cginc"

    float4 Frag(v2f_img i) : SV_Target
    {
        float4 zero = float4(0, 0, 0, 0);
        float4 c = FxaaPixelShader(i.uv, zero, _MainTex, _MainTex, _MainTex, _MainTex_TexelSize.xy,
                                   zero, zero, zero, 0.0, _FXAAPlus_Params.z, _FXAAPlus_Params.w, 0.0, 0.0, 0.0, zero);
        return float4(c.rgb, 1.0);
    }
    ENDCG

    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment Frag
            #pragma target 3.0
            ENDCG
        }
    }
}
