// Contact shadows for Render It! Plus - Cities: Skylines 1 (Unity 5.6, built-in).
// Written from scratch for this project. The algorithm is in ContactShadowsCore.cginc (shared with
// SunShadows.shader, which runs it inside the sun shadow pass when that is enabled).
//
// After Unity has computed the sun's screen-space shadow mask, each pixel reconstructs its position
// from depth and steps a few metres towards the sun in view space. If a point on the ray ends up
// behind the visible surface (within a "thickness"), the pixel is in shadow.
// The result multiplies the mask (Blend DstColor Zero): it only affects direct sunlight, not ambient;
// it completes the shadow map where it is too coarse (bases of buildings, props, trees).
//
// Pass 0 - apply (multiplies the mask)
// Pass 1 - debug: replaces the mask with contact shadows only (normal shadows disappear too)
//
// The quad is already in clip space (vertices -1..1): the vertex shader ignores the matrices.

Shader "Hidden/RenderItPlus/ContactShadows"
{
    CGINCLUDE
    #include "UnityCG.cginc"

    sampler2D_float _CameraDepthTexture;
    #include "ContactShadowsCore.cginc"

    struct appdata { float4 vertex : POSITION; };
    struct v2f { float4 pos : SV_POSITION; };

    v2f vert(appdata v)
    {
        v2f o;
        o.pos = float4(v.vertex.xy, 0.5, 1.0);
        return o;
    }

    float4 frag(v2f i) : SV_Target
    {
        float2 uv = i.pos.xy * _RIPCS_Texel.xy;
        // Cheap exits before the 8 neighbour taps: effect off, sky, beyond the fade distance.
        if (_RIPCS_Test.w <= 0.0) return float4(1, 1, 1, 1);
        float raw = RIP_RawAt(uv);
        if (RIP_IsSky(raw) || LinearEyeDepth(raw) >= _RIPCS_Fade.x + 1.0 / _RIPCS_Fade.y)
            return float4(1, 1, 1, 1);
        float lit = RIP_ContactLit(i.pos, RIP_Surface(uv));
        return float4(lit, lit, lit, 1);
    }

    ENDCG

    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        Pass   // 0 - multiplies the sun's shadow mask
        {
            Blend DstColor Zero
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 1 - debug: replaces the mask
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }
    }
    Fallback Off
}
