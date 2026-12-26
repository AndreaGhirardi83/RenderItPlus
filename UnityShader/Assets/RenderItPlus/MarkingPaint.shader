// The light buffer as Intersection Marking Tool's paint must read it (Extras/MarkingPaint.cs): a copy of the camera's,
// texel by texel, plus the ambient light that the paint's own shader leaves out.
Shader "Hidden/RenderItPlus/MarkingPaint" {
CGINCLUDE
#include "UnityCG.cginc"

sampler2D_float _RIPMP_Light;
float4 _RIPMP_Texel;     // xy = 1 / size
float4 _RIPMP_Missing;   // rgb, linear; negative at night

struct appdata { float4 vertex : POSITION; };
struct v2f { float4 pos : SV_POSITION; };

// A quad with corners at -1..1 (ContactShadows.BuildQuad): the whole target.
v2f vert (appdata v)
{
    v2f o;
    o.pos = float4(v.vertex.xy, 0.5, 1.0);
    return o;
}

float4 frag (v2f i) : SV_Target
{
    return tex2Dlod(_RIPMP_Light, float4(i.pos.xy * _RIPMP_Texel.xy, 0.0, 0.0)) + float4(_RIPMP_Missing.rgb, 0.0);
}
ENDCG

SubShader {
    ZTest Always ZWrite Off Cull Off
    Pass {
CGPROGRAM
#pragma target 3.0
#pragma vertex vert
#pragma fragment frag
#pragma exclude_renderers d3d9 d3d11_9x gles
ENDCG
    }
}
Fallback Off
}
