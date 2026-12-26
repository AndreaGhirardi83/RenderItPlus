// The sun's sheen on dry asphalt roads, for Render It! Plus (Extras/GroundSheen.cs).
//
// Why: in the game's final pass the sun's highlight is multiplied by the specular map, which is black on nearly every
// road: dry asphalt has no reflection of the sun at all. The idea of adding it onto the finished picture, on the pixels the
// game marks as ground in the stencil, is Light and Shade's (MIT, (c) 2026 ant8163: LICENSE-LightAndShade.txt; its
// Materials.shader, pass 1). The code is ours; the roughness comes from measured roads:
//
// R = pi D V F of a dielectric (GGX, height-correlated Smith, Schlick from F0 = 0.04) is the reflectance of the matt
// surface that would look as bright under the same sun. Fitted, together with a matt part, to the standard table of dry
// asphalt for street lighting (r-table of class C2, seen from 1 degree; its 200 values with the light 90 to 22 degrees high):
// matt part 0.09, roughness 0.81, at full strength (left free: 0.73 at 0.64), 14% rms. The mean of 46 Finnish roads
// (S1 = 0.80) gives 0.78 to 0.80. So: roughness 0.8, strength 1. Seen from above the fit is an extrapolation: there what is added
// here sends on 0.4 to 1.3% of the light (sun 60 to 30 degrees high), measured asphalt 0.1 to 1.1% (Meister, Hamburg).
//  - FLOOR is taken off: what the lobe gives off the mirror direction (0.014-0.028), already in the colour of the
//    textures. Without it the ground turns lighter from every side, not only towards the sun
//    (with a low sun some is left from the side too, as on real roads);
//  - "softer with a low sun", k: R / (1 + k R). 0 = as measured. It never passes 1 / k.
//
// That is the mean of a road. The same everywhere, it is a pale veil that hides what is drawn on the road. So R is
// multiplied by two factors that are 1 on average:
//  - worn asphalt, from two pictures that anyone can paint again (GroundSheenPictures.cs): a tile of asphalt laid over the
//    world, and a lane with its wheel tracks, laid along each lane of each road (GroundSheenNets.cs);
//  - the picture's own detail: the colour of the road here over its mean within about 2 m. Cracks, repairs, stains, decals
//    and the grain of the theme's texture keep their contrast under the sheen instead of fading (less so what is thinner
//    than two pixels: the colour is kept at half size). This is an assumption
//    (dark = a hollow, or a rougher spot), not a measure: a colour does not tell a crack from oil.
// Only asphalt gets it: a box along each road says where that is.
//
// Pass 0: copy of the sun's screen-space shadow mask (LightEvent.AfterScreenspaceMask).
// Pass 1: the sheen, added to the picture where the game's terrain and network shaders have set stencil bit 1.
// Pass 2: the asphalt: boxes along the roads, written where the picture's point is inside. Half the first factor.
// Pass 3: the mark of the depth, into the alpha of the normals' copy.
// Pass 4: the colour of the asphalt, half size: the picture without the light on it.
// Pass 5: the asphalt laid by hand (GroundSheenSlabs.cs): its own faces, written where the picture's point is on them.
Shader "Hidden/RenderItPlus/GroundSheen" {
Properties {
    // Without this line a CommandBuffer.Blit does not give pass 4 its picture (seen in Unity 5.6.7)
    _MainTex ("", 2D) = "white" {}
}
CGINCLUDE
#include "UnityCG.cginc"

sampler2D_float _CameraDepthTexture;
sampler2D _RIPGS_Normals;    // copy of the game's normals buffer, which may be gone by the time the sheen is drawn;
                             // in the alpha the mark of the depth, times the game's own (1, or under 0.5 on trees)
sampler2D _RIPGS_MaskSrc;    // the game's mask, bound while it is the active target
sampler2D _RIPGS_Mask;       // our copy; white until the sun's shadows of this frame are drawn
sampler2D _MainTex;          // the picture before the sheen (pass 4)
sampler2D _RIPGS_Colour;     // pass 4: r = colour x weight, g = weight, b = colour x a, a = 1 on asphalt
sampler2D _RIPGS_Nets;       // half the wear of the asphalt; 0 = not asphalt
sampler2D _RIPGS_Roads;      // two rows for each kind of road, across it. Lower half: r = half the wear without the lanes' own,
                             // g = asphalt, b = between its two kerbs, medians included. Upper half: rg = where the middle
                             // of the nearest lane of cars is, b = the lane's number, a = its direction (1, 0.5), 0 = none
sampler2D _RIPGS_Asphalt;    // a = half the wear of plain asphalt, ASPHALT_TILE metres
sampler2D _RIPGS_Lane;       // a = half the wear of a lane, LANE_WIDE metres across, ASPHALT_TILE along
float _RIPGS_City;           // 1 while the city camera renders (the buffer on the sun runs for every camera)
float4 _RIPGS_Texel;         // xy = 1 / size of the camera, zw = 1 / size of our copies
float4 _RIPGS_Proj;          // 1 / P00, 1 / P11, P02, P12
float4x4 _RIPGS_CamToWorld;
float4x4 _RIPGS_WorldToClip;
float4 _RIPGS_CamPos;        // xyz
float4 _RIPGS_ToSun;         // xyz = direction to the sun, w = the light a full shadow still lets through
float4 _RIPGS_Sun;           // rgb = the sun as the lighting pass gets it (a white matt surface facing it), w = 1 debug view
float4 _RIPGS_Ambient;       // rgb = the ambient light on a surface facing up
float _RIPGS_Vary;           // strength of the wear and of the patches
float4 _RIPGS_Sheen;         // x = strength, y = GGX alpha, z = softening, w = the picture's own detail (0 = none, 1 = all)

#define F0 0.04
#define FLOOR 0.02
#define ASPHALT_TILE 32.0     // m
#define LANE_WIDE 3.0         // m
#define LANE_EDGE 0.88        // the wear beside a lane, over its mean (LaneEdge in GroundSheenNets.cs)
#define ACROSS 256.0          // points of _RIPGS_Roads across a road
#define KERB 0.8              // m, the width of the strip along a kerb
#define ON_FACE 0.15          // m, how far a point may be from a face of the asphalt laid by hand: paint and thin layers on it
#define BLEND 8.0             // m, in the middle of a segment, from the lane's picture of one node to the other's
#define FADE 3.0              // m, over which the tracks fade before a crossing
// White paint: no part in the mean colour of the asphalt around it
#define PAINT_FROM 0.35
#define PAINT_FULL 0.45
#define BRIGHTEST 1.3         // the most the detail raises the sheen, on paint and light repairs
// The normals buffer's 8-bit step, decoded, and a margin: 0.5 has no 8-bit code, an axis of exactly 0 comes back as this
#define SNAP 0.0045

struct appdata { float4 vertex : POSITION; };
struct v2f { float4 pos : SV_POSITION; };

// A quad with corners at -1..1 (ContactShadows.BuildQuad): the whole target.
v2f vert (appdata v)
{
    v2f o;
    o.pos = float4(v.vertex.xy, 0.5, 1.0);
    return o;
}

v2f vertMask (appdata v)
{
    v2f o;
    o.pos = _RIPGS_City > 0.5 ? float4(v.vertex.xy, 0.5, 1.0) : float4(0.0, 0.0, 0.0, 0.0);
    return o;
}

float4 fragMask (v2f i) : SV_Target
{
    return tex2Dlod(_RIPGS_MaskSrc, float4(i.pos.xy * _RIPGS_Texel.zw, 0.0, 0.0)).r;
}

// The point of the world seen at uv.
float3 World (float2 uv)
{
    float depth = LinearEyeDepth(tex2Dlod(_CameraDepthTexture, float4(uv, 0.0, 0.0)).r);
    float3 view = float3((uv * 2.0 - 1.0 + _RIPGS_Proj.zw) * _RIPGS_Proj.xy, -1.0) * depth;
    return mul(_RIPGS_CamToWorld, float4(view, 1.0)).xyz;
}

// Later another mod may put the water's surface into the depth texture (Real Glass & Water). To notice it without a second
// copy of the depth, a mark of it is kept in 8 bits: it turns once for every 31% of distance, and is read back to 0.4%.
float DepthMark (float2 uv)
{
    return frac(log2(LinearEyeDepth(tex2Dlod(_CameraDepthTexture, float4(uv, 0.0, 0.0)).r)) * 2.6);
}

float4 fragDepth (v2f i) : SV_Target
{
    return lerp(0.55, 1.0, DepthMark(i.pos.xy * _RIPGS_Texel.zw));   // (our copies' size: a savegame's picture has another)
}

struct netdata { float4 vertex : POSITION; float4 from : TEXCOORD0; float4 to : TEXCOORD1; float4 road : TEXCOORD2; float4 cuts : TEXCOORD3; float4 run : TANGENT; };
struct v2fnet
{
    float4 pos : SV_POSITION;
    nointerpolation float4 from : TEXCOORD0;   // one end of the piece, w = half width of the asphalt
    nointerpolation float4 to : TEXCOORD1;     // the other end, w = half height
    nointerpolation float4 road : TEXCOORD2;   // x = the road's row, y = 1 or -1: which side its left is, z = m from the
                                               // crossing before it to "from", w = m from "from" to the crossing after it
    nointerpolation float4 cuts : TEXCOORD3;   // the directions, on the plan, that the cuts at the two ends face
    nointerpolation float4 run : TEXCOORD4;    // x = m from the first node to "from", y = m between the two nodes, zw = where in
                                               // the lane's picture the roads at the first and at the second node begin
};

v2fnet vertNet (netdata v)
{
    v2fnet o;
    o.pos = mul(_RIPGS_WorldToClip, float4(v.vertex.xyz, 1.0));
    o.pos.z = 0.5 * o.pos.w;   // no cut at the near and far planes: the depth is not tested
    o.from = v.from;
    o.to = v.to;
    o.road = v.road;
    o.cuts = v.cuts;
    o.run = v.run;
    return o;
}

float Hash (float2 cell)
{
    float3 q = frac(cell.xyx * 0.1031);
    q += dot(q, q.yzx + 33.33);
    return frac((q.x + q.y) * q.z);
}

// The asphalt at a point of the world, 1 = as shiny as the mean road. The tile is moved by another amount in each of the areas
// that a slow noise cuts out, about 15 m wide, and one melts into the next (Inigo Quilez, "texture repetition"): else a
// straight road would show the same stains every 32 m.
// dx, dy: how far apart, on the plan, the points of two neighbouring pixels are.
float Asphalt (float3 p, float2 dx, float2 dy)
{
    float2 at = p.xz / ASPHALT_TILE;
    dx /= ASPHALT_TILE;
    dy /= ASPHALT_TILE;
    float2 slow = p.xz / 40.0, cell = floor(slow), f = slow - cell;
    f = f * f * (3.0 - 2.0 * f);
    float area = 4.0 * lerp(lerp(Hash(cell), Hash(cell + float2(1.0, 0.0)), f.x),
                            lerp(Hash(cell + float2(0.0, 1.0)), Hash(cell + float2(1.0, 1.0)), f.x), f.y);
    float first = floor(area), t = smoothstep(0.35, 0.65, area - first);
    float2 move = float2(0.37, 0.61);
    return lerp(tex2Dgrad(_RIPGS_Asphalt, at + move * first, dx, dy).a, tex2Dgrad(_RIPGS_Asphalt, at + move * (first + 1.0), dx, dy).a, t) * 2.0;
}

// The two factors of the wear, by the strength of the option, as pass 2 keeps them.
float Stored (float wear)
{
    return clamp(1.0 + (wear - 1.0) * _RIPGS_Vary, 0.02, 2.0) * 0.5;
}

float4 fragNet (v2fnet i) : SV_Target
{
    float3 p = World(i.pos.xy * _RIPGS_Texel.xy);
    float2 along = i.to.xz - i.from.xz, at = p.xz - i.from.xz;
    float len = sqrt(max(dot(along, along), 1e-4)), wide = i.from.w;
    float t = saturate(dot(at, along) / (len * len));
    float across = (along.x * at.y - along.y * at.x) / len;
    // m from the first node: between the piece's two cuts, so that the next piece goes on from the same number
    float2 way = along / len;
    float past = dot(at, i.cuts.xy) / max(dot(way, i.cuts.xy), 0.05), left = dot(i.to.xz - p.xz, i.cuts.zw) / max(dot(way, i.cuts.zw), 0.05);
    float far = i.run.x + len * past / max(past + left, 1e-3);
    float2 dx = float2(ddx(across), ddx(far)), dy = float2(ddy(across), ddy(far)), planX = ddx(p.xz), planY = ddy(p.xz);
    float finer = abs(dx.x) + abs(dy.x);

    // Outside of the box: nothing (the most of 0 and what is there), before the work on the pictures
    float inside = min(min(dot(at, i.cuts.xy), dot(i.to.xz - p.xz, i.cuts.zw)),
                       min(wide - abs(across), i.to.w - abs(p.y - lerp(i.from.y, i.to.y, t))));
    [branch] if (inside < 0.0) return 0.0;

    dx /= float2(LANE_WIDE, ASPHALT_TILE);
    dy /= float2(LANE_WIDE, ASPHALT_TILE);
    float clear = min(i.road.z + t * len, i.road.w - t * len);
    float right = across * i.road.y, x = right / wide * 0.5 + 0.5;
    float3 row = tex2Dlod(_RIPGS_Roads, float4(x, i.road.x, 0.0, 0.0)).rgb;
    // In a crossing nobody drives in lanes: plain asphalt from kerb to kerb
    float asphalt = clear > 0.0 ? row.g : row.b * saturate((wide - abs(across)) / 0.3);
    // By the kerb (what is finer than a pixel fades out), then the lane
    float wear = lerp(1.0, row.r * 2.0, saturate(1.5 - finer / KERB));
    float4 lane = tex2Dlod(_RIPGS_Roads, float4((floor(saturate(x) * (ACROSS - 0.01)) + 0.5) / ACROSS, i.road.x + 0.5, 0.0, 0.0));
    [branch] if (lane.a > 0.25 && clear > 0.0)
    {
        float beside = right - (dot(lane.rg, float2(65280.0, 255.0) / 65535.0) * 2.0 - 1.0) * wide;   // m to the right of the lane's middle
        float turn = lane.a > 0.75 ? 1.0 : -1.0;
        dx.x *= i.road.y * turn;
        dy.x *= i.road.y * turn;
        // The picture begins anew at each node, on both sides of it alike: no seam between a segment and the next
        float back = i.run.y - far, second = saturate(0.5 + 0.5 * (far - back) / max(min(BLEND, i.run.y), 0.1));
        float u = clamp(beside * turn / LANE_WIDE, -0.5, 0.5) + 0.5;
        float2 v = float2(far, back) / ASPHALT_TILE + i.run.zw + lane.b * 7.0;
        float worn = lerp(tex2Dgrad(_RIPGS_Lane, float2(u, v.x), dx, dy).a, tex2Dgrad(_RIPGS_Lane, float2(u, v.y), dx * float2(1.0, -1.0), dy * float2(1.0, -1.0)).a, second) * 2.0;
        wear *= lerp(LANE_EDGE, worn, saturate((0.5 * LANE_WIDE - abs(beside)) / 0.15));
    }
    wear = lerp(1.0, wear, saturate(clear / FADE));
    return asphalt * Stored(wear * Asphalt(p, planX, planY));
}

struct slabdata { float4 vertex : POSITION; float4 from : TANGENT; };   // from: xyz = the object, w = m from which it is not drawn, 0 = always drawn
struct v2fslab { float4 pos : SV_POSITION; float3 world : TEXCOORD0; };

v2fslab vertSlab (slabdata v)
{
    v2fslab o;
    o.world = v.vertex.xyz;
    o.pos = mul(_RIPGS_WorldToClip, float4(v.vertex.xyz, 1.0));
    o.pos.z = 0.5 * o.pos.w;   // as in vertNet
    if (v.from.w > 0.0 && distance(v.from.xyz, _RIPGS_CamPos.xyz) > v.from.w) o.pos = float4(0.0, 0.0, 0.0, 0.0);
    return o;
}

float4 fragSlab (v2fslab i) : SV_Target
{
    float3 p = World(i.pos.xy * _RIPGS_Texel.xy);
    float2 planX = ddx(p.xz), planY = ddy(p.xz);
    float3 n = cross(ddx(i.world), ddy(i.world));
    float off = abs(dot(p - i.world, n)) / max(length(n), 1e-12);
    [branch] if (off > ON_FACE + 0.0003 * distance(p, _RIPGS_CamPos.xyz)) return 0.0;
    return Stored(Asphalt(p, planX, planY));
}

struct v2fcol { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };

v2fcol vertColour (appdata v)
{
    v2fcol o;
    o.pos = _RIPGS_Sheen.w > 0.0 ? UnityObjectToClipPos(v.vertex) : float4(0.0, 0.0, 0.0, 0.0);
    // Across the whole target, not two pixels for each: half of an odd height is rounded, and the picture is read back whole
    o.uv = float2(o.pos.x, -o.pos.y) * 0.5 + 0.5;
    return o;
}

// The sunlight that arrives at uv, 0..1.
float Lit (float2 uv)
{
    float dark = _RIPGS_ToSun.w;
    return saturate((tex2Dlod(_RIPGS_Mask, float4(uv, 0.0, 0.0)).r - dark) / (1.0 - dark));
}

float3 Normal (float4 stored)
{
    float3 raw = stored.rgb * 2.0 - 1.0;
    float3 snapped = raw * step(SNAP, abs(raw));
    return normalize(dot(snapped, snapped) > 1e-6 ? snapped : raw);
}

float4 fragColour (v2fcol i) : SV_Target
{
    // The picture is the mean of four pixels; the rest is read at one of them, not on the corner between them
    float2 uv = i.uv, one = uv - 0.5 * _RIPGS_Texel.xy;
    float4 stored = tex2Dlod(_RIPGS_Normals, float4(one, 0.0, 0.0));
    float lit = Lit(one);
    float asphalt = stored.a > 0.5 && tex2Dlod(_RIPGS_Nets, float4(one, 0.0, 0.0)).r > 0.0 ? 1.0 : 0.0;   // (under 0.5: a tree)
    float3 light = _RIPGS_Sun.rgb * (max(dot(Normal(stored), _RIPGS_ToSun.xyz), 0.0) * lit) + _RIPGS_Ambient.rgb;
    float3 c = tex2Dlod(_MainTex, float4(uv, 0.0, 0.0)).rgb / max(light, 1e-4);
    float colour = min(dot(c, float3(0.2126, 0.7152, 0.0722)), 4.0);
    float weight = asphalt * lit * saturate((PAINT_FULL - colour) / (PAINT_FULL - PAINT_FROM));
    return float4(colour * weight, weight, colour * asphalt, asphalt);
}

// The colour of the road at uv over its mean around p, on the ground. 1 where there is not enough asphalt to tell.
// The points around are turned by another angle in each pixel (Jimenez' interleaved gradient noise): left as they are, a crack or
// a line of paint would come back as faint copies of itself beside it.
float Detail (float2 pixel, float2 uv, float3 p, float3 n)
{
    static const float2 around[8] =
    {
        float2(0.9, 0.0), float2(-0.9, 0.0), float2(0.0, 0.9), float2(0.0, -0.9),
        float2(1.5, 1.4), float2(-1.4, 1.5), float2(-1.5, -1.4), float2(1.4, -1.5)
    };
    float4 here = tex2Dlod(_RIPGS_Colour, float4(uv, 0.0, 0.0));
    float2 sum = here.rg, turn;
    sincos(6.2832 * frac(52.9829189 * frac(dot(pixel, float2(0.06711056, 0.00583715)))), turn.y, turn.x);
    [unroll] for (int k = 0; k < 8; k++)
    {
        float2 d = float2(around[k].x * turn.x - around[k].y * turn.y, around[k].x * turn.y + around[k].y * turn.x);
        float4 c = mul(_RIPGS_WorldToClip, float4(p.x + d.x, p.y - dot(n.xz, d) / max(n.y, 0.3), p.z + d.y, 1.0));
        float2 to = float2(c.x, -c.y) / max(c.w, 0.01) * 0.5 + 0.5;
        float2 inside = step(abs(to - 0.5), 0.5);
        sum += tex2Dlod(_RIPGS_Colour, float4(to, 0.0, 0.0)).rg * (inside.x * inside.y);
    }
    float ratio = here.b / max(here.a, 0.01) * sum.g / max(sum.r, 1e-5);
    return lerp(1.0, min(ratio, BRIGHTEST), saturate(sum.g * 0.5 - 0.5) * saturate(here.a * 8.0));
}

// pi D V F: the reflectance of the matt surface as bright as this highlight.
float Highlight (float3 n, float3 v, float3 l, float nl, float alpha)
{
    float nv = max(dot(n, v), 1e-4);
    float3 h = normalize(l + v);
    float nh = saturate(dot(n, h));
    float a2 = alpha * alpha;
    float d = nh * nh * (a2 - 1.0) + 1.0;
    float gv = nl * sqrt(nv * nv * (1.0 - a2) + a2);
    float gl = nv * sqrt(nl * nl * (1.0 - a2) + a2);
    float m = 1.0 - saturate(dot(l, h));
    float m2 = m * m;
    float fresnel = F0 + (1.0 - F0) * (m2 * m2 * m);
    return a2 / (d * d) * (0.5 / max(gv + gl, 1e-6)) * fresnel;
}

float4 fragSheen (v2f i) : SV_Target
{
    float2 uv = i.pos.xy * _RIPGS_Texel.xy;
    float4 stored = tex2Dlod(_RIPGS_Normals, float4(uv, 0.0, 0.0));
    // Alpha under 0.5: a tree, whose shader leaves the ground's stencil mark as it finds it
    clip(stored.a - 0.5);
    // Depth changed since the lighting: water has been drawn over this ground (Real Glass & Water)
    float moved = abs((stored.a - 0.55) / 0.45 - DepthMark(uv));
    clip(0.015 - min(moved, 1.0 - moved));
    float asphalt = tex2Dlod(_RIPGS_Nets, float4(uv, 0.0, 0.0)).r * 2.0;
    float3 n = Normal(stored);
    float3 l = _RIPGS_ToSun.xyz;
    float nl = dot(n, l);
    float lit = Lit(uv);
    bool debug = _RIPGS_Sun.w > 0.5;

    float3 result = debug ? float3(0.0, 0.1, 0.0) : 0.0;
    [branch] if (asphalt > 0.0 && (debug || nl * lit > 0.0 && nl > 0.0))
    {
        float3 p = World(uv);
        float3 v = normalize(_RIPGS_CamPos.xyz - p);
        float r = max(Highlight(n, v, l, max(nl, 1e-4), _RIPGS_Sheen.y) - FLOOR, 0.0) * _RIPGS_Sheen.x;
        [branch] if (_RIPGS_Sheen.w > 0.0 && (r > 0.0 || debug))
            asphalt *= max(1.0 + (Detail(i.pos.xy, uv, p, n) - 1.0) * _RIPGS_Sheen.w, 0.0);
        r *= asphalt;
        r /= 1.0 + _RIPGS_Sheen.z * r;
        result = debug ? asphalt * 0.4 : _RIPGS_Sun.rgb * (r * nl * lit);
    }
    return float4(result, 0.0);
}
ENDCG

SubShader {
    ZTest Always ZWrite Off Cull Off

    // Pass 0: the shadow mask.
    Pass {
CGPROGRAM
#pragma target 3.0
#pragma vertex vertMask
#pragma fragment fragMask
#pragma exclude_renderers d3d9 d3d11_9x gles
ENDCG
    }

    // Pass 1: the sheen, on the game's stencil bit.
    Pass {
        Stencil { Ref 1 ReadMask 1 Comp Equal }
        Blend One One
        ColorMask RGB
CGPROGRAM
#pragma target 3.0
#pragma vertex vert
#pragma fragment fragSheen
#pragma exclude_renderers d3d9 d3d11_9x gles
ENDCG
    }

    // Pass 2: the asphalt, on the game's stencil bit. Only the far side of each box is drawn, so a camera inside one sees it too.
    Pass {
        Stencil { Ref 1 ReadMask 1 Comp Equal }
        Cull Front
        BlendOp Max
        Blend One One
CGPROGRAM
#pragma target 3.0
#pragma vertex vertNet
#pragma fragment fragNet
#pragma exclude_renderers d3d9 d3d11_9x gles
ENDCG
    }

    // Pass 3: the mark of the depth.
    Pass {
        Blend Zero One, DstAlpha Zero
        ColorMask A
CGPROGRAM
#pragma target 3.0
#pragma vertex vert
#pragma fragment fragDepth
#pragma exclude_renderers d3d9 d3d11_9x gles
ENDCG
    }

    // Pass 4: the colour of the asphalt.
    Pass {
CGPROGRAM
#pragma target 3.0
#pragma vertex vertColour
#pragma fragment fragColour
#pragma exclude_renderers d3d9 d3d11_9x gles
ENDCG
    }

    // Pass 5: the asphalt laid by hand, on the game's stencil bit.
    Pass {
        Stencil { Ref 1 ReadMask 1 Comp Equal }
        BlendOp Max
        Blend One One
CGPROGRAM
#pragma target 3.0
#pragma vertex vertSlab
#pragma fragment fragSlab
#pragma exclude_renderers d3d9 d3d11_9x gles
ENDCG
    }
}
Fallback Off
}
