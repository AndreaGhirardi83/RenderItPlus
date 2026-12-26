// Roads and terrain mask for Render It! Plus's physical lighting (Extras/PhysicalLight.cs).
// Drawn by a command buffer at CameraEvent.AfterFinalPass into the mask (RHalf), with the camera's own depth and
// stencil bound. Pass 1, only where the game's terrain and network shaders
// have set stencil bit 1 (Ref 1, WriteMask 1, Replace in their final pass; the game's decals test the same bit):
// plus the eye depth. Pass 0, everywhere else: minus the eye depth. Read by the next frame's lighting pass (PhysicalLight.shader), reprojected: the sign says
// roads and terrain, the depth whether the mask saw the same surface (not a car or a building that has moved off it).
Shader "Hidden/RenderItPlus/GroundMask" {
CGINCLUDE
#include "UnityCG.cginc"

sampler2D_float _CameraDepthTexture;
float4 _RIPPL_MaskTexel;   // xy = 1 / the mask's size (what the camera draws)

struct appdata { float4 vertex : POSITION; };
struct v2f { float4 pos : SV_POSITION; };

// A quad with corners at -1..1 (ContactShadows.BuildQuad): the whole target.
v2f vert (appdata v)
{
    v2f o;
    o.pos = float4(v.vertex.xy, 0.5, 1.0);
    return o;
}

// The eye depth at this very pixel (pixel centre: no filtering between pixels).
float EyeDepth (v2f i)
{
    return LinearEyeDepth(tex2Dlod(_CameraDepthTexture, float4(i.pos.xy * _RIPPL_MaskTexel.xy, 0.0, 0.0)).r);
}

float4 fragOther (v2f i) : SV_Target { return -EyeDepth(i); }
float4 fragGround (v2f i) : SV_Target { return EyeDepth(i); }
ENDCG

SubShader {
    ZTest Always ZWrite Off Cull Off

    // Pass 0: every pixel that is not roads or terrain.
    Pass {
        Stencil { Ref 1 ReadMask 1 Comp NotEqual }
CGPROGRAM
#pragma target 3.0
#pragma vertex vert
#pragma fragment fragOther
#pragma exclude_renderers d3d9 d3d11_9x gles
ENDCG
    }

    // Pass 1: roads and terrain, on the game's stencil bit.
    Pass {
        Stencil { Ref 1 ReadMask 1 Comp Equal }
CGPROGRAM
#pragma target 3.0
#pragma vertex vert
#pragma fragment fragGround
#pragma exclude_renderers d3d9 d3d11_9x gles
ENDCG
    }
}
Fallback Off
}
