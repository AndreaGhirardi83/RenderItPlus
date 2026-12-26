// Ambient occlusion GTAO for Cities: Skylines 1 (Unity 5.6, built-in renderer)
//
// Algorithm: Ground Truth Ambient Occlusion, from Jimenez, Wu, Pesce, Jarabo,
// "Practical Real-Time Strategies for Accurate Indirect Occlusion" (Activision, SIGGRAPH 2016).
// Written from scratch from the paper.
//
// Pass 0 - GTAO: for each pixel (full or half resolution) reconstructs position and normal from
//          depth alone (no DepthNormals texture), searches the horizon on N "slices" around the pixel
//          and integrates the cosine-weighted visibility in closed form. Output: r = wide visibility 0..1,
//          g = linear depth (m) for the following passes, b = fine-layer visibility 0..1. With Render It! Plus's
//          bounce light on, the wide layer only where the bounce is not fully applied (see _GTAO_Detail2.w) and on
//          the trees it leaves to this AO (_GTAO_TreeWide).
// Pass 1/2 - Separable bilateral blur (horizontal, vertical): a 4x4 average that smooths the noise
//          of the directions and steps, without crossing depth edges. With temporal accumulation and a still
//          camera, only as much as each pixel lacks accumulated frames.
// Pass 3 - "Multiply" composite (fallback without HDR): multiplies the scene colour after opaque objects.
// Pass 4 - Debug: AO only in greyscale.  Pass 5 - Debug: reconstructed normals.
// Pass 6 - Linear depth at 1/2 (before pass 0).  Pass 7 - Debug: tree mask.  Pass 8 - Temporal accumulation.
// Pass 9 - Object width + depth at 1/4 (thin objects, far samples).  Pass 10 - Debug: thin objects.
// Pass 11 - Coarser depth levels (1/8, 1/16, 1/32).
// Pass 12 - "Ambient light only" in legacy deferred (default): subtracts (1 - AO) x ambient from the light buffer, or,
//           with "Normal-map relief in the ambient light", _GTAO_FlatAmbient - AO x ambient (trees: of both faces)
//           (with Render It! Plus's bounce light, AO x (share x lerp(ambient, SkyLight, sky) + bounce) stays instead).
// The pass indices are mirrored by the Pass* constants in GTAOBehaviour.cs: change both together.
// All passes use a quad already in clip space (vertices -1..1): the vertex shader ignores the matrices.
// Pixel coordinates are those of SV_Position (centres at x+0.5). View-space positions are all
// reconstructed with the same mapping, so a vertical flip would not change the AO itself (normals are oriented
// towards the camera anyway). The reprojection of the accumulation (pass 8, Unity's camera matrices) and the
// thin-object "up" (_GTAO_UpView) do rely on Unity's convention: uv v = 0 at the bottom, ndc.y = -1.

