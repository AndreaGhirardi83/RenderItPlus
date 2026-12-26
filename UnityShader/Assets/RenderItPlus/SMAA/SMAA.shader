// SMAA 1x for Render It! Plus - Cities: Skylines 1 (Unity 5.6, built-in).
//
// Weight calculation and neighbourhood blending: the original SMAA by Jimenez, Echevarria, Masia, Navarro and
// Gutierrez (SMAA.cginc = SMAA.hlsl from github.com/iryoku/smaa, MIT licence, see LICENSE-SMAA.txt), used unchanged
// through its SMAA_CUSTOM_SL porting macros. Settings of the "Ultra" preset are uniforms (sliders).
//
// Edge detection is written here (same algorithm as SMAA's colour edge detection, with local contrast adaptation and
// predicated thresholding), so that:
//  - colours are compared in a gamma-like space (sqrt of the linear colour: the game renders in linear colour space,
//    SMAA needs gamma for edges);
//  - the predication / depth edges come straight from the game's depth (log2 of the eye depth, 3 taps), with no
//    extra full-screen pass to linearise the depth.
// Predication off = scale 1, strength 0 (set by SMAAEffect), so one edge pass covers both.
// Runs at the very end of the camera's image effects (after PostProcessing v1: tonemapping, color grading).

