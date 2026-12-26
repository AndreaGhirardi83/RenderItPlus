// Contact shadows for Render It! Plus - shared core. Written from scratch for this project.
//
// Used by two shaders:
//  - ContactShadows.shader: own pass that multiplies the sun's shadow mask (LightEvent.AfterScreenspaceMask);
//  - SunShadows.shader: our sun shadow collector, which computes them inside the same pass.
// The including shader must include UnityCG.cginc and declare _CameraDepthTexture (sampler2D_float) first.
//
// Each pixel reconstructs its position from depth and steps a few metres towards the sun in view space. If a point
// on the ray ends up behind the visible surface (within a "thickness"), the pixel is in shadow.

#ifndef RIP_CONTACT_SHADOWS_CORE
#define RIP_CONTACT_SHADOWS_CORE

float4 _RIPCS_Texel;    // (1/width, 1/height, width, height)
float4 _RIPCS_Proj;     // (1/P00, 1/P11, P02, P12) of the camera projection
float4 _RIPCS_ProjFwd;  // (P00, P11, P02, P12)
float4 _RIPCS_Cam;      // x = flip Y (0/1), y = columns per row of pixels (below 1 with dynamic resolution's extra rows)
float4 _RIPCS_Light;    // xyz = direction to the sun in view space
float4 _RIPCS_Ray;      // x = length (m), y = growth per metre of distance, z = max length (px, already scaled to the height, counted in columns), w = most steps (one per pixel of the ray at most)
float4 _RIPCS_Test;     // x = thickness (m), y = thickness per metre of distance, z = bias per metre of distance, w = strength (0 = off)
float4 _RIPCS_Fade;     // x = fade start (m), y = 1 / fade length (m), z = debug view (0/1)
// Trees: the game writes a lower specular power (normals alpha) on trees (same mask as GTAO).
// x = strength on trees relative to the rest (0-1), y = threshold, z = 1 if enabled
float4 _RIPCS_Trees;
sampler2D _RIPCS_Normals;   // PrepassNormalsSpec (legacy deferred)

float RIP_RawAt(float2 uv)
{
    return SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uv, 0, 0));
}

float RIP_EyeAt(float2 uv)
{
    return LinearEyeDepth(RIP_RawAt(uv));
}

// View space (OpenGL convention: x right, y up, z negative in front of the camera).
float3 RIP_ViewFromUV(float2 uv, float e)
{
    float2 ndc = uv * 2.0 - 1.0;
    if (_RIPCS_Cam.x > 0.5) ndc.y = -ndc.y;
    return float3((ndc.x + _RIPCS_Proj.z) * _RIPCS_Proj.x * e,
                  (ndc.y + _RIPCS_Proj.w) * _RIPCS_Proj.y * e,
                  -e);
}

// Inverse of RIP_ViewFromUV.
float2 RIP_UVFromView(float3 v)
{
    float e = -v.z;
    float2 ndc = float2(v.x * _RIPCS_ProjFwd.x / e - _RIPCS_ProjFwd.z,
                        v.y * _RIPCS_ProjFwd.y / e - _RIPCS_ProjFwd.w);
    if (_RIPCS_Cam.x > 0.5) ndc.y = -ndc.y;
    return ndc * 0.5 + 0.5;
}

// Interleaved gradient noise (Jimenez 2014): fixed screen-space noise, no flicker with a still camera.
float RIP_Noise(float2 p)
{
    return frac(52.9829189 * frac(dot(p, float2(0.06711056, 0.00583715))));
}

bool RIP_IsSky(float raw)
{
    #if defined(UNITY_REVERSED_Z)
    return raw <= 1e-7;
    #else
    return raw >= 1.0 - 1e-7;
    #endif
}

// The visible surface at a pixel: position and the two screen-space tangents.
struct RIPSurface
{
    float2 uv;
    float e;          // eye depth (m)
    float3 p0;        // view-space position
    float3 dpx, dpy;  // view-space step to the next pixel on x and y, on this surface
    float slope;      // metres of depth per pixel on this surface (error of the point-sampled depth)
    bool unreliable;  // both sides belong to other surfaces (a feature one pixel wide)
    bool sky;
};