Shader "Hidden/GTAO_CS1"
{
    Properties
    {
        // Checked by GTAO.dll (GTAOBehaviour.ShaderVersion): raise both together when the C# <-> shader contract
        // changes without changing the pass count
        _GTAO_Version ("Shader version", Float) = 15
    }
    CGINCLUDE
    #include "UnityCG.cginc"

    sampler2D_float _CameraDepthTexture;
    sampler2D_float _GTAO_AO;      // temporary RT (r = wide AO, g = linear depth, b = fine AO)
    sampler2D_float _GTAO_Tmp;     // temporary RT for the blur
    // Linear depth (m) reduced to 1/2 (the 1/4 level is _GTAO_Width.g): distant samples read these smaller textures,
    // so the GPU cache copes even with large radii (idea from the depth levels of SAO, McGuire 2012).
    sampler2D_float _GTAO_Depth1;
    float4 _GTAO_DepthSize; // (1/w1, 1/h1, 1/w2, 1/h2)
    // Coarser levels for far samples: 1/8, 1/16, 1/32 (rg = object width, depth; texel k = full pixel k*2^L+0.5).
    // Level 2 (1/4) is _GTAO_Width. A sample reads the coarsest level whose texel is no larger than 1/12 of its
    // distance and than the gap to the next step: far reads hit small textures that stay in the GPU cache.
    // Ray-traced tests: error +0.08 points, AO difference 0.005 rms against the 1/4 level alone.
    sampler2D_float _GTAO_Width;   // 1/4 resolution (RGFloat): r = horizontal width (m) of the visible object, g = its eye depth
    sampler2D_float _GTAO_Mip3;
    sampler2D_float _GTAO_Mip4;
    sampler2D_float _GTAO_Mip5;
    float4 _GTAO_MipSize;   // (1/w3, 1/h3, 1/w4, 1/h4)
    float4 _GTAO_MipSize5;  // (1/w5, 1/h5, 0, 0)
    sampler2D_float _GTAO_MipSrc;   // pass 11: previous level
    float4 _GTAO_MipSrcSize;        // (1/w, 1/h) of the previous level
    float4 _GTAO_Lod;       // x = distance (px) beyond which the 1/2 depth is read, y = beyond which the 1/4 depth,
                            // z = render columns per screen column (> 1 with dynamic resolution), w = rows of pixels
                            // per column (1, or 2 to 4 with dynamic resolution's extra rows)

    float4 _GTAO_Screen;   // (1/w, 1/h, w, h) at full resolution
    float4 _GTAO_AOSize;   // (1/aw, 1/ah) of the AO RT
    float4 _GTAO_Proj;     // (1/P00, 1/P11, P02, P12) of the camera projection
    float4 _GTAO_Radius;   // x = radius (m), y = extra radius per metre of distance, z = max radius (px), w = 1/(falloff fraction)
    float4 _GTAO_Sampling; // x = slices, y = steps per side, z = resolution divisor (1, 2, or more with dynamic resolution), w = 0.5*w*P00 (px per m at 1 m, in columns)
    float4 _GTAO_Apply;    // x = intensity, y = exponent, z = fade start (m), w = fade end (m)
    float4 _GTAO_Apply2;   // x = unused (C# sends 0), y = blur depth tolerance (fraction of the distance), w = 1 for the ambient check view,
                           // z = 1: full blur everywhere (no accumulation, camera moving, restart); 0: blur each pixel
                           // by how few frames it has accumulated (see Blur)

    // Game normals (including normal maps), copied from the legacy deferred normals+specular buffer
    // before lighting: rgb = world normal * 0.5 + 0.5, a = specular power. Used for the ambient light's
    // direction (pass 12) and the tree mask; the AO itself uses geometric normals reconstructed from depth.
    sampler2D _GTAO_GameNormals;
    // 64x64 blue noise (point, repeat), r = direction offset, g = step offset; values 0..255/255
    sampler2D _GTAO_BlueNoise;
    // AO on trees: the game writes a lower specular power on trees (normals alpha, checked in game).
    // x = relative intensity on trees (0-1), y = threshold, z = 1 if enabled
    float4 _GTAO_Trees;
    // x = 1: Render It! Plus's bounce light is on but off on trees (its rule: a strength on trees between 0 and 1),
    // so the wide layer is this AO's there, as without it: y = the floor (minimum ambient light kept) and z = the wide
    // layer's exponent of the trees, which _GTAO_Detail2.y and _GTAO_Apply.y leave out while the bounce light is on
    float4 _GTAO_TreeWide;
    // Fine layer (contact shadows: cornices, sills, kerbs), computed in the same pass as the
    // wide layer and stored in the b channel of the AO RT.
    // x = radius (m), y = max radius (px), z = steps per side (0 = off), w = intensity
    float4 _GTAO_Detail;
    sampler2D _RIPBL_Share;   // Render It! Plus's bounce light (full resolution): rgb = the bounce, a = the share (pass 12)
    float _GTAO_Bounce;       // 1 = the bounce light hands _RIPBL_Share over this frame (pass 12 and, for its -1, pass 0)
    float4 _GTAO_BounceFade;  // the bounce light's distance fade (m): x = where it starts, y = where it ends (C# keeps y > x)
    float4 _GTAO_Detail2;  // x = fine-layer exponent, y = minimum ambient light kept (floor), z = 1 to blur the fine layer,
                           // w = 1: Render It! Plus's bounce light is on. Its long search finds the far occluders, as far
                           // as its distance fade (BounceWeight): the wide layer keeps only the weight the bounce leaves
                           // (pass 0), and is not computed where it leaves none
    // Temporal accumulation. x = 1 accumulate / 0 restart, y = minimum weight of the new frame (1/max frames: fewer
    // while the camera moves), zw = noise offset (changes every accumulated frame)
    float4 _GTAO_Temporal;
    float4x4 _GTAO_ToPrev;   // this frame's view space -> the view space of the frame stored in the history
    float4 _GTAO_PrevProj;   // (P00, P11, P02, P12) of that frame's projection
    sampler2D_float _GTAO_History;   // previous result (r wide, g depth, b fine, a accumulated frames)
    float4 _GTAO_UpView;   // xyz = world "up" in view space (thin-object width pass)
    // "Normal-map relief in the ambient light" (pass 12): w = 1 on, rgb = the one ambient colour (linear) that the final
    // pass then adds on every surface, whatever way it faces (GTAOBehaviour.OnPreRender)
    float4 _GTAO_FlatAmbient;

    #define GTAO_HALF_PI 1.5707963
    #define GTAO_SKY_DEPTH 6e4   // fits in a half: the AO render textures are ARGBHalf

    struct appdata { float4 vertex : POSITION; };
    struct v2f { float4 pos : SV_POSITION; };

    v2f vert(appdata v)
    {
        v2f o;
        o.pos = float4(v.vertex.xy, 0.5, 1.0);
        return o;
    }

    // ---------------- Depth and positions ----------------

    float RawDepthAt(float2 px)
    {
        return tex2Dlod(_CameraDepthTexture, float4(px * _GTAO_Screen.xy, 0, 0)).r;
    }

    bool IsSky(float raw)
    {
    #if defined(UNITY_REVERSED_Z)
        return raw <= 1e-7;
    #else
        return raw >= 1.0 - 1e-7;
    #endif
    }

    // How much Render It! Plus's bounce light is applied at eye depth z (m): its distance fade, 1 up close and 0
    // from its end on (BounceLight.shader, BounceAt)
    float BounceWeight(float z)
    {
        return 1.0 - saturate((z - _GTAO_BounceFade.x) / (_GTAO_BounceFade.y - _GTAO_BounceFade.x));
    }

    // Every length in pixels (radii, steps, _GTAO_Lod, _GTAO_Sampling.w) is counted in columns: as an offset on the
    // render target it takes _GTAO_Lod.w times as many rows.
    float2 PixelsOf(float2 columns)
    {
        return float2(columns.x, columns.y * _GTAO_Lod.w);
    }

    // Full-resolution pixels per AO texel, on x and y (the texels are square)
    float2 AODivisor()
    {
        return PixelsOf(_GTAO_Sampling.zz);
    }

    // Linear depth (m) of the full-resolution pixel centred at px
    float DepthAt(float2 px)
    {
        return LinearEyeDepth(RawDepthAt(px));
    }

    // View-space position (negative z in front of the camera) of the point at px with depth z
    float3 ViewPos(float2 px, float z)
    {
        float2 ndc = px * _GTAO_Screen.xy * 2.0 - 1.0;
        return float3((ndc.x + _GTAO_Proj.z) * _GTAO_Proj.x * z,
                      (ndc.y + _GTAO_Proj.w) * _GTAO_Proj.y * z,
                      -z);
    }

    // Position of a near sample in direction tgt (full-res pixels, not rounded), d px from the centre
    // (d < _GTAO_Lod.y; farther samples go through LevelAt). The nearest read the full depth, the others
    // the 1/2 depth, whose texel k represents full pixel k*2+0.5: the position is exact, only sparser.
    float3 SamplePos(float2 tgt, float d)
    {
        float3 r;
        [branch]
        if (d < _GTAO_Lod.x)
        {
            float2 sp = floor(tgt) + 0.5;
            r = ViewPos(sp, DepthAt(sp));
        }
        else
        {
            float2 k = floor(tgt * 0.5);
            float z = tex2Dlod(_GTAO_Depth1, float4((k + 0.5) * _GTAO_DepthSize.xy, 0, 0)).r;
            r = ViewPos(k * 2.0 + 0.5, z);
        }
        return r;
    }

    // Width and depth of the 1/4-resolution texel containing tgt
    float2 WidthDepthAt(float2 tgt)
    {
        return tex2Dlod(_GTAO_Width, float4((floor(tgt * 0.25) + 0.5) * _GTAO_DepthSize.zw, 0, 0)).rg;
    }

    // Width and depth at level L (2..5) of the texel containing tgt; sp = full pixel it represents
    float2 LevelAt(float2 tgt, float L, out float2 sp)
    {
        // Exact powers of two (exp2 is not guaranteed exact), so level 2 matches WidthDepthAt bit for bit
        float f = 4.0;
        if (L > 2.5) f = 8.0;
        if (L > 3.5) f = 16.0;
        if (L > 4.5) f = 32.0;
        float2 k = floor(tgt / f);
        sp = k * f + 0.5;
        float2 uv = k + 0.5;
        float2 r;
        // Nested [branch]es: only one texture is read (an unattributed else-if chain may be flattened)
        [branch]
        if (L < 2.5) r = tex2Dlod(_GTAO_Width, float4(uv * _GTAO_DepthSize.zw, 0, 0)).rg;
        else
        {
            [branch]
            if (L < 3.5) r = tex2Dlod(_GTAO_Mip3, float4(uv * _GTAO_MipSize.xy, 0, 0)).rg;
            else
            {
                [branch]
                if (L < 4.5) r = tex2Dlod(_GTAO_Mip4, float4(uv * _GTAO_MipSize.zw, 0, 0)).rg;
                else         r = tex2Dlod(_GTAO_Mip5, float4(uv * _GTAO_MipSize5.xy, 0, 0)).rg;
            }
        }
        return r;
    }

    // True if the sample position tgt falls on a screen pixel (floor(tgt) in 0..w-1, 0..h-1)
    bool Inside(float2 tgt)
    {
        return tgt.x >= 0.0 && tgt.y >= 0.0 && tgt.x < _GTAO_Screen.z && tgt.y < _GTAO_Screen.w;
    }

    // Normal from depth: for each axis it picks the side (left/right, above/below) from which the
    // centre extrapolates best, so object edges do not produce wrong normals.
    // Extrapolation is done on 1/z, which varies linearly on screen for a plane.
    float3 ReconstructNormal(float2 px, float3 P, float zc)
    {
        float2 ex = float2(1, 0), ey = float2(0, 1);
        float zl1 = DepthAt(px - ex), zl2 = DepthAt(px - 2 * ex);
        float zr1 = DepthAt(px + ex), zr2 = DepthAt(px + 2 * ex);
        float zd1 = DepthAt(px - ey), zd2 = DepthAt(px - 2 * ey);
        float zu1 = DepthAt(px + ey), zu2 = DepthAt(px + 2 * ey);
        float ic = 1.0 / zc;

        // (A side whose two pixels are not both on the screen is never picked: their reads repeat the edge pixel's, which
        // would extrapolate "perfectly" to a surface at the same depth.)
        float errL = px.x > 2.0 ? abs(2.0 / zl1 - 1.0 / zl2 - ic) : 1e30;
        float errR = px.x + 2.0 < _GTAO_Screen.z ? abs(2.0 / zr1 - 1.0 / zr2 - ic) : 1e30;
        float errD = px.y > 2.0 ? abs(2.0 / zd1 - 1.0 / zd2 - ic) : 1e30;
        float errU = px.y + 2.0 < _GTAO_Screen.w ? abs(2.0 / zu1 - 1.0 / zu2 - ic) : 1e30;

        float3 dx = errL < errR ? P - ViewPos(px - ex, zl1) : ViewPos(px + ex, zr1) - P;
        float3 dy = errD < errU ? P - ViewPos(px - ey, zd1) : ViewPos(px + ey, zu1) - P;

        float3 n = cross(dy, dx);
        float len = length(n);
        n = len > 1e-12 ? n / len : float3(0, 0, 1);
        if (dot(n, -P) < 0.0) n = -n;      // towards the camera, whatever the screen orientation
        return n;
    }

    // ---------------- Noise ----------------
    // Blue noise: no repeating pattern on screen and little low-frequency error, so with the blur off it looks
    // like fine grain instead of the dots and lines of the 4x4 Bayer grid it replaced. Values centred in
    // their 1/256 bin: 0.5/256 .. 255.5/256.
    float2 BlueNoise(float2 aoPx)
    {
        float2 v = tex2Dlod(_GTAO_BlueNoise, float4((aoPx + 0.5) * (1.0 / 64.0), 0, 0)).rg;
        return v * (255.0 / 256.0) + (0.5 / 256.0);
    }

    // 1 on trees, 0 elsewhere (soft edge of +-0.03 around the threshold), read at full resolution
    float TreeMask(float2 px)
    {
        float a = tex2Dlod(_GTAO_GameNormals, float4(px * _GTAO_Screen.xy, 0, 0)).a;
        return (1.0 - smoothstep(_GTAO_Trees.y - 0.03, _GTAO_Trees.y + 0.03, a)) * _GTAO_Trees.z;
    }

    // Is there a tree beside px, within the reach of the blur (2 AO texels) or of the interpolation (1)? Eight points:
    // a leaf or twig between them is missed (its wide layer comes out a little lighter)
    bool NearTree(float2 px)
    {
        float m = 0.0;
        [unroll]
        for (int k = 0; k < 4; k++)
        {
            float2 d = float2((k & 1) * 2 - 1, (k >> 1) * 2 - 1);      // the corners, at 2 texels
            float2 e = k < 2 ? float2(d.x, 0.0) : float2(0.0, (k - 2) * 2.0 - 1.0);   // the sides, at 1
            m = max(m, max(TreeMask(px + d * (2.0 * AODivisor())), TreeMask(px + e * AODivisor())));
        }
        return m > 0.5;
    }

    // The part of the wide layer that Render It! Plus's bounce light takes over at depth z, away from the trees it leaves
    // to this AO: 0 = none (the bounce light is off), 1 = all (the wide layer is not computed).
    // With the bounce light on, its share (applied with weight b, its own distance fade at any bounce intensity)
    // takes over from the wide layer. The composite fades the wide layer out with distance (weight F, FinalAO).
    // So the wide layer keeps the part of F that b leaves, F - b: its visibility is blended towards 1 by b / F,
    // and where b covers F, or leaves less than 1/255 of it (a weight that shows nowhere), it is not computed at
    // all. While b < F the weights add up to I x (F - b) + b, F at this AO's intensity I = 1, to first order in
    // the occlusion. With a shorter fade here (b > F) the bounce alone; with the same fade as the defaults
    // b = F, so the wide layer is computed nowhere (but on trees).
    // w = 2: C# found that the wide layer is needed nowhere: its intensity is 0, or the bounce covers this AO's whole fade
    // (its fade no nearer than the bounce's) and no tree needs it. Its depth levels are then not even drawn.
    float HandOver(float z)
    {
        float handOver = 1.0;
        [branch]
        if (_GTAO_Detail2.w < 0.5) handOver = 0.0;
        else
        {
            [branch]
            if (_GTAO_Detail2.w < 1.5)
            {
                float b = BounceWeight(z);
                float F = 1.0 - saturate((z - _GTAO_Apply.z) / (_GTAO_Apply.w - _GTAO_Apply.z));   // as FinalAO
                if (b < F - 1.0 / 255.0) handOver = b / F;
            }
        }
        return handOver;
    }

    // ---------------- Pass 0: GTAO ----------------

    // The weight of the slice between the view direction and the angle h (the paper's closed form, one side: h is
    // negative on the other side, the result positive on both)
    float ArcWeight(float h, float n, float cosN, float sinN)
    {
        return 0.25 * (cosN + 2.0 * h * sinN - cos(2.0 * h - n));
    }

    // Visibility of a slice
    float SliceVisibility(float h0, float h1, float n, float cosN, float sinN)
    {
        return ArcWeight(h0, n, cosN, sinN) + ArcWeight(h1, n, cosN, sinN);
    }

    // One sample along the slice: returns the horizon cosine, faded towards "lowCos"
    // (no occlusion) with world distance, or when the sample is off screen.
    //
    // Correction for samples outside the slice: the sample is moved to the texel centre, so it
    // is not exactly in the slice plane. On a tilted flat surface this raised the horizon by
    // ~0.01 per sample, and the maximum over many samples darkened planes by 3-10%
    // (checked with a CPU simulation). So the sample's height above the tangent plane is measured:
    // c - cRef, where cRef is the cosine the same direction would have lying on the tangent
    // plane. The sample is projected onto the tangent plane along the view direction, so the projection stays
    // in the plane of the sample and the view (the slice, for samples inside it): for those cRef = lowCos and
    // the formula is the original one. (Projecting along the normal left the slice plane when the surface was
    // tilted across the slice, and flattened real occluders: a 30 deg horizon could count as 6.5 deg. Fixing it
    // lowered the error against the ray-traced street from 17.3% to 13.4%, with the contrast back to 1.4.)
    //
    // sd = (view-space) direction of the slice side being explored. If the sample's projection on the
    // tangent plane points to the other side, the sample is an occluder overhanging the point (canopy,
    // portico, cornice seen from below): the correction does not apply and the true cosine is used. Without
    // this check, AO under canopies and porticoes disappeared (checked with the ray-traced test scene).
    float HorizonCosS(float3 S, float3 V, float3 N, float radiusW, float lowCos, float3 sd)
    {
        float dist = length(S);
        float c = dot(S, V) / max(dist, 1e-5);
        float3 T = S - V * (dot(S, N) / max(dot(N, V), 0.05));
        float cRef = dot(T, sd) > 0.0 ? dot(T, V) / max(length(T), 1e-5) : lowCos;
        c = clamp(c - cRef + lowCos, -1.0, 1.0);
        float w = saturate((radiusW - dist) * _GTAO_Radius.w / radiusW);
        return lerp(lowCos, c, w);
    }

    // Fine layer: near samples, always read from the full-resolution depth
    float HorizonCos(float2 tgt, float3 P, float3 V, float3 N, float radiusW, float lowCos, float3 sd)
    {
        float c = lowCos;
        [branch]
        if (Inside(tgt))   // no reads off screen
        {
            float2 sp = floor(tgt) + 0.5;
            c = HorizonCosS(ViewPos(sp, DepthAt(sp)) - P, V, N, radiusW, lowCos, sd);
        }
        return c;
    }

    // ---------------- Visibility bitmask with thickness (thin objects only) ----------------
    // Idea from Therrien, Levesque, Gilet, "Screen Space Indirect Lighting with Visibility Bitmask" (2023).
    // Each occluder has a finite thickness T: it covers only the sectors between its front point and the same
    // point pushed back by T. A thin object (leaf, pole, railing) no longer darkens everything
    // behind it the way a wall would. 32 sectors per slice, all of the same weight in the slice integral
    // (SliceVisibility: the cosine to the normal times the sine of the angle from the view direction).

    // Where the angle h falls in the slice's hemisphere (n - pi/2 .. n + pi/2), 0..1 by weight;
    // sy = (the weight below the view direction, 1 / the total weight). As in BounceLight.shader.
    float SliceY(float h, float n, float cosN, float sinN, float2 sy)
    {
        return saturate((sign(h) * ArcWeight(h, n, cosN, sinN) + sy.x) * sy.y);
    }

    // Number of set bits (without countbits, which needs shader model 5)
    uint PopCount(uint v)
    {
        v = v - ((v >> 1) & 0x55555555u);
        v = (v & 0x33333333u) + ((v >> 2) & 0x33333333u);
        return (((v + (v >> 4)) & 0x0F0F0F0Fu) * 0x01010101u) >> 24;
    }

    uint SectorMask(float u0, float u1)
    {
        uint a = (uint)round(saturate(u0) * 32.0);
        uint b = (uint)round(saturate(u1) * 32.0);
        uint mask = 0u;
        if (b > a)
        {
            uint cnt = b - a;
            mask = (cnt >= 32u ? 0xFFFFFFFFu : ((1u << cnt) - 1u)) << a;
        }
        return mask;
    }

    // side = +1 or -1 (slice side), n = angle of the normal projected into the slice.
    // The covered arc shrinks over the last falloff fraction of the radius, as HorizonCosS fades, so
    // finite-thickness occluders do not end on a hard line at the radius.
    uint BitmaskSampleS(float3 S, float3 V, float3 N, float n, float side, float radiusW, float thickness, float3 sd,
                        float cosN, float sinN, float2 sy)
    {
        float dist = length(S);
        uint mask = 0u;
        if (dist < radiusW && dist > 1e-5)
        {
            float3 Sb = S - V * thickness;                         // the same point, pushed away from the camera
            float hf = acos(clamp(dot(S, V) / dist, -1.0, 1.0));
            float hb = acos(clamp(dot(Sb, V) / max(length(Sb), 1e-5), -1.0, 1.0));
            // Same correction as HorizonCosS for samples outside the slice: measured against the tangent plane
            float3 T = S - V * (dot(S, N) / max(dot(N, V), 0.05));   // as in HorizonCosS
            float hr = acos(clamp(dot(T, V) / max(length(T), 1e-5), -1.0, 1.0));
            float corr = dot(T, sd) > 0.0 ? side * GTAO_HALF_PI - (side * hr - n) : 0.0;   // as in HorizonCosS
            float t0 = side * hf - n + corr;
            float t1 = side * hb - n + corr;
            float fw = saturate((radiusW - dist) * _GTAO_Radius.w / radiusW);
            t1 = lerp(t0, t1, fw);
            float lo = clamp(min(t0, t1), -GTAO_HALF_PI, GTAO_HALF_PI);
            float hi = clamp(max(t0, t1), -GTAO_HALF_PI, GTAO_HALF_PI);
            mask = SectorMask(SliceY(lo + n, n, cosN, sinN, sy), SliceY(hi + n, n, cosN, sinN, sy));
        }
        return mask;
    }


    // ---------------- Thin objects (poles, people, signs) ----------------
    // GTAO treats every occluder as infinitely thick: a lamp post leaves a dark streak on the wall behind it
    // and a person a halo on the ground. The width of each object is measured from the depth buffer
    // (pass 9). Samples on thin objects do not raise the GTAO horizon; they mark the sectors they really
    // cover, with a thickness equal to their width, in a visibility bitmask (Therrien et al. 2023), and
    // only the sectors left open by the GTAO horizons count. Wide things (buildings, ground) stay GTAO.
    // Checked against a ray-traced street with props (test-cubi/oggetti-sottili.png): error in the
    // zone around the props 5.2% -> 3.5%, over-darkened area halved, buildings almost unchanged.
    float4 _GTAO_Thin;             // x = 1 if on, y = max width of a thin object (m)
    #define GTAO_THIN_MIN 0.3      // minimum thickness given to a thin object (m)

    // GTAO horizon cosine of one sample or, if the sample lies on a thin object, its sectors in occThin.
    // Also treated with finite thickness: a sample on an object that lies entirely in front of the point
    // (closer to the camera by more than the object's width), e.g. the edge of a low building in the
    // foreground over the street behind it. GTAO would assume that object extends without end behind
    // its visible face and leave a dark halo beyond its corners. Crossroads test: 7.7% -> 6.9%.
    float HorizonThin(float2 tgt, float d, float lvl, float3 P, float3 V, float3 N, float n, float side, float radiusW,
                      float lowCos, float3 sd, float cosN, float sinN, float2 sy, inout uint occThin)
    {
        float c = lowCos;
        // Off-screen samples count as no occlusion: skip their reads altogether (single exit for FXC)
        [branch]
        if (Inside(tgt))
        {
            float3 S = float3(0, 0, 0);
            float wd = 1e4;
            [branch]
            if (d >= _GTAO_Lod.y)
            {
                // Far sample (most of them): one read gives both the position and the width (1e4 when thin objects
                // are off), from the 1/4 level or a coarser one
                float2 sp;
                float2 wz = LevelAt(tgt, lvl, sp);
                S = ViewPos(sp, wz.y) - P;
                wd = wz.x;
            }
            else
            {
                S = SamplePos(tgt, d) - P;
                // The width texel describes one pixel of a 4x4 block: trust it only if the sample hit the same
                // surface (same depth), otherwise a pole could lend its width to the wall behind it or vice versa.
                [branch]
                if (_GTAO_Thin.x > 0.5 && dot(S, S) < radiusW * radiusW)   // beyond the radius it cannot occlude anyway
                {
                    float2 wz = WidthDepthAt(tgt);
                    float zs = -(P.z + S.z);
                    if (abs(wz.y - zs) < max(0.5, 0.02 * zs)) wd = wz.x;
                }
            }
            [branch]
            if (wd < _GTAO_Thin.y || dot(S, V) > wd + 0.5)
                occThin |= BitmaskSampleS(S, V, N, n, side, radiusW, min(max(wd, GTAO_THIN_MIN), 0.5 * radiusW), sd,
                                          cosN, sinN, sy);
            else
                c = HorizonCosS(S, V, N, radiusW, lowCos, sd);
        }
        return c;
    }

    // Pass 9: for each 1/4-res pixel, how far the visible surface continues left and right on screen.
    // Screen x is world-horizontal (CS1 cameras have no roll), and the horizontal width is the best guess
    // of an object's depth along the view: a pole or a person is as deep as it is wide, a cornice or a
    // balcony is not (it is wide). The march stops where a neighbour lies behind the surface's tangent
    // plane (the object ends); neighbours in front (another object) do not stop it. Horizontal surfaces
    // (ground, roofs) are the tops of solid things and are reported as wide.
    float4 fragWidth(v2f i) : SV_Target
    {
        float2 px = floor(i.pos.xy) * 4.0 + 0.5;
        float raw = RawDepthAt(px);
        // Thin objects off: "infinitely wide", so nothing is treated as thin (the depth is still needed)
        float width = _GTAO_Thin.x > 0.5 ? 100.0 : 1e4;
        // The 1/4 depth for the far samples (also on the sky)
        float zOut = LinearEyeDepth(raw);
        [branch]
        if (_GTAO_Thin.x > 0.5 && !IsSky(raw))
        {
            float z = zOut;
            float3 P = ViewPos(px, z);
            float3 N = ReconstructNormal(px, P, z);
            [branch]
            if (abs(dot(N, _GTAO_UpView.xyz)) < 0.7)
            {
                float gap = max(0.5, 0.02 * z);
                float pxPerM = _GTAO_Sampling.w / z;
                width = 0.0;
                [unroll]
                for (int side = 0; side < 2; side++)
                {
                    float sgn = side == 0 ? 1.0 : -1.0;
                    float ext = 0.0;
                    bool alive = true;
                    [unroll]
                    for (int k = 0; k < 6; k++)
                    {
                        float m = 0.25 * exp2((float)k);      // 0.25, 0.5, 1, 2, 4, 8 m
                        float2 q = floor(px + float2(sgn * m * pxPerM, 0.0)) + 0.5;
                        if (alive && q.x > 0.0 && q.x < _GTAO_Screen.z)
                        {
                            float3 Q = ViewPos(q, DepthAt(q));
                            if (dot(Q - P, N) < -gap) alive = false;
                        }
                        if (alive) ext = m;
                    }
                    width += ext;
                }
            }
        }
        return float4(width, zOut, 0, 0);
    }

    // Pass 11: next coarser level, top-left texel of each 2x2 block (no averaging: an average would invent
    // surfaces between objects; the texel keeps representing an exact pixel)
    float4 fragMipDown(v2f i) : SV_Target
    {
        float2 k = floor(i.pos.xy) * 2.0;
        return float4(tex2Dlod(_GTAO_MipSrc, float4((k + 0.5) * _GTAO_MipSrcSize.xy, 0, 0)).rg, 0, 0);
    }

    float4 fragGTAO(v2f i) : SV_Target
    {
        float2 aoPx = floor(i.pos.xy);
        float2 px = aoPx * AODivisor() + 0.5;     // full-resolution pixel centre (top-left of the block)

        float raw = RawDepthAt(px);
        if (IsSky(raw)) return float4(1, GTAO_SKY_DEPTH, 1, 0);
        float z = LinearEyeDepth(raw);
        if (z > _GTAO_Apply.w) return float4(1, z, 1, 0);    // beyond the fade: no work
        // Fully a tree with the AO on trees at 0: the composite would use 1 there whatever is computed (at half
        // resolution and in the blur a neighbour at the same depth may borrow this 1: only at the edge of a canopy)
        [branch]
        if (_GTAO_Trees.z > 0.5 && _GTAO_Trees.x <= 0.0)
        {
            if (TreeMask(px) >= 1.0) return float4(1, z, 1, 0);
        }
        float handOver = HandOver(z);
        [branch]
        if (_GTAO_TreeWide.x > 0.5)
        {
            // (0.5: the middle of the mask, where the bounce light tells a tree: BounceLight.shader, TreeAt)
            // Also right beside one: the blur and the interpolation mix the edge of a canopy with what is next to it, and
            // must find there the wide layer they would find without the bounce light (CompositeAOParts drops it where the
            // bounce light works). And on ground seen through a gap of a canopy, where the bounce light is off too
            // (its share is -1; _GTAO_Bounce below).
            [branch]
            if (_GTAO_Bounce > 0.5)
            {
                if (tex2Dlod(_RIPBL_Share, float4(px * _GTAO_Screen.xy, 0, 0)).a < 0.0) handOver = 0.0;
            }
            if (TreeMask(px) > 0.5) handOver = 0.0;
            else if (handOver >= 1.0 && NearTree(px)) handOver = 0.0;
        }
        bool wide = handOver < 1.0;

        // Everything up to the next exit depends on the depth alone: it comes before the normal (8 depth reads)
        // World radius (grows with distance), converted to pixels and clamped
        float radiusW = _GTAO_Radius.x + z * _GTAO_Radius.y;
        float radiusPx = min(radiusW * _GTAO_Sampling.w / z, _GTAO_Radius.z);
        if (radiusPx < 1.5) return float4(1, z, 1, 0);
        radiusW = radiusPx * z / _GTAO_Sampling.w;         // consistent with the pixel limit

        // Fine layer: fixed radius in metres (does not grow with distance), clamped in pixels.
        // Far away it becomes smaller than a pixel and fades out by itself: only the wide layer remains.
        float dSteps = _GTAO_Detail.z;
        float dRadiusPx = min(_GTAO_Detail.x * _GTAO_Sampling.w / z, _GTAO_Detail.y);
        // Fades out between 1.5 and 3 screen px of radius instead of switching off at a visible distance
        // (render px = screen px x _GTAO_Lod.z with dynamic resolution); below that it is not computed at all
        bool detail = dSteps > 0.5 && dRadiusPx >= 1.5 * _GTAO_Lod.z;
        if (!wide && !detail) return float4(1, z, 1, 0);   // nothing to compute

        float3 P = ViewPos(px, z);
        float3 N = ReconstructNormal(px, P, z);
        float3 V = normalize(-P);

        // The slices are spread evenly around the view direction (the integral's own measure). Away from the middle of the
        // image that is not evenly on the screen: this turns an angle around V into the screen direction of its slice
        // (without it open surfaces came out up to 3% too dark or too light towards the corners).
        float2 lean = V.xy / (V.z * (1.0 + V.z));

        float slices = _GTAO_Sampling.x;
        float steps = _GTAO_Sampling.y;
        // With accumulation on, the noise rotates every accumulated frame (zw), so different frames try different
        // directions and distances; otherwise zw = 0 and the pattern stays fixed.
        // Two independent blue-noise patterns: an ordered step pattern would bring the grid back.
        float2 bn = BlueNoise(aoPx);
        float dirNoise = frac(bn.x + _GTAO_Temporal.z);
        float stepNoise = frac(bn.y + _GTAO_Temporal.w);

        float vis = 0.0, wsum = 0.0;

        float detailFade = saturate(dRadiusPx / (1.5 * _GTAO_Lod.z) - 1.0);
        float dRadiusW = dRadiusPx * z / _GTAO_Sampling.w;
        // Steps are at least 1 px apart (k + 1 below), so with a radius under dSteps px the last ones fall beyond the
        // radius, where they cannot occlude: skipped (same image; far away most of them: 5 of 8 at 1 km in 4K;
        // checked on the real shader, identical but for 1 pixel in a million).
        // The spacing still divides by dSteps, so the steps that remain stay where they were.
        float dN = min(dSteps, ceil(dRadiusPx));
        float dVis = 0.0, dWsum = 0.0;
        [loop]
        for (float s = 0.0; s < slices; s += 1.0)
        {
            float phi = (s + dirNoise) * UNITY_PI / slices;
            float2 dir = float2(cos(phi), sin(phi));
            dir = normalize(dir + lean * dot(dir, V.xy));

            // View-space direction matching the screen offset (same mapping as the samples)
            float3 dirV = ViewPos(px + PixelsOf(dir), z) - P;
            float3 orthoDir = dirV - dot(dirV, V) * V;
            float3 axis = normalize(cross(orthoDir, V));
            float3 projN = N - axis * dot(N, axis);
            float projLen = length(projN);
            float cosN = saturate(dot(projN, V) / max(projLen, 1e-5));
            float n = sign(dot(orthoDir, projN)) * acos(cosN);
            float sinN = sin(n);

            // Fine layer: GTAO horizons with linear steps up to its radius (near samples, read
            // from the full depth: few and cache-friendly)
            [branch]
            if (detail)
            {
                float lowD1 = -sinN, lowD0 = sinN;
                float hd1 = lowD1, hd0 = lowD0;
                [loop]
                for (float k = 0.0; k < dN; k += 1.0)
                {
                    float dd = max((k + stepNoise) / dSteps * dRadiusPx, k + 1.0);
                    float2 od = PixelsOf(dir * dd);
                    hd1 = max(hd1, HorizonCos(px + od, P, V, N, dRadiusW, lowD1, orthoDir));
                    hd0 = max(hd0, HorizonCos(px - od, P, V, N, dRadiusW, lowD0, -orthoDir));
                }
                float g0 = -acos(clamp(hd0, -1.0, 1.0));
                float g1 = acos(clamp(hd1, -1.0, 1.0));
                g0 = n + max(g0 - n, -GTAO_HALF_PI);
                g1 = n + min(g1 - n, GTAO_HALF_PI);
                dVis += projLen * SliceVisibility(g0, g1, n, cosN, sinN);
                dWsum += 1.0;
            }

            [branch]
            if (wide)
            {
                // Starting horizons = tangent plane (no occlusion)
                float low1 = -sinN;    // cos(n + pi/2), +dir side
                float low0 = sinN;     // cos(n - pi/2), -dir side
                float hc1 = low1, hc0 = low0;
                uint occThin = 0u;
                float2 sy = float2(ArcWeight(n - GTAO_HALF_PI, n, cosN, sinN), 1.0 / max(cosN + n * sinN, 1e-5));   // for SliceY

                [loop]
                for (float j = 0.0; j < steps; j += 1.0)
                {
                    float t = (j + stepNoise) / steps;
                    // t^1.5: dense near the centre but more samples in the outer part of the radius than t^2
                    // (better match with the ray-traced street test), at least 1 px further per step
                    float d = max(t * sqrt(t) * radiusPx, j + 1.0);
                    float2 o = PixelsOf(dir * d);
                    // Depth level: texel no larger than 1/12 of the distance and than the gap to the next step
                    float gap = 1.5 * sqrt(t) * radiusPx / steps;
                    float lx = min(d * (1.0 / 12.0), gap);
                    float lvl = 2.0 + step(8.0, lx) + step(16.0, lx) + step(32.0, lx);   // 2..5, exact
                    hc1 = max(hc1, HorizonThin(px + o, d, lvl, P, V, N, n, 1.0, radiusW, low1, orthoDir, cosN, sinN, sy, occThin));
                    hc0 = max(hc0, HorizonThin(px - o, d, lvl, P, V, N, n, -1.0, radiusW, low0, -orthoDir, cosN, sinN, sy, occThin));
                }

                float h0 = -acos(clamp(hc0, -1.0, 1.0));
                float h1 = acos(clamp(hc1, -1.0, 1.0));
                h0 = n + max(h0 - n, -GTAO_HALF_PI);
                h1 = n + min(h1 - n, GTAO_HALF_PI);
                // Thin objects only count in the part of the sky the GTAO horizons left open
                float thinVis = 1.0;
                if (occThin != 0u)
                {
                    uint arc = SectorMask(SliceY(h0, n, cosN, sinN, sy), SliceY(h1, n, cosN, sinN, sy));
                    thinVis = 1.0 - (float)PopCount(occThin & arc) / max((float)PopCount(arc), 1.0);
                }
                vis += projLen * SliceVisibility(h0, h1, n, cosN, sinN) * thinVis;
                wsum += 1.0;
            }
        }
        vis = wide ? lerp(vis / max(wsum, 1e-5), 1.0, handOver) : 1.0;
        float dv = detail ? lerp(1.0, saturate(dVis / max(dWsum, 1e-5)), detailFade) : 1.0;
        return float4(saturate(vis), z, dv, 0);
    }

    // ---------------- Pass 6: linear depth at 1/2 ----------------
    // Takes a single pixel (the top-left of the 2x2 block), not an average: an average
    // would invent surfaces halfway between objects at their edges.
    float4 fragDepthHalf(v2f i) : SV_Target
    {
        float2 px = floor(i.pos.xy) * 2.0 + 0.5;
        return LinearEyeDepth(RawDepthAt(px)).xxxx;
    }

    // ---------------- Pass 8: temporal accumulation ----------------
    // The point seen by this texel is moved to where the history's camera saw it (identity with a still camera),
    // and the history is read there with 4 bilinear taps. Against ghosting:
    // - a tap whose stored depth is not the point's depth there (within 0.2%: hidden in that frame, or a car or a
    //   person that moved) is left out; with no tap left the pixel restarts;
    // - the history is clamped between the min and max of the current frame's 3x3 neighbours (same surface),
    //   so a shadow that disappears cannot linger for more than one frame;
    // - while the camera moves, fewer frames are kept (C#).
    float4 fragAccumulate(v2f i) : SV_Target
    {
        float2 uv = i.pos.xy * _GTAO_AOSize.xy;
        float4 cur = tex2Dlod(_GTAO_AO, float4(uv, 0, 0));
        float4 res = float4(cur.r, cur.g, cur.b, 1);
        if (_GTAO_Temporal.x > 0.5 && cur.g < GTAO_SKY_DEPTH)
        {
            // Full-resolution pixel of this texel (as in pass 0), its view position, then the history's frame
            float2 px = floor(i.pos.xy) * AODivisor() + 0.5;
            float3 Q = mul(_GTAO_ToPrev, float4(ViewPos(px, cur.g), 1.0)).xyz;
            float e = -Q.z;
            float4 hist = float4(0, 0, 0, 0);
            float hw = 0.0;
            if (e > 1e-3)
            {
                float2 ndc = float2(Q.x * _GTAO_PrevProj.x / e - _GTAO_PrevProj.z,
                                    Q.y * _GTAO_PrevProj.y / e - _GTAO_PrevProj.w);
                // Continuous history texel: texel k holds full pixel k * divisor + 0.5
                float2 tp = ((ndc * 0.5 + 0.5) * _GTAO_Screen.zw - 0.5) / AODivisor();
                float2 base = floor(tp);
                float2 f = tp - base;
                float2 aoSize = 1.0 / _GTAO_AOSize.xy;
                [unroll]
                for (int t = 0; t < 4; t++)
                {
                    float2 o = float2(t & 1, t >> 1);
                    float2 tap = base + o;
                    float2 b = lerp(1.0 - f, f, o);
                    float4 h = tex2Dlod(_GTAO_History, float4((tap + 0.5) * _GTAO_AOSize.xy, 0, 0));
                    // 0.2%: tight enough to leave out most of a passing car. On ground seen at a grazing angle, where the
                    // depth changes more than that from one texel to the next, the taps may all fail: those pixels
                    // then simply restart (noise as without accumulation, never a trail).
                    bool ok = all(tap >= 0.0) && all(tap < aoSize - 0.5) && h.a >= 1.0 && abs(h.g - e) < 0.002 * e;
                    float w = ok ? b.x * b.y : 0.0;
                    hist += h * w;
                    hw += w;
                }
            }
            float2 lo = cur.rb, hi = cur.rb;
            [unroll]
            for (int k = 0; k < 9; k++)
            {
                if (k == 4) continue;   // the centre is cur
                float2 o = float2(k % 3, k / 3) - 1.0;
                float3 nb = tex2Dlod(_GTAO_AO, float4(uv + o * _GTAO_AOSize.xy, 0, 0)).rgb;
                if (abs(nb.g - cur.g) < 0.05 * cur.g)
                {
                    lo = min(lo, nb.rb);
                    hi = max(hi, nb.rb);
                }
            }
            if (hw > 0.05)
            {
                hist /= hw;
                float2 h = clamp(hist.rb, lo, hi);
                float count = min(hist.a + 1.0, 1.0 / _GTAO_Temporal.y);
                float2 v = lerp(h, cur.rb, 1.0 / count);
                res = float4(v.x, cur.g, v.y, count);
            }
        }
        return res;
    }

    // ---------------- Pass 1/2: bilateral blur ----------------

    // The 4x4 average that smooths the noise (wide layer; fine layer only if asked). With temporal accumulation and
    // a still camera, each pixel is blurred by how few frames it has accumulated (.a, carried from pass 8 through
    // the horizontal pass to the vertical one): full on a pixel that just restarted (a passing car, what it
    // uncovers, ground at a grazing angle), none once it holds all the frames: those already removed the noise,
    // the blur would only soften the AO (frame-23 test: rms 0.97 unblurred vs 1.07 blurred).
    float4 Blur(sampler2D_float tex, float2 pos, float2 axis)
    {
        float2 uv0 = pos * _GTAO_AOSize.xy;
        float4 c4 = tex2Dlod(tex, float4(uv0, 0, 0));
        float3 c3 = c4.rgb;
        float2 c = c3.rg;
        if (c.g >= GTAO_SKY_DEPTH) return float4(1, c.g, 1, 0);
        float frames = 1.0 / _GTAO_Temporal.y;   // the frame cap the accumulation used this frame
        float strength = max(_GTAO_Apply2.z, saturate((frames - c4.a) / max(frames - 1.0, 1e-3)));
        if (strength <= 0.0) return float4(c3.r, c.g, c3.b, c4.a);   // copy, read nothing else
        // Each of the two passes keeps 1 - s of its input, so the unblurred share after both is 1 - strength
        float s = 1.0 - sqrt(1.0 - strength);

        float tol = max(c.g * _GTAO_Apply2.y, 1e-3);
        float3 t[5];
        [unroll]
        for (int k = 0; k < 5; k++)
            t[k] = k == 2 ? c3 : tex2Dlod(tex, float4(uv0 + axis * (k - 2) * _GTAO_AOSize.xy, 0, 0)).rgb;
        // Plane-aware: each neighbour is compared with the depth the centre's surface would have there, not with
        // the centre's own depth. On a wall or the ground seen at a grazing angle the depth changes a lot from one
        // pixel to the next; compared with the centre, those neighbours were rejected and the noise stayed as
        // stripes. 1/z is linear on screen for a plane; the slope comes from the side that continues the surface.
        float ic = 1.0 / c.g;
        float dl = ic - 1.0 / t[1].g, dr = 1.0 / t[3].g - ic;
        float slope = abs(dl) < abs(dr) ? dl : dr;
        float2 sum = 0.0;
        float wsum = 0.0;
        [unroll]
        for (int j = 0; j < 5; j++)
        {
            float pred = 1.0 / max(ic + (j - 2) * slope, 1e-6);
            // weights 0.5,1,1,1,0.5 = average over 4 pixels
            float w = (j == 0 || j == 4) ? 0.5 : 1.0;
            w *= saturate(2.0 - 2.0 * abs(t[j].g - pred) / tol);   // full weight up to half the tolerance
            sum += t[j].rb * w;
            wsum += w;
        }
        sum /= max(wsum, 1e-4);
        // The fine (contact) layer is left unblurred by default: its noise is small, and blurring it spread
        // contact shadows onto the objects next to them (ray-traced test: closer to the converged result unblurred).
        float fine = _GTAO_Detail2.z > 0.5 ? lerp(c3.b, sum.y, s) : c3.b;
        return float4(lerp(c3.r, sum.x, s), c.g, fine, c4.a);
    }

    float4 fragBlurH(v2f i) : SV_Target { return Blur(_GTAO_AO, i.pos.xy, float2(1, 0)); }
    float4 fragBlurV(v2f i) : SV_Target { return Blur(_GTAO_Tmp, i.pos.xy, float2(0, 1)); }

    // ---------------- Composite ----------------

    // AO at full-resolution pixel px (depth z). At reduced resolution (half, or more with dynamic
    // resolution): bilateral interpolation
    // over the 4 neighbouring texels, weighted by depth similarity.
    // Returns (wide layer, fine layer)
    float2 AOAt(float2 px, float z)
    {
        // A single return at the end (avoids the compiler's "potentially uninitialized variable" warning)
        float2 result = float2(1.0, 1.0);
        if (AODivisor().y < 1.5)
        {
            result = tex2Dlod(_GTAO_AO, float4(px * _GTAO_AOSize.xy, 0, 0)).rb;
        }
        else
        {
            // AO texel i took the depth at full pixel div*i+0.5: continuous coordinates in AO texels
            float2 c = (px - 0.5) / AODivisor();
            float2 base = floor(c);
            float2 f = c - base;
            float2 sum = 0.0;
            float wsum = 0.0;
            [unroll]
            for (int k = 0; k < 4; k++)
            {
                float2 tap = base + float2(k & 1, k >> 1);
                float3 sm = tex2Dlod(_GTAO_AO, float4((tap + 0.5) * _GTAO_AOSize.xy, 0, 0)).rgb;
                float2 b = lerp(1.0 - f, f, float2(k & 1, k >> 1));
                float w = b.x * b.y / (2e-3 + abs(sm.g - z) / z);   // 2e-3: above the precision of half floats
                sum += sm.rb * w;
                wsum += w;
            }
            if (wsum > 0.0) result = sum / wsum;
        }
        return result;
    }

    // Exponent, intensity, fade
    float FinalAO(float vis, float z, float intensity, float power)
    {
        float x = pow(saturate(vis), power);
        float fade = 1.0 - saturate((z - _GTAO_Apply.z) / (_GTAO_Apply.w - _GTAO_Apply.z));   // C# keeps w >= z + 1
        return saturate(lerp(1.0, x, intensity * fade));
    }

    // Final AO at the full-resolution pixel px; false (and ao = 1) for the sky and beyond the fade
    // The AO before the tree strength (with the floor of bounced light) and how much of it the tree strength
    // keeps: 1 off trees, _GTAO_Trees.x on trees. False (ao = 1) for the sky (keep = 1) and beyond the fade.
    // noBounce = the bounce light is on but off at this pixel (pass 12: _RIPBL_Share.a < 0).
    // tree = the tree mask at px (read here once: 0 while the mask is not in use, and on the sky).
    bool CompositeAOParts(float2 px, bool noBounce, out float ao, out float keep, out float tree)
    {
        ao = 1.0;
        keep = 1.0;
        tree = 0.0;
        float raw = RawDepthAt(px);
        if (IsSky(raw)) return false;
        // Also beyond this AO's fade: pass 12 applies the bounce light's share there too
        [branch]
        if (_GTAO_Trees.z > 0.5)
        {
            tree = TreeMask(px);
            keep = lerp(1.0, _GTAO_Trees.x, tree);
        }
        float z = LinearEyeDepth(raw);
        if (z > _GTAO_Apply.w) return false;
        float2 v = AOAt(px, z);
        float power = _GTAO_Apply.y, least = _GTAO_Detail2.y;
        [branch]
        if (_GTAO_TreeWide.x > 0.5)
        {
            // A tree that the bounce light leaves to this AO, or ground seen through a gap of a canopy, where it found nothing:
            // treated as without it
            if (tree > 0.5 || noBounce)
            {
                power = _GTAO_TreeWide.z;
                least = _GTAO_TreeWide.y;
            }
            // Beside one the wide layer was computed for the tree's own edge (pass 0): on this surface the bounce light
            // has its place
            else if (HandOver(z) >= 1.0) v.x = 1.0;
        }
        // The two layers multiply: the wide one darkens facades, the fine one adds contact detail
        ao = FinalAO(v.x, z, _GTAO_Apply.x, power) * FinalAO(v.y, z, _GTAO_Detail.w, _GTAO_Detail2.x);
        // Bounced light: the blocked directions see surfaces that send back k times the open ambient light, so the
        // ambient received is V + (1 - V) k (see GTAOSettings.MinAmbient; tuned against path tracing with bounces).
        ao = least + (1.0 - least) * ao;
        return true;
    }

    // Final AO at the full-resolution pixel px; false (and ao = 1) for the sky and beyond the fade
    bool CompositeAO(float2 px, out float ao)
    {
        float keep, tree;
        bool any = CompositeAOParts(px, false, ao, keep, tree);
        ao = lerp(1.0, ao, keep);   // = the tree strength applied before the floor: 1 - keep (1 - floor) (1 - AO)
        return any;
    }

    // Pass 3 (multiplied into the scene) and pass 4 (debug "AO only": the same values drawn opaque)
    float4 fragMultiply(v2f i) : SV_Target
    {
        float ao;
        CompositeAO(i.pos.xy, ao);
        return float4(ao, ao, ao, 1);
    }

    // Debug: AO in grey, detected trees tinted red (to tune the threshold)
    float4 fragDebugTrees(v2f i) : SV_Target
    {
        float ao;
        CompositeAO(i.pos.xy, ao);
        float m = TreeMask(i.pos.xy);
        return float4(lerp(ao.xxx, float3(1, 0.1, 0.1), 0.6 * m), 1);
    }

    // Debug: AO in grey, objects treated as thin tinted red
    float4 fragDebugThin(v2f i) : SV_Target
    {
        float ao;
        CompositeAO(i.pos.xy, ao);
        float m = WidthDepthAt(i.pos.xy).x < _GTAO_Thin.y ? 1.0 : 0.0;   // pass used only with thin objects on
        return float4(lerp(ao.xxx, float3(1, 0.1, 0.1), 0.6 * m), 1);
    }

    float4 fragDebugNormals(v2f i) : SV_Target
    {
        float2 px = i.pos.xy;
        float raw = RawDepthAt(px);
        if (IsSky(raw)) return float4(0, 0, 0, 1);
        float z = LinearEyeDepth(raw);
        float3 n = ReconstructNormal(px, ViewPos(px, z), z);
        return float4(n * 0.5 + 0.5, 1);
    }

    // ---------------- Pass 12: ambient light only, legacy deferred (HDR) ----------------
    // Before the final pass the light buffer holds the direct light; the final pass adds the ambient (Unity's
    // spherical harmonics) and multiplies by the albedo. Subtracting here (BlendOp RevSub) what it adds, less
    // AO x ambient, leaves albedo x (direct + AO x ambient): the AO darkens only the ambient light, never the sun. With Render It!
    // Plus's bounce light (see below), AO x (share x lerp(ambient, SkyLight, sky) + bounce) stays instead.
    float4 _GTAO_SHAr, _GTAO_SHAg, _GTAO_SHAb, _GTAO_SHBr, _GTAO_SHBg, _GTAO_SHBb, _GTAO_SHC;
    // Render It! Plus's bounce light looks for covered sky much further than this AO does. _GTAO_Bounce = 1 while it
    // hands its result over to this pass (GTAOSettings.BounceLightForAO): _RIPBL_Share.a (full resolution) is then
    // the share of the sky its search leaves open, already blended towards 1 by how much it is applied
    // (BounceWeight); this AO's wide layer keeps only the weight that leaves
    // (pass 0), so the two do not count the same occluder twice (BounceLight.shader, pass 10).
    // The game's equator and ground colours already hold the light lost to the lower half of the view and an
    // estimate of the bounced light; the bounce light replaces both, so the share applies to the open sky's light
    // alone (SkyLight below) as far as the bounce is applied: with the weight b and the share a = 1 - b + b x (open
    // part), the part of the ambient that the share multiplies which is that sky alone is sky = b x (open part) / a
    // = (a - 1 + b) / a, and ao x a x lerp(ambient, Sky, sky) stays.
    // _RIPBL_Share.rgb is the bounce itself, the light found in the image, which this pass adds: what hides the
    // sky from a surface at the small scale (a cornice, a sill) hides the street and the walls around from it as
    // well, and a surface facing down receives no sky at all, only that light. So the AO multiplies it too.
    // _RIPBL_Share.a = -1: the bounce light is off at the pixel (on a tree, or on ground seen through a gap of a canopy, with
    // only trees around it): this AO alone, on the game's ambient light, with its wide layer if the trees have it (_GTAO_TreeWide).
    // (_GTAO_Bounce is declared with the other inputs)

    float3 AmbientSH(float3 n)
    {
        float4 n1 = float4(n, 1.0);
        float3 x1 = float3(dot(_GTAO_SHAr, n1), dot(_GTAO_SHAg, n1), dot(_GTAO_SHAb, n1));
        float4 vB = n.xyzz * n.yzzx;
        float3 x2 = float3(dot(_GTAO_SHBr, vB), dot(_GTAO_SHBg, vB), dot(_GTAO_SHBb, vB));
        float3 x3 = _GTAO_SHC.rgb * (n.x * n.x - n.y * n.y);
        return max(x1 + x2 + x3, 0.0);
    }

    // The light of the open sky alone on a surface with world normal n, per unit of the share of its hemisphere
    // that is open to the sky (the same as in BounceLight.shader: change both together). A surface facing down sees
    // no sky, so its ambient is what the ground sends up; a wall's is half of that and half of the sky a wall sees,
    // the lower sky, paler than the zenith. So: the ambient on the surface, less the ground's light on the part of
    // its hemisphere under the horizon, over the part above it.
    float3 SkyLight(float3 n)
    {
        float below = 0.5 - 0.5 * n.y;
        return max(AmbientSH(n) - below * AmbientSH(float3(0, -1, 0)), 0.0) / max(1.0 - below, 0.05);
    }

    float4 fragAmbientLegacy(v2f i) : SV_Target
    {
        float2 px = i.pos.xy;
        float ao, keep, tree;
        // (the bounce light's result, read first: a < 0 = it is off here, on a tree or with only trees around the pixel)
        float4 bounce = float4(0, 0, 0, 1);
        [branch]
        if (_GTAO_Bounce > 0.5) bounce = tex2Dlod(_RIPBL_Share, float4(px * _GTAO_Screen.xy, 0, 0));
        bool noBounce = bounce.a < 0.0;
        bool any = CompositeAOParts(px, noBounce, ao, keep, tree);
        float raw = RawDepthAt(px);
        if (IsSky(raw)) return float4(0, 0, 0, 0);
        bool flat = _GTAO_FlatAmbient.w > 0.5;
        float sky = 0.0;
        float3 added = 0.0;
        // Debug "ambient check": exactly half of the ambient light taken away on every surface (GTAOSettings.DebugView)
        if (_GTAO_Apply2.w > 0.5)
        {
            ao = 0.5;
            keep = 1.0;
        }
        // The bounce light and its share, also beyond this AO's own fade
        else if (_GTAO_Bounce > 0.5 && !noBounce)
        {
            float b = BounceWeight(LinearEyeDepth(raw));
            sky = saturate((bounce.a - 1.0 + b) / max(bounce.a, 1e-4));
            added = ao * bounce.rgb;
            ao *= bounce.a;
        }
        else if (!any && !flat) return float4(0, 0, 0, 0);
        float3 nw = tex2Dlod(_GTAO_GameNormals, float4(px * _GTAO_Screen.xy, 0, 0)).rgb * 2.0 - 1.0;
        float len = length(nw);
        nw = len > 0.1 ? nw / len : float3(0, 1, 0);
        // A small floor, at least 3% of the ambient stays (max below): without the relief option the final pass adds the
        // ambient by the per-vertex normals and ours is per pixel, and it helps keep the final light from going below zero
        // where the two differ and the AO is almost black
        float3 ambient = AmbientSH(nw);
        // What the final pass adds, taken away again here. By itself it is the ambient by the per-vertex normal,
        // without the normal maps, which this pass does not know: it takes away the ambient by the per-pixel normal,
        // with them. What is left is the per-vertex ambient plus kept minus that one: where little is kept the normal maps'
        // relief comes out upside down, and where all of it is kept there is none.
        // "Normal-map relief in the ambient light": the final pass adds one colour everywhere, known exactly, and it is
        // that colour that is taken away. What is left is kept itself, by the per-pixel normal: the relief follows the
        // ambient light that arrives (from the brighter sky above; the bounce light's "Ground color light" adds its own
        // from below), and a curve made of flat faces with smooth normals stays smooth. (The bounce itself has no such
        // relief: it is traced with the normal of the depth.) Then this pass has to run on every surface, also beyond this
        // AO's fade (the test on any above).
        float3 finalAdds = flat ? _GTAO_FlatAmbient.rgb : ambient;
        float3 kept = ao * lerp(ambient, SkyLight(nw), sky);
        // On trees the "AO on trees" strength blends what stays towards the game's own ambient light: at 0 a tree is lit
        // as without this AO and without the bounce light, but as below with the relief option (the
        // bounce light's share also swaps the game's ambient for the open sky's, brighter on the leaves' sides and
        // undersides); one control for the whole effect there
        kept = lerp(ambient, kept, keep);
        // Trees with the relief option: the game bends the normals of the leaves upwards, also on the sides and undersides of
        // the crown (its tree shader; its own ambient there is one colour for a whole tree), and by them nearly every leaf
        // would get the open sky's light. A leaf is thin and sends on light from both its faces: it gets the mean of the
        // ambient on the two, under the same AO. (Exact where the bounce light is off on trees, that is with their AO
        // strength below 1; at 1 with it on, its share of the open sky's light stays by the one normal.)
        if (flat)
            kept += tree * lerp(1.0, ao, keep) * 0.5 * (AmbientSH(-nw) - ambient);
        // (the bounce comes out of what is subtracted, BlendOp RevSub: a negative result adds it; the light buffer
        // is floating point in HDR, so nothing clamps it)
        return float4(finalAdds - max(kept, 0.03 * ambient) - keep * added, 0);
    }

    ENDCG

    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        Pass   // 0 - GTAO
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragGTAO
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 1 - horizontal blur
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragBlurH
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 2 - vertical blur
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragBlurV
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 3 - composite: multiply the scene colour (fallback without HDR)
        {
            Blend DstColor Zero
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragMultiply
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 4 - debug: AO only (same function as pass 3, without blending)
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragMultiply
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 5 - debug: reconstructed normals
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragDebugNormals
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 6 - linear depth at 1/2
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragDepthHalf
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 7 - debug: tree mask over the AO
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragDebugTrees
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 8 - temporal accumulation (reprojected while the camera moves)
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragAccumulate
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 9 - width + depth of the visible objects at 1/4 resolution
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragWidth
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 10 - debug: thin objects over the AO
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragDebugThin
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 11 - next coarser depth/width level (1/8, 1/16, 1/32)
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragMipDown
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 12 - composite: ambient light only, legacy deferred (subtracted from the light buffer)
        {
            BlendOp RevSub
            Blend One One
            ColorMask RGB
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragAmbientLegacy
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }
    }
    Fallback Off
}
