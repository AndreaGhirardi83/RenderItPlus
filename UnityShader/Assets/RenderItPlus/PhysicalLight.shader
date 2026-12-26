// Physical lighting pass for Render It! Plus: how the sun, the moon and Unity's other lights land on the city.
// Put in place of Unity's own (Hidden/Internal-PrePassLighting) with
// GraphicsSettings.SetCustomShader(BuiltinShaderType.LegacyDeferredLighting) by Extras/PhysicalLight.cs.
//
// Based on Unity's built-in Hidden/Internal-PrePassLighting (Unity built-in shader source, Copyright (c) 2016 Unity
// Technologies, MIT license: LICENSE-Unity-builtin-shaders.txt). The structure (light parameters, shadow, fade, the
// LDR and HDR passes) is Unity's; the specular term and the normal read-back are ours.
//
// What the game does with this pass (its shaders' disassembly, read 2026-12-12):
//  - its objects write the world normal into _CameraNormalsTexture (ARGB32: 8 bits a channel) and in the alpha
//    max(1, 32 gloss^2) on buildings, props, vehicles and roads, 1 on terrain, 0 on trees (and in info views):
//    saturated to 1, Unity's exponent is always 128, whatever the asset. gloss = 1 - _XYSMap.b, the asset's own
//    specular map, only scales the highlight's strength (below);
//  - their final pass makes colour = (light.rgb + SH ambient) x (albedo + light.a x k + reflections) + ..., with
//    k = 0.5 gloss on buildings, props and vehicles, gloss on roads (dry), 0 on dry terrain (wetness only); trees
//    and grass never read light.a;
//  - the city's lamps (Custom/Lights/Group, the game's own) add their light and a Blinn highlight to this buffer
//    after this pass (CameraEvent.AfterLighting): not changed here.
// So light.a must hold the highlight divided by what the final pass multiplies it by again. Gain = 1/k = 2 gives a
// building, prop or vehicle with gloss 1 a whole dielectric's highlight; roads, whose k has no 0.5, get twice that
// (one gain for all in this pass), except where the roads and terrain mask (below) finds them.
//
// _RIPPL_Spec.w = 0: exactly Unity's pass (the state when the option is off but the shader is still set).
// _RIPPL_Spec.w = 1 (physical):
//  - normals read back without the 8-bit offset: 0.5 has no 8-bit code, so an axis that is exactly 0 comes back as
//    +-1/255 (0.22 deg): a flat roof or road tilted toward or away from a sun 1 deg high gets up to +-22% of its
//    light. Components within that step of 0 are 0 (the tilt left is at most the 8-bit step itself);
//  - specular: GGX distribution, height-correlated Smith visibility, Schlick Fresnel from F0 = 0.04 (every
//    dielectric: plaster, glass, paint, asphalt), energy kept (the lobe gets wider and dimmer together);
//  - one roughness for every surface (_RIPPL_Spec.y = GGX alpha): the game gives this pass no per-material value;
//    roads and terrain have their own (_RIPPL_Ground.y) and gain 1 (their final pass has k = gloss, no 0.5): the
//    game marks them in the stencil only in its final pass, after this one, so _RIPPL_GroundMask holds the mark as
//    the previous frame left it (GroundMask.shader: +eye depth on roads and terrain, -eye depth elsewhere) and is
//    read at this pixel's position in that frame. Where the depth there is not this point's (a car or a building
//    edge that has moved off it, the screen's edge), the pixel counts as road or terrain: the dimmer of the two
//    mistakes (no bright streak behind moving cars);
//  - the sun as a disc 0.53 deg wide (representative point + the sphere-light normalisation of Karis 2013): no
//    pin-point glints on very smooth surfaces. Directional lights only;
//  - specular antialiasing (Tokuyoshi and Kaplanyan 2019): the normal's change across the pixel widens the lobe, so
//    the fine detail of the assets' own normal maps does not sparkle in the distance. The normals are the asset's,
//    untouched: only the lobe's width changes;
//  - light.a = highlight / (this light + ambient at the normal): the final pass multiplies it back. Exact where
//    this light is the only one (the sun by day); other lights, the ambient occlusion and the bounce light that
//    change the buffer later scale it by their ratio (a few % in sunlight);
//  - diffuse: Unity's Lambert, unchanged (the same brightness as the game).
// _RIPPL_Misc.x: debug view. 1 = specular only (direct diffuse removed), 2 = the normals' alpha (the game's
// "shininess" channel) shown as white light (trees 0 = black, buildings 1 = white), 3 = the roads and terrain mask
// as this pass reads it (white = roads and terrain; all black when the mask is not in use).