// Slope and tangents from the neighbours instead of ddx/ddy of the 2x2 quad, which mixed two surfaces where they
// meet (curb and road, wall and pavement). On each axis the side that continues this pixel's plane is used: two taps
// per side, and the side whose raw depth (linear on screen for a plane) is extrapolated with the smaller error.
// A side that leaves the screen is never chosen.
RIPSurface RIP_Surface(float2 uv)
{
    RIPSurface s;
    s.uv = uv;
    float raw = RIP_RawAt(uv);
    s.sky = RIP_IsSky(raw);
    s.e = LinearEyeDepth(raw);
    s.p0 = RIP_ViewFromUV(uv, s.e);
    s.dpx = float3(0, 0, 0);
    s.dpy = float3(0, 0, 0);
    s.slope = 0.0;
    s.unreliable = true;
    if (s.sky) return s;

    float2 tx = float2(_RIPCS_Texel.x, 0.0), ty = float2(0.0, _RIPCS_Texel.y);
    float rL1 = RIP_RawAt(uv - tx), rL2 = RIP_RawAt(uv - 2.0 * tx), rR1 = RIP_RawAt(uv + tx), rR2 = RIP_RawAt(uv + 2.0 * tx);
    float rD1 = RIP_RawAt(uv - ty), rD2 = RIP_RawAt(uv - 2.0 * ty), rU1 = RIP_RawAt(uv + ty), rU2 = RIP_RawAt(uv + 2.0 * ty);
    bool useR = abs(2.0 * rR1 - rR2 - raw) < abs(2.0 * rL1 - rL2 - raw);
    bool useU = abs(2.0 * rU1 - rU2 - raw) < abs(2.0 * rD1 - rD2 - raw);
    if (uv.x - 2.0 * tx.x < 0.0) useR = true;  else if (uv.x + 2.0 * tx.x > 1.0) useR = false;
    if (uv.y - 2.0 * ty.y < 0.0) useU = true;  else if (uv.y + 2.0 * ty.y > 1.0) useU = false;
    float eX = LinearEyeDepth(useR ? rR1 : rL1), eY = LinearEyeDepth(useU ? rU1 : rD1);
    s.dpx = useR ? RIP_ViewFromUV(uv + tx, eX) - s.p0 : s.p0 - RIP_ViewFromUV(uv - tx, eX);
    s.dpy = useU ? RIP_ViewFromUV(uv + ty, eY) - s.p0 : s.p0 - RIP_ViewFromUV(uv - ty, eY);
    s.slope = max(abs(eX - s.e), abs(eY - s.e));
    s.unreliable = s.slope > 0.03 * s.e;
    if (s.unreliable) s.slope = 0.03 * s.e;
    return s;
}

// How much of its shadow an occluder loses for being one or two pixels wide: 1 pixel = all, 2 = half. e = eye depth at uv.
// One depth sample cannot tell the real width of such a feature (far railings, wires): its shadow would be as wide
// as the whole pixel and would come and go as the camera moves.
float RIP_ThinFeature(float2 uv, float e)
{
    float2 tx = float2(_RIPCS_Texel.x, 0.0), ty = float2(0.0, _RIPCS_Texel.y);
    // One side and the other, on x and y: xy = 1 pixel away, zw = 2
    float4 a = float4(RIP_EyeAt(uv - tx), RIP_EyeAt(uv - ty), RIP_EyeAt(uv - 2.0 * tx), RIP_EyeAt(uv - 2.0 * ty));
    float4 b = float4(RIP_EyeAt(uv + tx), RIP_EyeAt(uv + ty), RIP_EyeAt(uv + 2.0 * tx), RIP_EyeAt(uv + 2.0 * ty));
    // Edge of a wide object: a side that continues this pixel's plane, not a gap
    float2 gap = min(abs(2.0 * a.xy - a.zw - e), abs(2.0 * b.xy - b.zw - e));
    float2 one = min(gap, min(a.xy, b.xy) - e);
    float2 two = min(gap, max(min(a.xy, max(b.xy, b.zw)), min(a.zw, b.xy)) - e);
    float2 behind = float2(max(one.x, one.y), max(two.x, two.y));
    // At least two pixel footprints (the larger side of the pixel): a face one or two pixels tall (step, kerb) never continues its plane exactly
    float need = max(0.01 + e * _RIPCS_Test.z, 4.0 * e * max(_RIPCS_Proj.x * _RIPCS_Texel.x, _RIPCS_Proj.y * _RIPCS_Texel.y));
    return dot(saturate(2.0 * behind / need - 1.0), 0.5);
}