Shader "Hidden/RenderItPlus/SMAA"
{
    Properties { _MainTex ("", 2D) = "black" {} }

    CGINCLUDE
    #include "UnityCG.cginc"

    float4 _SMAA_RTMetrics;   // (1/w, 1/h, w, h)
    float4 _SMAA_Params;      // x = threshold, y = max search steps, z = max diagonal steps, w = corner rounding (0-100)
    float4 _SMAA_Predication; // x = depth threshold (log2 units), y = scale, z = strength
    float _SMAA_VerticalSteps; // max search steps along vertical edges (_SMAA_Params.y: along horizontal ones)

    #define SMAA_RT_METRICS _SMAA_RTMetrics
    #define SMAA_THRESHOLD _SMAA_Params.x
    #define SMAA_MAX_SEARCH_STEPS _SMAA_Params.y
    #define SMAA_MAX_SEARCH_STEPS_DIAG _SMAA_Params.z
    #define SMAA_CORNER_ROUNDING _SMAA_Params.w

    // Porting macros (SMAA_CUSTOM_SL): explicit-LOD reads everywhere (no gradients inside branches and loops).
    #define SMAA_CUSTOM_SL 1
    #define SMAATexture2D(tex) sampler2D tex
    #define SMAATexturePass2D(tex) tex
    #define SMAASampleLevelZero(tex, coord) tex2Dlod(tex, float4(coord, 0.0, 0.0))
    #define SMAASampleLevelZeroPoint(tex, coord) tex2Dlod(tex, float4(coord, 0.0, 0.0))
    #define SMAASampleLevelZeroOffset(tex, coord, offset) tex2Dlod(tex, float4(coord + offset * SMAA_RT_METRICS.xy, 0.0, 0.0))
    #define SMAASample(tex, coord) tex2Dlod(tex, float4(coord, 0.0, 0.0))
    #define SMAASamplePoint(tex, coord) tex2Dlod(tex, float4(coord, 0.0, 0.0))
    #define SMAASampleOffset(tex, coord, offset) tex2Dlod(tex, float4(coord + offset * SMAA_RT_METRICS.xy, 0.0, 0.0))
    #define SMAA_FLATTEN [flatten]
    #define SMAA_BRANCH [branch]
    #define SMAA_AREATEX_SELECT(sample) sample.rg
    #define SMAA_SEARCHTEX_SELECT(sample) sample.r
    #include "SMAA.cginc"

    sampler2D _MainTex;          // colour (edge detection and final blend)
    sampler2D _SMAA_EdgesTex;
    sampler2D _SMAA_BlendTex;
    sampler2D _SMAA_AreaTex;
    sampler2D _SMAA_SearchTex;
    sampler2D_float _CameraDepthTexture;

    // ---------------------------------------------------------------- edge detection (pass 0)
    struct v2f_edge
    {
        float4 pos : SV_POSITION;
        float2 uv : TEXCOORD0;
        float4 o0 : TEXCOORD1;
        float4 o1 : TEXCOORD2;
        float4 o2 : TEXCOORD3;
    };

    v2f_edge VertEdge(appdata_img v)
    {
        v2f_edge o;
        o.pos = UnityObjectToClipPos(v.vertex);
        o.uv = v.texcoord.xy;
        float4 off[3];
        SMAAEdgeDetectionVS(o.uv, off);
        o.o0 = off[0]; o.o1 = off[1]; o.o2 = off[2];
        return o;
    }

    float3 ColorGamma(float2 uv)
    {
        return sqrt(saturate(tex2Dlod(_MainTex, float4(uv, 0, 0)).rgb));
    }

    // log2 of the eye depth: a constant difference = the same relative step at any distance (CS1 spans metres to km)
    float LogDepth(float2 uv)
    {
        return log2(max(LinearEyeDepth(SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uv, 0, 0))), 1e-3));
    }

    // Depth edges with the current pixel, left and top neighbours: 1 where the depth jumps.
    float2 DepthEdges(v2f_edge i)
    {
        float d = LogDepth(i.uv);
        float2 delta = abs(d.xx - float2(LogDepth(i.o0.xy), LogDepth(i.o0.zw)));
        return step(_SMAA_Predication.x, delta);
    }

    // Largest colour channel difference
    float Diff(float3 a, float3 b)
    {
        float3 t = abs(a - b);
        return max(max(t.r, t.g), t.b);
    }

    // SMAA colour edge detection with local contrast adaptation and predication from the depth (pass 0).
    float4 FragEdge(v2f_edge i) : SV_Target
    {
        float3 C = ColorGamma(i.uv);
        float3 Cleft = ColorGamma(i.o0.xy);
        float3 Ctop = ColorGamma(i.o0.zw);
        float4 delta;
        delta.x = Diff(C, Cleft);
        delta.y = Diff(C, Ctop);
        float threshold = _SMAA_Predication.y * SMAA_THRESHOLD;
        // Below the lowest threshold whatever the depth says (most pixels): the depth is not read. The target was cleared to 0.
        if (max(delta.x, delta.y) < threshold * (1.0 - _SMAA_Predication.z)) discard;
        float2 edges = step(threshold * (1.0 - _SMAA_Predication.z * DepthEdges(i)), delta.xy);
        if (dot(edges, float2(1.0, 1.0)) == 0.0) discard;

        float3 Cright = ColorGamma(i.o1.xy);
        float3 Cbottom = ColorGamma(i.o1.zw);
        delta.z = Diff(C, Cright);
        delta.w = Diff(C, Cbottom);
        float2 maxDelta = max(delta.xy, delta.zw);

        float3 Cleftleft = ColorGamma(i.o2.xy);
        float3 Ctoptop = ColorGamma(i.o2.zw);
        delta.z = Diff(Cleft, Cleftleft);
        delta.w = Diff(Ctop, Ctoptop);
        maxDelta = max(maxDelta.xy, delta.zw);
        float finalDelta = max(maxDelta.x, maxDelta.y);

        // local contrast adaptation: an edge next to a much stronger one is dropped
        edges.xy *= step(finalDelta, SMAA_LOCAL_CONTRAST_ADAPTATION_FACTOR * delta.xy);
        return float4(edges, 0.0, 0.0);
    }

    // ---------------------------------------------------------------- blend weights (pass 1)
    struct v2f_weight
    {
        float4 pos : SV_POSITION;
        float2 uv : TEXCOORD0;
        float2 pix : TEXCOORD1;
        float4 o0 : TEXCOORD2;
        float4 o1 : TEXCOORD3;
        float4 o2 : TEXCOORD4;
    };

    v2f_weight VertWeight(appdata_img v)
    {
        v2f_weight o;
        o.pos = UnityObjectToClipPos(v.vertex);
        o.uv = v.texcoord.xy;
        float4 off[3];
        SMAABlendingWeightCalculationVS(o.uv, o.pix, off);
        o.o0 = off[0]; o.o1 = off[1]; o.o2 = off[2];
        // (where the searches up and down end: SMAA.cginc has one number of steps for both directions)
        o.o2.zw += float2(-2.0, 2.0) * ((_SMAA_VerticalSteps - _SMAA_Params.y) * _SMAA_RTMetrics.y);
        return o;
    }

    float4 FragWeight(v2f_weight i) : SV_Target
    {
        float4 off[3] = { i.o0, i.o1, i.o2 };
        return SMAABlendingWeightCalculationPS(i.uv, i.pix, off, _SMAA_EdgesTex, _SMAA_AreaTex, _SMAA_SearchTex, float4(0, 0, 0, 0));
    }

    // ---------------------------------------------------------------- neighbourhood blending (pass 2)
    struct v2f_blend
    {
        float4 pos : SV_POSITION;
        float2 uv : TEXCOORD0;
        float4 o : TEXCOORD1;
    };

    v2f_blend VertBlend(appdata_img v)
    {
        v2f_blend o;
        o.pos = UnityObjectToClipPos(v.vertex);
        o.uv = v.texcoord.xy;
        SMAANeighborhoodBlendingVS(o.uv, o.o);
        return o;
    }

    float4 FragBlend(v2f_blend i) : SV_Target
    {
        return SMAANeighborhoodBlendingPS(i.uv, i.o, _MainTex, _SMAA_BlendTex);
    }

    ENDCG

    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        // 0: edge detection
        Pass { CGPROGRAM
            #pragma vertex VertEdge
            #pragma fragment FragEdge
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG }
        // 1: blend weights
        Pass { CGPROGRAM
            #pragma vertex VertWeight
            #pragma fragment FragWeight
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG }
        // 2: neighbourhood blending
        Pass { CGPROGRAM
            #pragma vertex VertBlend
            #pragma fragment FragBlend
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG }
    }
}