Shader "Hidden/RenderItPlus/PhysicalLight" {
Properties {
    _LightTexture0 ("", any) = "" {}
    _LightTextureB0 ("", 2D) = "" {}
    _ShadowMapTexture ("", any) = "" {}
}
SubShader {

CGINCLUDE
#include "UnityCG.cginc"
#include "UnityDeferredLibrary.cginc"

sampler2D _CameraNormalsTexture;
float4 _CameraNormalsTexture_ST;

// x: Gain x strength (Gain = 1/k = 2: s = 1 gets a whole dielectric's highlight), y: GGX alpha (roughness^2),
// z: sin of the sun's angular radius (0: a point), w: 1 = physical, 0 = Unity's pass.
float4 _RIPPL_Spec;
// x: debug view (0 off, 1 specular only, 2 normals' alpha); y: least value of the divide (night: the city's lamps
// add their light to this buffer after this pass and the final pass would multiply the moon's highlight by it).
float4 _RIPPL_Misc;
// Luminance weights of the game's colour space for Unity's own pass (w = 0), set once by PhysicalLight.cs (w = 1);
// unset (0), UnityCG's Luminance of the bundle's colour space is used.
float4 _RIPPL_LumW;
// Roads and terrain: x = 1 while the city camera renders with a valid mask (0 for every other camera), y = their GGX
// alpha, z = their gain x strength, w = the angle one mask pixel spans (radians). _RIPPL_PrevVP: the previous frame's projection x view (OpenGL convention, as
// Camera.projectionMatrix), whose clip space maps to the mask's uv as ndc x 0.5 + 0.5 and whose w is the eye depth
// the mask holds. The mask is point-filtered (no blend between a road and the car next to it).
float4 _RIPPL_Ground;
float4x4 _RIPPL_PrevVP;
sampler2D_float _RIPPL_GroundMask;
// Same surface: eye depths within 5 cm + 0.1% (half precision holds 0.05%; a car is 1-2 m thick), plus 0.71 of a mask
// pixel's depth change on a surface seen edge-on (the nearest texel can be half a pixel away on both axes when the
// camera moves), plus two steps of a 24-bit depth buffer for each of the two depths compared (z^2 / near x 2.4e-7).
#define RIPPL_SAME_ABS 0.05
#define RIPPL_SAME_REL 0.001
// The ambient light as the game's final pass adds it (Unity's L2 spherical harmonics), set by GTAOBehaviour.UpdateAmbientSH.
float4 _GTAO_SHAr, _GTAO_SHAg, _GTAO_SHAb, _GTAO_SHBr, _GTAO_SHBg, _GTAO_SHBb, _GTAO_SHC;

// The 8-bit step of the normals buffer, decoded (2/255), and half of it plus a margin: what 0.5 comes back as.
#define RIPPL_SNAP 0.0045
// Most the specular antialiasing may add to alpha^2 (Tokuyoshi and Kaplanyan's threshold).
#define RIPPL_AA_MAX 0.18
// Luminance with fixed Rec.709 weights (UnityCG's Luminance depends on the colour space the bundle was built in).
#define RIPPL_LUM(c) dot(c, float3(0.2126, 0.7152, 0.0722))
// The 8-bit normals' own code step seen by ddx/ddy (0.5 x (2/255)^2 x 2 axes): not detail, left out of the AA.
#define RIPPL_AA_FLOOR 6.2e-5
// Kept above 0 where they are divided by.
#define RIPPL_LEAST 1e-4

float3 RIPPL_Ambient(float3 n)
{
    float4 n1 = float4(n, 1.0);
    float3 x1 = float3(dot(_GTAO_SHAr, n1), dot(_GTAO_SHAg, n1), dot(_GTAO_SHAb, n1));
    float4 vB = n.xyzz * n.yzzx;
    float3 x2 = float3(dot(_GTAO_SHBr, vB), dot(_GTAO_SHBg, vB), dot(_GTAO_SHBb, vB));
    float3 x3 = _GTAO_SHC.rgb * (n.x * n.x - n.y * n.y);
    return max(x1 + x2 + x3, 0.0);
}

// pi x D x Vis x F x n.l per unit of the light's colour: the highlight in the units of this buffer (Unity puts pi
// into the light's colour: Lambert is colour x n.l). l is the light's centre (n.l, Fresnel), ls the point of the
// sun's disc nearest the mirror direction (the distribution).
float RIPPL_Specular(float3 n, float3 v, float3 l, float3 ls, float alpha, float norm)
{
    float nl = dot(n, l);
    if (nl <= 0.0)
        return 0.0;
    float nv = max(dot(n, v), RIPPL_LEAST);
    float3 hv = ls + v;
    float3 h = hv * rsqrt(max(dot(hv, hv), 1e-8));
    float nh = saturate(dot(n, h));
    float a2 = alpha * alpha;
    float d = nh * nh * (a2 - 1.0) + 1.0;
    float distribution = a2 / (UNITY_PI * d * d) * norm;
    float gv = nl * sqrt(nv * nv * (1.0 - a2) + a2);
    float gl = nv * sqrt(nl * nl * (1.0 - a2) + a2);
    float visibility = 0.5 / max(gv + gl, 1e-6);
    float m = 1.0 - saturate(dot(l, h));
    float m2 = m * m;
    float fresnel = 0.04 + 0.96 * (m2 * m2 * m);
    return UNITY_PI * distribution * visibility * fresnel * nl;
}

half4 CalculateLight (unity_v2f_deferred i)
{
    float3 wpos;
    float2 uv;
    half3 lightDir;
    float atten, fadeDist;
    UnityDeferredCalculateLightParams (i, wpos, uv, lightDir, atten, fadeDist);

    half4 nspec = tex2D (_CameraNormalsTexture, TRANSFORM_TEX(uv, _CameraNormalsTexture));
    float3 raw = nspec.rgb * 2.0 - 1.0;
    float physical = _RIPPL_Spec.w;

    half4 res;
    if (physical < 0.5)
    {
        // Unity's own, unchanged.
        half3 normal = normalize(raw);
        half diff = max (0, dot (lightDir, normal));
        half3 h = normalize (lightDir - normalize(wpos-_WorldSpaceCameraPos));
        float spec = pow (max (0, dot(h,normal)), nspec.a*128.0);
        spec *= saturate(atten);
        res.xyz = _LightColor.rgb * (diff * atten);
        res.w = spec * (_RIPPL_LumW.w > 0.5 ? dot(_LightColor.rgb, _RIPPL_LumW.rgb) : Luminance (_LightColor.rgb));
    }
    else
    {
        // Specular antialiasing from the normal as stored (before the snap: its change across the pixel).
        float3 dndx = ddx(raw), dndy = ddy(raw);
        float aaKernel = min(max(0.5 * (dot(dndx, dndx) + dot(dndy, dndy)) - RIPPL_AA_FLOOR, 0.0), RIPPL_AA_MAX);

        float3 snapped = raw * step(RIPPL_SNAP, abs(raw));
        float3 n = normalize(dot(snapped, snapped) > 1e-6 ? snapped : raw);
        float3 l = normalize((float3)lightDir);
        float3 v = normalize(_WorldSpaceCameraPos - wpos);

        float nl = dot(n, l);
        float lit = saturate(atten);
        float3 own = _LightColor.rgb * (max(nl, 0.0) * atten);

        // Alpha under 0.5: trees (and info views), whose final pass never reads light.a: no highlight, less work.
        bool shines = nspec.a >= 0.5 && nl > 0.0 && lit > 0.0;
        float debugView = _RIPPL_Misc.x;

        // Roads and terrain, from the mask the previous frame left (where this point was then).
        float ground = 0.0;
        [branch] if (_RIPPL_Ground.x > 0.5 && (shines || debugView > 2.5))
        {
            float4 prev = mul(_RIPPL_PrevVP, float4(wpos, 1.0));
            ground = 1.0;
            if (prev.w > 1e-4)
            {
                // Off screen in that frame: the edge texel (Clamp), whose depth seldom matches: road or terrain.
                float2 puv = prev.xy / prev.w * 0.5 + 0.5;
                float m = tex2Dlod(_RIPPL_GroundMask, float4(puv, 0.0, 0.0)).r;
                float nv = max(dot(n, v), 0.05);
                float edgeOn = 0.7071 * _RIPPL_Ground.w * sqrt(saturate(1.0 - nv * nv)) / nv;
                float quantised = prev.w * 2.4e-7 / max(_ProjectionParams.y, 1e-3);
                if (abs(abs(m) - prev.w) <= RIPPL_SAME_ABS + prev.w * (RIPPL_SAME_REL + edgeOn + quantised))
                    ground = m > 0.0 ? 1.0 : 0.0;
            }
        }

        float alpha = lerp(_RIPPL_Spec.y, _RIPPL_Ground.y, ground);
        float gain = lerp(_RIPPL_Spec.x, _RIPPL_Ground.z, ground);
        float alphaAA = sqrt(saturate(alpha * alpha + aaKernel));

        // The light as a disc: directional lights only (the sun and the moon, both 0.53 deg wide). Point and spot
        // lights stay points (their variants are compiled without this block).
        float3 ls = l;
        float norm = 1.0;
        #if defined (DIRECTIONAL) || defined (DIRECTIONAL_COOKIE)
        float sinR = _RIPPL_Spec.z;
        if (sinR > 0.0)
        {
            float3 r = reflect(-v, n);
            float3 toRay = dot(l, r) * r - l;
            float len = length(toRay);
            ls = normalize(l + toRay * saturate(sinR / max(len, 1e-6)));
            float alphaWide = saturate(alphaAA + 0.5 * sinR);
            norm = (alphaAA * alphaAA) / max(alphaWide * alphaWide, 1e-8);
        }
        #endif

        float spec = 0.0;
        [branch] if (shines)
            spec = RIPPL_Specular(n, v, l, ls, alphaAA, norm) * lit;

        bool specOnly = debugView > 0.5 && debugView < 1.5;
        res.xyz = specOnly ? 0.0 : own;
        // What the final pass will multiply light.a by (this light, removed in the "specular only" view, plus the ambient).
        float3 total = res.xyz + RIPPL_Ambient(n);
        float divide = max(max(RIPPL_LUM(total), _RIPPL_Misc.y), RIPPL_LEAST);
        // Capped so that what is shown, (light + ambient) x k x light.a, stays far below half precision's 65504 even
        // where later lights add to the buffer (at night room for the lamps, up to 8 x the floor): unchanged below
        // the cap (only a sun glint at roughness 0.05 reaches it).
        float cap = 16384.0 / max(1.0, max(total.r, max(total.g, total.b)) + 8.0 * _RIPPL_Misc.y);
        res.w = min(gain * spec * RIPPL_LUM(_LightColor.rgb) / divide, cap);

        if (debugView > 1.5)
        {
            res.xyz = debugView > 2.5 ? ground.xxx : nspec.aaa;
            res.w = 0.0;
        }
    }

    float fade = fadeDist * unity_LightmapFade.z + unity_LightmapFade.w;
    res *= saturate(1.0-fade);

    return res;
}
ENDCG

/*Pass 1: LDR Pass - Lighting encoded into a subtractive ARGB8 buffer*/
Pass {
    ZWrite Off
    Blend DstColor Zero

CGPROGRAM
#pragma target 3.0
#pragma vertex vert_deferred
#pragma fragment frag
#pragma multi_compile_lightpass

fixed4 frag (unity_v2f_deferred i) : SV_Target
{
    half4 c = CalculateLight(i);
    // 8-bit buffer: exp2(-x) rounds to 0 above ~8 and the final pass's -log2 would make it infinite.
    c = min(c, 7.9);
    return exp2(-c);
}

ENDCG
}

/*Pass 2: HDR Pass - Lighting additively blended into floating point buffer*/
Pass {
    ZWrite Off
    Blend One One

CGPROGRAM
#pragma target 3.0
#pragma vertex vert_deferred
#pragma fragment frag
#pragma multi_compile_lightpass

fixed4 frag (unity_v2f_deferred i) : SV_Target
{
    return CalculateLight(i);
}

ENDCG
}

}
Fallback Off
}