// 1 = lit, 0 = in contact shadow. pos = pixel position (for the noise).
float RIP_ContactLit(float4 pos, RIPSurface s)
{
    if (s.sky || _RIPCS_Test.w <= 0.0) return 1.0;
    float e = s.e;
    float3 p0 = s.p0;
    float2 uv = s.uv;

    float fade = 1.0 - saturate((e - _RIPCS_Fade.x) * _RIPCS_Fade.y);
    if (_RIPCS_Trees.z > 0.5)
    {
        float a = tex2Dlod(_RIPCS_Normals, float4(uv, 0, 0)).a;
        float tree = 1.0 - smoothstep(_RIPCS_Trees.y - 0.03, _RIPCS_Trees.y + 0.03, a);
        fade *= lerp(1.0, _RIPCS_Trees.x, tree);
    }
    if (fade <= 0.0) return 1.0;

    float3 dir = _RIPCS_Light.xyz;

    // Surface facing away from the sun: already dark through N.L, no need to search.
    float3 n = cross(s.dpy, s.dpx);
    float nl = (!s.unreliable && dot(n, n) > 1e-12) ? dot(normalize(n) * (dot(n, p0) > 0.0 ? -1.0 : 1.0), dir) : 1.0;
    if (nl < -0.1) return 1.0;

    // Length in metres growing with distance, then capped in pixels.
    float len = _RIPCS_Ray.x + e * _RIPCS_Ray.y;
    float3 p1 = p0 + dir * len;
    // Ray reaching the camera plane: cut it 5 cm in front of it (p1.z > p0.z here).
    if (p1.z > -0.05) { len *= saturate((-p0.z - 0.05) / max(p1.z - p0.z, 1e-4)); p1 = p0 + dir * len; }
    float2 uv1 = RIP_UVFromView(p1);
    float2 span = (uv1 - uv) * _RIPCS_Texel.zw;
    float pix = length(span);
    if (pix < 1.5) return 1.0;   // ray about one pixel long: nothing to find
    float cut = _RIPCS_Ray.z / length(float2(span.x, span.y * _RIPCS_Cam.y));
    if (cut < 1.0) { p1 = p0 + dir * (len * cut); pix = min(pix * cut, _RIPCS_Ray.z / _RIPCS_Cam.y); }

    // At most one step per pixel crossed by the ray: more steps would read the same depth texels again. Far
    // shadows (short rays on screen) can come out a touch lighter.
    float steps = min(_RIPCS_Ray.w, ceil(pix));
    float jitter = RIP_Noise(pos.xy);
    float thick = _RIPCS_Test.x + e * _RIPCS_Test.y + s.slope * 2.0;
    float bias = 0.01 + e * _RIPCS_Test.z + s.slope * 1.5;
    float t0 = 1.0 / pix;   // start one pixel out: the origin pixel cannot shadow itself

    float occl = 0.0;
    [loop]
    for (float i = 0.0; i < steps; i += 1.0)
    {
        float t = t0 + (1.0 - t0) * (i + jitter) / steps;
        float3 p = lerp(p0, p1, t);
        float2 suv = RIP_UVFromView(p);
        if (any(suv < 0.0) || any(suv > 1.0)) break;
        float sceneE = RIP_EyeAt(suv);
        float d = -p.z - sceneE;            // > 0: the ray point is behind the visible surface
        if (d > bias && d < thick)
        {
            // Occluders towards the end of the ray give a lighter shadow: soft edge.
            float o = saturate((1.0 - t) * 2.0);
            if (o > occl) occl = max(occl, o * (1.0 - RIP_ThinFeature(suv, sceneE)));
            if (occl >= 1.0) break;
        }
    }
    return 1.0 - occl * _RIPCS_Test.w * fade;
}

#endif
