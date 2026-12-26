// Bounce light for Render It! Plus - Cities: Skylines 1 (Unity 5.6, legacy deferred, HDR). Written from scratch.
//
// Screen-space diffuse global illumination: the light that sunlit ground and walls send to the surfaces around
// them (a warm glow at the base of a shaded facade, the colour of a brick wall on the pavement next to it).
// The command buffers and the division of the work with the ambient occlusion: BounceLight.cs.
//
// How it works (the details are next to each function):
// - The light source is the previous frame's lit image (pass 0), moved onto this frame's pixels (pass 2): every
//   bounce after the first comes for free, one frame later.
// - Each pixel searches the screen along a few directions (slices), with a long radius of its own: light arrives
//   from the whole street. The slice's part of the hemisphere is cut into 32 sectors of equal cosine weight (the
//   weights of Jimenez et al., "Practical Real-Time Strategies for Accurate Indirect Occlusion", 2016; the sectors
//   as a bit mask as in Therrien et al., "Screen Space Indirect Lighting with Visibility Bitmask", 2023). A sector
//   shows the first sample that covers it. The screen does not say how deep an object is: pass 20 estimates it, or,
//   with "Real building shapes", the buildings' low-detail models tell (passes 21, 11 and 12).
// - The sectors left open see the sky above the world's horizon, and below it ground that the search did not reach.
//   With "Sun's shadow map" (pass 16 in place of 6) rays through a copy of that map (passes 13 and 14) find what
//   hides them where the screen does not show it.
// - A surface whose light the screen does not show gets the light of the surfaces on screen around it that face the
//   same way (passes 5 and 23, Unseen); the hidden side of an object that is on screen: HiddenSide.
// - The open part of the hemisphere is the share of the ambient light that still arrives. It multiplies the light of
//   the open sky alone (SkyLight): the rest of the game's ambient is a flat estimate of the light that the ground
//   and the walls send back, and the bounce found here replaces it.
// - The result is added to the light buffer before the final pass, so the game multiplies it by the real albedo of
//   every surface and it never touches the sun.
// - Where the bounce is applied the ambient occlusion keeps the small scale only (its fine layer). What is larger than
//   a few texels of this search and nearer than that layer's radius (a cornice, a recess of half a metre seen from close
//   by) is found by both, and comes out darker than either says.
// - The game's surfaces send back, per unit of the light buffer's light, about a tenth of what the materials they
//   show would, and its lights are that much stronger (measured in the game: a pure red object sends back 0.097 of
//   the red light on it, a light grey pavement 0.054, a pale plastered wall about 0.045). Taken as they are, no
//   colour would pass from one surface to another and every recess would go black: the captured image is scaled to
//   the materials' own reflectance (BL_REFLECTANCE).
//
// Everything is computed on a reduced grid (1/4 of the resolution by default): texel k of level 0 stands for the
// full-resolution pixel k * div + 0.5 (div = the size of its block; its top-left pixel, never an average of depths), each coarser
// level halves the grid: four levels of normals + depth, six of radiance. BounceAt takes the result back to the
// full-resolution pixels.
//
// The pass indices are mirrored by the Pass* constants in BounceLight.cs: change both together.
// Pixel coordinates are those of SV_Position (centres at x + 0.5), for every texture read.
// View space is OpenGL-style (x right, y up, z negative in front of the camera), as Unity's camera matrices.

Shader "Hidden/RenderItPlus/BounceLight"
{
    // CommandBuffer.Blit hands the source over only to a declared _MainTex property (pass 0)
    Properties
    {
        _MainTex ("", 2D) = "black" {}
        // Checked by BounceLight.cs (ShaderVersion): raise both together when what the passes read or write changes
        // without changing their number
        _RIPBL_Version ("Shader version", Float) = 14
    }

    CGINCLUDE
    #include "UnityCG.cginc"

    sampler2D_float _CameraDepthTexture;
    sampler2D _MainTex;                // pass 0: the camera image
    sampler2D_float _RIPBL_Prev;       // previous frame, reduced grid: rgb = radiance, a = eye depth (0 = sky)
    sampler2D_float _RIPBL_Color0;     // rgb = radiance (r < 0: unknown), a = eye depth (m)
    sampler2D_float _RIPBL_Color1;
    sampler2D_float _RIPBL_Color2;
    sampler2D_float _RIPBL_Color3;
    sampler2D_float _RIPBL_Color4;
    sampler2D_float _RIPBL_Color5;
    sampler2D_float _RIPBL_Normal0;    // xyz = view-space geometric normal, a = eye depth (m), sky = BL_SKY_DEPTH
    sampler2D_float _RIPBL_Normal1;
    sampler2D_float _RIPBL_Normal2;
    sampler2D_float _RIPBL_Normal3;
    sampler2D_float _RIPBL_Src;        // passes 3, 4: the finer level; passes 7, 19: the texture to blur; 17, 18: their
                                       // input
    sampler2D_float _RIPBL_History;    // pass 17: last frame's accumulated result: rgb = light, a = frames held +
                                       // share / 2 (the share as in _RIPBL_GI); pass 19: this frame's
    sampler2D_float _RIPBL_GI;         // rgb = bounce light (light-buffer units), a = the part left open of the sky that the
                                       // surface's hemisphere holds (all that lies above the horizon = 1, whichever way the
                                       // surface faces: Trace)
    sampler2D_float _RIPBL_Mean;       // 6x1, pass 5: the light on the surfaces on screen, the whole screen's (for pass 23)
    sampler2D_float _RIPBL_Zones;      // 6 BL_ZONES_X x BL_ZONES_Y tiles, bilinear, pass 23: the same zone by zone (Trace)
    sampler2D _RIPBL_Noise;            // 64x64, point, repeat: r, g = two independent blue-noise patterns (the ambient
                                       // occlusion's own, GTAOBlueNoise)
    sampler2D _RIPBL_Light;            // the camera's light buffer after the lighting pass: rgb = this frame's direct light
    float4 _GTAO_FlatAmbient;          // w = 1: the final pass adds rgb on every surface (GTAO.shader)
    sampler2D _RIPBL_LightAll;         // pass 22: a copy of the light buffer as the final pass is about to read it
    sampler2D_float _RIPBL_Back;       // level-0 grid: where the visible surface is a face of a building's model, the first
                                       // face behind it, when seen from inside: xyz = its view-space normal (away from the
                                       // camera; 0 = the floor added to the models), a = its eye depth (m); else 0
    sampler2D _RIPBL_Facing;           // 1x1: r = 1 when a triangle facing the camera arrives as a front face (pass 12)
#if defined(SHADER_API_D3D11)
    Texture2D _RIPBL_SunSrc;           // pass 13: the sun's shadow map as the game has just drawn it (all its cascades)
    Texture2D _RIPBL_HistoryTex;       // the same texture as _RIPBL_History, read by position (LastAmbient, in passes 5, 6,
                                       // 16, 23 and 25: pass 16 has no sampler left for it)
    Texture2D _RIPBL_PrevTex;          // the same texture as _RIPBL_Prev, read by position (LastAmbient, as above)
    Texture2D _RIPBL_Depths;           // level-0 grid, pass 20: r = how deep along the camera ray the object seen there is
                                       // taken to be (m), read by position (ObjectDepth)
    Texture2D _RIPBL_Albedo;           // level-0 grid, pass 25: rgb = the albedo of the object seen there, a = 1 where it is
                                       // known (AlbedoAt), read by position
#endif
    sampler2D_float _RIPBL_SunMap;     // our copy of it: r = the depth as stored
    sampler2D_float _RIPBL_SunData;    // 17x1 (pass 14), per cascade c: texels 4c .. 4c+2 = the rows of this frame's view
                                       // space -> the map's uv and depth, texel 4c+3 = (xy = corner of the cascade's tile in
                                       // the map (uv), z = metres per texel, 0 = cascade not usable, w = metres towards the
                                       // sun per unit of depth); texel 16: r = stamp of the frame that wrote them

    float4 _RIPBL_Screen;      // (1/w, 1/h, w, h) at full resolution
    float4 _RIPBL_Proj;        // (1/P00, 1/P11, P02, P12) of the camera projection
    float4 _RIPBL_Grid;        // x = full-resolution columns per level-0 texel, y = 0.5 * w * P00 (columns per metre at
                               // 1 m), z = slices (up close: see BL_FAR_SLICES), w = steps per side
    float4 _RIPBL_Size01;      // (1/w0, 1/h0, 1/w1, 1/h1) of the levels
    float4 _RIPBL_Size23;      // (1/w2, 1/h2, 1/w3, 1/h3)
    float4 _RIPBL_Size45;      // (1/w4, 1/h4, 1/w5, 1/h5): radiance only
    float4 _RIPBL_Size0;       // (w0, h0), zw = div (full-resolution pixels per level-0 texel, on x and y: the texels are
                               // square, the pixels are not with dynamic resolution's extra rows)
    float4 _RIPBL_SrcSize;     // passes 3, 4: (1/w, 1/h) of _RIPBL_Src
    float4 _RIPBL_Radius;      // x = radius (m), y = extra radius per metre of distance,
                               // z = 1 / (falloff fraction)
    float4 _RIPBL_Sky;         // rgb = the game's ambient on a surface facing up
    float4 _RIPBL_Apply;       // x = intensity, y = 1 - the sun's shadow strength (what a shadow lets through),
                               // z = fade start (m), w = fade end (m)
    float _RIPBL_Occlusion;     // "Occlusion strength": the power the share of the ambient light is raised to (OpenShare)
    float _RIPBL_MinOpen;       // "Minimum ambient light": the part that the most covered places keep (OpenShare)
    float _RIPBL_GroundMix;     // "Ground color light": how much of the light from under the horizon is the game's ground
                                // colour's instead of the bounce found (0 = all bounce)
    float _RIPBL_GameNormals;   // 1 = the ambient occlusion's copy of the game's normals is filled this frame
    float _RIPBL_Trees;         // 1 = the ambient occlusion runs with a strength of its own for trees (TreeAt),
                                // -1 = the trees take the effect, without the rays through the sun's map (TreeNoRays)
#if defined(SHADER_API_D3D11)
    Texture2D _GTAO_GameNormals; // the occlusion's copy of the game's normals: rgb = the normal (world space),
                                // alpha tells the trees apart (GTAO.shader, TreeMask);
                                // read by position (GameNormalsAt: pass 16 has no sampler left for it)
#else
    sampler2D _GTAO_GameNormals;
#endif
    float4 _GTAO_Trees;         // x = its strength on trees, y = the alpha threshold
    float4 _RIPBL_Blur;        // xy = axis * step (texels), z = weight of the taps at +-1, w = at +-2 (centre = 1)
    float4 _RIPBL_Temporal;    // x = 1 / the most frames accumulated (0 = no accumulation), yzw = this frame's shifts of
                               // the noise, 0 = it stands still (y: directions, z: steps, w: rounding, y + w: count of
                               // slices, z + w: which sectors a faded surface keeps, y - w: the places of the sun's rays
                               // and of the far ground's lookup among their sectors, z - w: which side turned away the
                               // map is asked about)
    float4x4 _RIPBL_ToPrev;    // this frame's view space -> the previous frame's view space
    float4x4 _RIPBL_ToWorld;   // this frame's view space -> world space
    // The game's ambient light (Unity's spherical harmonics), set by GTAOBehaviour.UpdateAmbientSH
    float4 _GTAO_SHAr, _GTAO_SHAg, _GTAO_SHAb, _GTAO_SHBr, _GTAO_SHBg, _GTAO_SHBb, _GTAO_SHC;
    float4 _RIPBL_PrevProj;    // (P00, P11, P02, P12) of the previous frame's projection
    float4x4 _RIPBL_ToView;    // world space -> this frame's view space (passes 11, 12, 21)
    float4 _RIPBL_Sun;         // xyz = direction towards the sun, in view space (0 = no sun), w = distance (m) up to which
                               // the building shapes are drawn into _RIPBL_Back, 0 = they are not used
    float4 _RIPBL_SunRays;     // x = rays per slice through the sun's shadow map while the city camera renders and the map
                               // is read: 1 or BL_SUN_ANGLES, the option's quality level (0: another camera, passes 13, 14
                               // and 20 draw nothing), y = this frame's stamp, zw = size of one cascade's tile (uv)
    float4 _RIPBL_SunSize;     // (w, h, 1/w, 1/h) of _RIPBL_SunMap
    float4 _RIPBL_SunLight;    // rgb = the sun's light on a surface that faces it, as the light buffer has it (black: no
                               // sun; also pass 0's limit), w = steps of a ray through the sun's shadow map
    float4x4 _RIPBL_SunRef;    // pass 14: row c = a point (world space) inside cascade c, w = 1 when the cascade exists

    #define BL_HALF_PI 1.5707963
    #define BL_SKY_DEPTH 6e4
    #define BL_MAX_RADIANCE 32.0     // guard against Inf and runaway feedback, whatever the limit of the capture comes to
    #define BL_REFLECTANCE 10.0      // the materials' reflectance over what the image holds per unit of light (see the top)
    #define BL_DEBUG_GREY 0.5        // reflectance of every surface in the debug view of all the light (pass 22)
    #define BL_SECTORS 32.0          // sectors per slice: the bits of one uint
    #define BL_FAR_SLICES 2.0        // slices per pixel in the distance (fewer lose accuracy under wide roofs)
    #define BL_FAR_FROM 0.25         // search radius / screen height below which the slices start to drop
    #define BL_FAR_TO 0.1            // and the one at which only BL_FAR_SLICES are left
    #define BL_THICKNESS 2.0         // metres along the camera ray that an object is assumed to be deep, at most (pass 20)
    // The trace's extra samples, where two of a side's samples leave sectors between them that neither covers (the later one
    // stands in front, by more than its own depth): at most BL_BETWEEN on each side of a slice, each halfway between
    // the two, where at least BL_BETWEEN_SECTORS of the 32 sectors are left (see Trace)
    #define BL_BETWEEN 2.0
    #define BL_BETWEEN_SECTORS 4.0
    #define BL_THIN_MIN 0.3          // metres: the least depth given to a narrow object (as GTAO.shader's GTAO_THIN_MIN)
    #define BL_ROUND 0.1             // metres per metre across an object: how far its surface may bend away from the tangent plane
                                     // (a bumper is rounded; much more and the ground behind a person counts as the person)
    #define BL_ZONES_X 16.0         // zones across the screen, and
    #define BL_ZONES_Y 9.0          // down it, of the table for what the screen does not show (pass 23; BounceLight.cs sizes
                                    // its target 6 x 16 by 9: change both together)
    #define BL_ZONE_PRIOR 2.0       // weight of the whole screen's table in a zone's, as so many taps (for the share in the
                                    // sun: taps facing the sun): it prevails where a zone has few surfaces of a kind
    #define BL_HIDDEN_MARGIN 1.0     // metres: how far past a sample that shows a side turned away from the point the ray
                                     // through the sun's shadow map towards it goes on (Trace): far enough for a ray already
                                     // in the shade inside the object to be stopped where it leaves through a lit side shown
    #define BL_NEAR 3.0              // metres: the hidden side of a surface this close (not on screen last frame, or a
                                     // building's by its real shape) gets the point's share of the sun (none of it by
                                     // twice this)
    #define BL_ENCLOSED 10.0         // metres: a surface the screen does not show, this close to an enclosed point, is as
                                     // enclosed as it is (not at all by twice this)
    #define BL_BELOW_STEP 1.25       // metres between the places below a vault where its ground is looked for (8 of them)
    #define BL_ROOFED 0.5            // SkyPart of the ground close under a vault where the screen does not show it: halfway from
                                     // the ground under the edge of a deep roof (half of its sky: 1) to that far inside (0)
    #define BL_ENCLOSED_SHARE 0.5    // the share of its sky under which a point counts as enclosed: about what the
                                     // surfaces that the table holds see of theirs
    #define BL_GROUND_STEP 1.0       // metres, and
    #define BL_GROUND_RISE 0.05      // metres per metre of distance: how far above the lowest ground found is still ground
    #define BL_SHAPE_SKIN 1.0        // metres: a model's face that looks at the camera, this close behind the visible
                                     // surface, is that surface (how far the building drawn may be from its model)
    #define BL_SHAPE_NEAR 0.3        // metres: near plane of the building shapes
    #define BL_DENOISE_FRAMES 8.0    // frames held by a texel at which the widest blur has faded out (pass 19)
    #define BL_NOISE_SIZE 64.0       // texels of _RIPBL_Noise
    #define BL_NOISE_SECOND float2(29.0, 47.0)   // where a texel reads its second and its third pair of noise values: far
    #define BL_NOISE_THIRD float2(45.0, 17.0)    // from the first and from each other
    #define BL_SHARE_SLACK 0.02      // how far the accumulated share may leave the range of this frame's eight neighbours
                                     // (more with fewer), as a part of the whole hemisphere
    #define BL_SHARE_REACH 2.0       // texels between those neighbours (nearer they hold, after the first blur, the texel's
                                     // own noise)
    // A texel on a tree (TreeAt), which the trace skips: its share is written as this, its light as 0 (a searched
    // texel's share is 0 or more), so that the blurs, the accumulation and BounceAt recognise it in the value they
    // read anyway and give it no weight (pass 17 writes it as a texel that holds no frame, pass 18 marks it again).
    // A tree beyond the fade is not marked (the trace stops before the test): a pixel inside the fade next to it
    // does not lie on the tree, so it has next to no weight.
    #define BL_TREE_TEXEL (-1.0)
    #define BL_SAME_FACING 0.7       // cosine between a pixel's normal and a texel's from which the texel's result starts
                                     // to count for the pixel
    #define BL_ONE_FACING 0.9        // cosine from which two normals are one surface's: the blur's limit, and full count for
                                     // the pixel
    #define BL_SMOOTH_TAN 0.4663     // tangent of the largest angle (25 degrees) between a flat face and the smooth normal
                                     // traced in its place
    #define BL_SUN_ANGLES 3.0        // equal angles of a slice that the rays through the sun's shadow map stand for
    #define BL_SUN_HALVINGS 6        // halvings that close in on the place where a ray changes side of the map's sheet (to
                                     // 1/64 of a step: about 0.2 m at worst with rays of 40 m)
    #define BL_SECTOR_HALVINGS 7     // halvings that close in on the direction of a place in a sector (to 1/128 of the
                                     // slice: 1.4 degrees)
    #define BL_SUN_CLEAR 0.1         // metres: margin of every comparison with the map (plus two of its texels)
    #define BL_SUN_SLOPE 6.0         // the sheet is one surface while, between the two sides of a crossing, it rises or
                                     // falls no more than this per metre across the sun's direction (plus the margin)
    #define BL_SUN_MAX_TEXEL 0.5     // metres: a cascade with texels this large is not used

    struct appdata { float4 vertex : POSITION; };
    struct v2f { float4 pos : SV_POSITION; };

    v2f vert(appdata v)
    {
        v2f o;
        o.pos = float4(v.vertex.xy, 0.5, 1.0);
        return o;
    }

    v2f vertBlit(appdata v)
    {
        v2f o;
        o.pos = UnityObjectToClipPos(v.vertex);
        return o;
    }

    // Passes 13 and 14 run whenever the sun's shadows are drawn, for any camera: for the city camera only
    v2f vertSun(appdata v)
    {
        v2f o;
        o.pos = _RIPBL_SunRays.x > 0.5 ? float4(v.vertex.xy, 0.5, 1.0) : float4(0, 0, 0, 0);
        return o;
    }

    // ---------------- Depth and positions ----------------

    float RawDepthAt(float2 px)
    {
        return tex2Dlod(_CameraDepthTexture, float4(px * _RIPBL_Screen.xy, 0, 0)).r;
    }

    bool IsSky(float raw)
    {
    #if defined(UNITY_REVERSED_Z)
        return raw <= 1e-7;
    #else
        return raw >= 1.0 - 1e-7;
    #endif
    }

    float DepthAt(float2 px)
    {
        return LinearEyeDepth(RawDepthAt(px));
    }

    // 1 / the eye depth (what LinearEyeDepth inverts: the depth buffer's value is linear in it on screen)
    float InvEyeDepthAt(float2 px)
    {
        return _ZBufferParams.z * RawDepthAt(px) + _ZBufferParams.w;
    }

    // View-space position of the point at the full-resolution pixel px with eye depth z
    float3 ViewPos(float2 px, float z)
    {
        float2 ndc = px * _RIPBL_Screen.xy * 2.0 - 1.0;
        return float3((ndc.x + _RIPBL_Proj.z) * _RIPBL_Proj.x * z,
                      (ndc.y + _RIPBL_Proj.w) * _RIPBL_Proj.y * z,
                      -z);
    }

    // World size (m) of one level-0 texel at eye depth z: the tolerance of every "same surface" test below
    float TexelSize(float z)
    {
        return _RIPBL_Grid.x * z / _RIPBL_Grid.y;
    }

    // Normal from depth: for each axis it picks the side (left/right, above/below) from which the centre
    // extrapolates best, so object edges do not produce wrong normals (same method as the ambient occlusion).
    // The extrapolation is done on 1/z, which varies linearly on screen for a plane.
    float3 ReconstructNormal(float2 px, float3 P, float zc)
    {
        float2 ex = float2(1, 0), ey = float2(0, 1);
        float wl1 = InvEyeDepthAt(px - ex), wl2 = InvEyeDepthAt(px - 2 * ex);
        float wr1 = InvEyeDepthAt(px + ex), wr2 = InvEyeDepthAt(px + 2 * ex);
        float wd1 = InvEyeDepthAt(px - ey), wd2 = InvEyeDepthAt(px - 2 * ey);
        float wu1 = InvEyeDepthAt(px + ey), wu2 = InvEyeDepthAt(px + 2 * ey);
        float ic = 1.0 / zc;

        // (a side whose two pixels are not both on the screen is never picked: their reads are the edge pixel's,
        // which extrapolates "perfectly" to a surface at the same depth)
        float errL = px.x > 2.0 ? abs(2.0 * wl1 - wl2 - ic) : 1e30;
        float errR = px.x + 2.0 < _RIPBL_Screen.z ? abs(2.0 * wr1 - wr2 - ic) : 1e30;
        float errD = px.y > 2.0 ? abs(2.0 * wd1 - wd2 - ic) : 1e30;
        float errU = px.y + 2.0 < _RIPBL_Screen.w ? abs(2.0 * wu1 - wu2 - ic) : 1e30;

        // (the difference towards the left or the lower side is turned round: both axes keep their direction)
        float sx = errL < errR ? -1.0 : 1.0;
        float sy = errD < errU ? -1.0 : 1.0;
        float3 dx = sx * (ViewPos(px + sx * ex, 1.0 / (sx < 0.0 ? wl1 : wr1)) - P);
        float3 dy = sy * (ViewPos(px + sy * ey, 1.0 / (sy < 0.0 ? wd1 : wu1)) - P);

        float3 n = cross(dy, dx);
        float len = length(n);
        n = len > 1e-12 ? n / len : float3(0, 0, 1);
        if (dot(n, -P) < 0.0) n = -n;      // towards the camera
        return n;
    }

    // The game's ambient light on a surface with world normal n, as the final pass adds it (same as GTAO.shader)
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
    // that is open to the sky: the game's ambient on the surface, less the ground's light (the ambient of a surface
    // facing down, which sees no sky) on the part of its hemisphere under the horizon, over the part above it.
    // Facing up that is the ambient itself; a wall keeps the paler colour of the lower sky (with the zenith's
    // colour on every surface, every wall in the shade turns blue).
    float3 SkyLight(float3 n)
    {
        float below = 0.5 - 0.5 * n.y;
        return max(AmbientSH(n) - below * AmbientSH(float3(0, -1, 0)), 0.0) / max(1.0 - below, 0.05);
    }

    // ---------------- The ambient light the effect leaves on a surface ----------------
    // The share of the ambient light that still arrives, with "Occlusion strength" and "Minimum ambient light"
    // applied. found: the share found, as a part of the surface's hemisphere above the world's horizon; free: that
    // part of the whole hemisphere. Both options act on found (on found x free the strength would darken an open
    // wall, whose free is a half, more than its corners): raised to the strength (1 = as found, 0 = nothing is
    // covered), then the minimum added in squares, so that there is no step and lighter places stay as they are
    // (with 0.1, 0.03 becomes 0.10 and 0.25 becomes 0.27).
    // The minimum is a choice of look: under a parked car the true light is about 4% of the light beside it, but in
    // the game that ground came out plain black (why is not established).
    float OpenShare(float found, float free)
    {
        float open = pow(clamp(found, 1e-4, 1.0), _RIPBL_Occlusion);
        return free * min(sqrt(open * open + _RIPBL_MinOpen * _RIPBL_MinOpen), 1.0);
    }

    // The ambient light on a surface (world normal nw, free as above) with the share openShare (OpenShare's), where
    // the effect applies by fade (1 inside its distance, 0 beyond): the game's ambient where it does not apply, the
    // open sky's on the share where it does, never below 3% of the game's ambient, plus the part of the game's
    // ground colour that "Ground color light" hands back. The bounce is not in it. It is what BounceAt and the
    // composite (pass 8) leave in the light buffer: change the three together (there: a x lerp(ambient, SkyLight,
    // sky), with a the alpha BounceAt returns and sky its sky). The ambient occlusion in its "ambient light only"
    // mode applies the same before its own result (GTAO.shader), with free from the game's normals.
    float3 AmbientLeft(float3 nw, float free, float fade, float openShare)
    {
        float3 ambient = AmbientSH(nw);
        return max((1.0 - fade) * ambient + (fade * openShare) * SkyLight(nw), 0.03 * ambient)
             + ((1.0 - free) * _RIPBL_GroundMix * fade) * AmbientSH(float3(0, -1, 0));
    }

    // ---------------- Pass 0: capture ----------------
    // One texel per block of div.x x div.y pixels: the depth of the block's top-left pixel, and the average colour of
    // the block's pixels that lie at about that depth (a block across an edge keeps the colour of one surface).
    // The depth kept is pass 1's of this same frame, not the depth texture's as it stands here: by now another mod may
    // have put the water's surface into that texture (Real Glass & Water does), while the trace of every frame sees the
    // bed under it. Where the water is more than a few decimetres deep the next frame would find neither its surface
    // in this capture nor its history (pass 17 places it with this depth): no accumulation, the grain of single frames.
    // The block's pixels are still chosen with the depth texture as it stands. (A known limit: the debug views, drawn
    // after this pass, read that same texture and are coarse over such water.)
    // The colour is scaled to the materials' own reflectance (BL_REFLECTANCE, see the top) and limited to what a
    // white surface in full sun sends (the sun's light + the ambient on a surface facing up, never below 1):
    // anything brighter is the sun mirrored towards the camera, or a lamp, which the surfaces around do not receive
    // as diffuse light. A known limit: at night a wall that a street lamp makes send more than 1 is clipped too.

    // One pixel q of the block (z: the depth of its top-left pixel). The colour is read whether or not it counts, so
    // that the reads of a block are asked for together.
    void CaptureTap(float2 q, float z, float3 limit, inout float3 sum, inout float n)
    {
        float zq = DepthAt(q);
        // max() also turns a NaN into 0
        float3 colour = min(BL_REFLECTANCE * max(tex2Dlod(_MainTex, float4(q * _RIPBL_Screen.xy, 0, 0)).rgb, 0.0), limit);
        if (abs(zq - z) < 0.05 * z)
        {
            sum += colour;
            n += 1.0;
        }
    }

    float4 fragCapture(v2f i) : SV_Target
    {
        float2 div = _RIPBL_Size0.zw;
        float3 limit = min(max(_RIPBL_SunLight.rgb + _RIPBL_Sky.rgb, 1.0), BL_MAX_RADIANCE);
        float2 px = floor(i.pos.xy) * div + 0.5;
        float traced = tex2Dlod(_RIPBL_Normal0, float4((floor(i.pos.xy) + 0.5) * _RIPBL_Size01.xy, 0, 0)).a;
        float4 result = float4(0, 0, 0, 0);
        [branch]
        if (traced < BL_SKY_DEPTH)
        {
            float z = DepthAt(px);
            float3 sum = 0.0;
            float n = 0.0;
            [branch]
            if (all(div == 4.0))
            {
                // The default block (1/4 of the resolution), unrolled: its 16 + 16 reads are asked for together
                [unroll]
                for (int y = 0; y < 4; y++)
                {
                    [unroll]
                    for (int x = 0; x < 4; x++)
                        CaptureTap(px + float2(x, y), z, limit, sum, n);
                }
            }
            else
            {
                [loop]
                for (float y = 0.0; y < div.y; y += 1.0)
                {
                    [loop]
                    for (float x = 0.0; x < div.x; x += 1.0)
                        CaptureTap(px + float2(x, y), z, limit, sum, n);
                }
            }
            result = float4(sum / max(n, 1.0), traced);
        }
        return result;
    }

    // ---------------- Pass 1: level 0 normals + depth ----------------
    // Normal and depth of the block's top-left pixel: all a "same surface" test needs, in one read.
    float4 fragNormal(v2f i) : SV_Target
    {
        float2 px = floor(i.pos.xy) * _RIPBL_Size0.zw + 0.5;
        float raw = RawDepthAt(px);
        float4 result = float4(0, 0, 1, BL_SKY_DEPTH);
        [branch]
        if (!IsSky(raw))
        {
            float z = LinearEyeDepth(raw);
            result = float4(ReconstructNormal(px, ViewPos(px, z), z), z);
        }
        return result;
    }

    // ---------------- Pass 2: level 0 radiance ----------------
    // The point seen by this texel is moved to where the previous frame's camera saw it; the four captured texels
    // around that place are blended, each only if it lies on this point's surface (on its tangent plane): at an
    // edge, or where the previous frame saw something else in front, the others are left out. Nothing valid
    // (newly uncovered ground, off the old screen): the radiance is unknown, written as -1.
    float4 fragScene(v2f i) : SV_Target
    {
        float2 k = floor(i.pos.xy);
        float4 nz = tex2Dlod(_RIPBL_Normal0, float4((k + 0.5) * _RIPBL_Size01.xy, 0, 0));
        float z = nz.a;
        float4 result = float4(-1.0, 0, 0, BL_SKY_DEPTH);      // the sky: no radiance (never a known black)
        [branch]
        if (z < BL_SKY_DEPTH)
        {
            float3 P = ViewPos(k * _RIPBL_Size0.zw + 0.5, z);
            float3 Q = mul(_RIPBL_ToPrev, float4(P, 1.0)).xyz;
            float3 Nq = mul((float3x3)_RIPBL_ToPrev, nz.xyz);
            float e = -Q.z;
            float3 sum = 0.0;
            float wsum = 0.0;
            [branch]
            if (e > 0.1)
            {
                float2 ndc = float2(Q.x * _RIPBL_PrevProj.x / e - _RIPBL_PrevProj.z,
                                    Q.y * _RIPBL_PrevProj.y / e - _RIPBL_PrevProj.w);
                // Continuous texel coordinates in the capture: a texel's colour is centred on its block
                float2 c = (ndc * 0.5 + 0.5) * _RIPBL_Screen.zw / _RIPBL_Size0.zw - 0.5;
                float2 base = floor(c);
                float2 f = c - base;
                float tol = TexelSize(e) + 0.002 * e;
                [unroll]
                for (int t = 0; t < 4; t++)
                {
                    float2 o = float2(t & 1, t >> 1);
                    float2 tap = base + o;
                    if (tap.x >= 0.0 && tap.y >= 0.0 && tap.x < _RIPBL_Size0.x && tap.y < _RIPBL_Size0.y)
                    {
                        float4 s = tex2Dlod(_RIPBL_Prev, float4((tap + 0.5) * _RIPBL_Size01.xy, 0, 0));
                        // The captured texel's own point, in the previous frame's view space (its depth is that
                        // of the block's top-left pixel)
                        float2 tn = (tap * _RIPBL_Size0.zw + 0.5) * _RIPBL_Screen.xy * 2.0 - 1.0;
                        float3 T = float3((tn.x + _RIPBL_PrevProj.z) / _RIPBL_PrevProj.x * s.a,
                                          (tn.y + _RIPBL_PrevProj.w) / _RIPBL_PrevProj.y * s.a, -s.a);
                        float2 b = lerp(1.0 - f, f, o);
                        float w = (b.x * b.y + 0.01) * saturate(2.0 - 2.0 * abs(dot(T - Q, Nq)) / tol);
                        if (s.a <= 0.0) w = 0.0;     // sky, or never captured
                        sum += s.rgb * w;
                        wsum += w;
                    }
                }
            }
            result = float4(wsum > 1e-4 ? sum / wsum : float3(-1.0, 0.0, 0.0), z);
        }
        return result;
    }

    // ---------------- Pass 3 / 4: coarser levels ----------------
    // Radiance: the average of the block's known texels at about the depth of its nearest one, the texel that
    // fragMipNormal keeps for the geometry (the same choice: smallest depth, the first of equals), so the radiance
    // read at a level is that of the surface the search finds there. (A source of odd size: the block's texels
    // beyond its edge are read as the edge's own, counted once.)
    float4 fragMipColor(v2f i) : SV_Target
    {
        float2 k = floor(i.pos.xy) * 2.0;
        float2 last = floor(1.0 / _RIPBL_SrcSize.xy + 0.5) - 1.0;
        float4 c[4];
        float zNear = 1e30;
        [unroll]
        for (int t = 0; t < 4; t++)
        {
            c[t] = tex2Dlod(_RIPBL_Src, float4((min(k + float2(t & 1, t >> 1), last) + 0.5) * _RIPBL_SrcSize.xy, 0, 0));
            zNear = min(zNear, c[t].a);
        }
        float3 sum = 0.0;
        float n = 0.0;
        [unroll]
        for (int u = 0; u < 4; u++)
        {
            bool inside = all(k + float2(u & 1, u >> 1) <= last);      // (an edge's own texel counts once)
            if (inside && c[u].r >= 0.0 && abs(c[u].a - zNear) < 0.05 * zNear)
            {
                sum += c[u].rgb;
                n += 1.0;
            }
        }
        return float4(n > 0.5 ? sum / n : float3(-1.0, 0.0, 0.0), zNear);
    }

    // Where in its block lies the level-0 texel whose normal and depth a texel of a coarser level holds, from the
    // length len of that normal as fragMipNormal codes it (1 + (8 y + x) / 64; a level-0 normal, of unit length,
    // gives 0). Shared by fragMipNormal, GeometryAt and FetchLastAt; exact for the 64 places.
    float2 PlaceInBlock(float len)
    {
        float idx = len > 0.5 ? max(floor((len - 1.0) * 64.0 + 0.5), 0.0) : 0.0;
        float y = floor(idx * 0.125);
        return float2(idx - 8.0 * y, y);
    }

    // The nearest of the four (smallest depth), so that a thin object in front is never lost at a coarser level.
    // Its normal's length carries where in the block its level-0 texel lies: 1 + (8 oy + ox) / 64 (ox, oy = 0..7),
    // so that GeometryAt places the point where it really is (a point placed at another texel of the block would
    // stand off its own surface: on a wall seen at a grazing angle, in front of the wall).
    float4 fragMipNormal(v2f i) : SV_Target
    {
        float2 k = floor(i.pos.xy) * 2.0;
        float child = floor(_RIPBL_Size0.x * _RIPBL_SrcSize.x + 0.5);      // a source texel's size in level-0 texels
        float2 last = floor(1.0 / _RIPBL_SrcSize.xy + 0.5) - 1.0;          // (a source of odd size: as in fragMipColor)
        float4 best = 0.0;
        float2 bestAt = 0.0;
        best.a = 1e30;
        [unroll]
        for (int t = 0; t < 4; t++)
        {
            float2 o = float2(t & 1, t >> 1);
            float4 c = tex2Dlod(_RIPBL_Src, float4((min(k + o, last) + 0.5) * _RIPBL_SrcSize.xy, 0, 0));
            float2 at = PlaceInBlock(length(c.xyz)) + o * child;
            if (c.a < best.a) { best = c; bestAt = at; }
        }
        float lenB = length(best.xyz);
        best.xyz = lenB > 0.5 ? best.xyz / lenB * (1.0 + (bestAt.y * 8.0 + bestAt.x) / 64.0) : best.xyz;
        return best;
    }

    // ---------------- Light on a surface, and its albedo ----------------
    // The game's deferred path keeps no albedo: it is worked out where the screen shows a face of the object, as
    // what that face sent to the camera last frame over the light it received.

    // The light on a surface with the view-space normal n out in the open, besides the direct light: the sky's
    // (SkyLight) on the part of its hemisphere above the horizon, mean (the average radiance of the surfaces on
    // screen, or of a zone's) times the intensity, as the game adds the bounce, on the part below
    float3 OpenLight(float3 n, float3 up, float3 mean)
    {
        float skyPart = 0.5 + 0.5 * dot(n, up);
        return SkyLight(mul((float3x3)_RIPBL_ToWorld, n)) * skyPart + _RIPBL_Apply.x * mean * (1.0 - skyPart);
    }

    // ---------------- What the screen does not show ----------------
    // One rule for every surface whose light the screen does not show: a building's faces behind the one seen, what a
    // ray through the sun's shadow map finds, the ground the search did not reach, a surface that was not on screen
    // last frame. (The hidden side of an object whose other side was on screen: HiddenSide.) It gets the light that
    // the shaded surfaces on screen around it that face the same way get (the table, passes 5 and 23), which holds
    // the sky, the bounce and the lamps, and sends it times its own albedo, plus the sun as far as it reaches it and
    // what a shadow lets through of it (Unseen). Whether it is in the sun is what the caller knows best:
    // the sun's shadow map, the point's own share right next to it, or else the table's.
    struct ScreenTable
    {
        float4 up, side, down;      // rgb = the light on the shaded surfaces facing that way, a = the share in the sun
                                    // of those turned towards it
        float3 albedo;              // the average albedo of the surfaces not facing up (the sunlit ones' first): the
                                    // facades', not the ground's (without the accumulation: of all the surfaces)
        float3 albedoUp;            // that of those facing up: the ground's, not the facades'
        float3 mean;                // their average radiance (the open light's below the horizon: OpenLight)
    };

    // The ambient occlusion's copy of the game's normals at the full-resolution pixel px (at the nearest edge off
    // the screen). The copy has the size of this effect's full resolution (GTAOBehaviour.UpdateGameNormals).
    float4 GameNormalsAt(float2 px)
    {
#if defined(SHADER_API_D3D11)
        return _GTAO_GameNormals.Load(int3(clamp(floor(px), 0.0, _RIPBL_Screen.zw - 1.0), 0));
#else
        return tex2Dlod(_GTAO_GameNormals, float4(px * _RIPBL_Screen.xy, 0, 0));
#endif
    }

    // Whether the game draws a tree at this pixel: the ambient occlusion's mask for trees (GTAO.shader, TreeMask,
    // here its middle), where the occlusion runs with a strength of its own for trees ("AO on trees" below 1:
    // _RIPBL_Trees). There the effect is off: a canopy is thousands of small planes, the costliest place to search.
    // The trace skips and marks the texel (BL_TREE_TEXEL), pass 10 hands the occlusion the game's ambient back,
    // pass 8 adds nothing. False elsewhere, and on every API but D3D11 (the trace has no sampler left for the mask):
    // then the trees take the effect.
    bool TreeAt(float2 px)
    {
        bool tree = false;
#if defined(SHADER_API_D3D11)
        [branch]
        if (_RIPBL_Trees > 0.5) tree = GameNormalsAt(px).a < _GTAO_Trees.y;
#endif
        return tree;
    }

    // Whether the game draws a tree at this pixel, where the trees take the effect ("AO on trees" at 1: _RIPBL_Trees
    // = -1, set where the occlusion copies the game's normals). The trace searches the screen there as elsewhere but
    // casts no rays through the sun's shadow map: over a forest these were nearly all the trees cost (in game, the
    // whole effect: 7.7 ms; 3.9 with "Sun's shadow map" off, 3.2 with the trees out as well). A known limit: against
    // the sun, seen from the street, the crowns come out darker than with the rays, which find the sunlit sides
    // turned away. False on every API but D3D11, as TreeAt.
    bool TreeNoRays(float2 px)
    {
        bool tree = false;
#if defined(SHADER_API_D3D11)
        [branch]
        if (_RIPBL_Trees < -0.5) tree = GameNormalsAt(px).a < _GTAO_Trees.y;
#endif
        return tree;
    }

    // ---------------- Pass 20: how deep the objects are ----------------
    // How far the surface seen by this texel goes on to its left and right on screen (the cameras have no roll: that
    // is its horizontal width). The depth is the width squared, in metres, from BL_THIN_MIN up to BL_THICKNESS: a person
    // is less deep than wide, what is as wide as a car is as deep as is assumed of anything (2 m). On each
    // side the march ends where what is seen lies behind the surface's tangent plane by more than BL_ROUND allows;
    // something in front of that plane does not end it. The distance reached is the one along the surface: a wall
    // seen at a grazing angle is narrow on screen only.
    // BL_THICKNESS stays for what faces up or down (a parapet or the top of a wall is the edge of something far
    // deeper), for trees (each leaf is narrow, the crown is not) and, where no mask tells the trees apart
    // (_RIPBL_Trees = 0), for everything.
    float4 fragDepths(v2f i) : SV_Target
    {
        float2 px = floor(i.pos.xy) * _RIPBL_Size0.zw + 0.5;
        float raw = RawDepthAt(px);
        float depth = BL_THICKNESS;
        [branch]
        if (abs(_RIPBL_Trees) > 0.5 && !IsSky(raw) && !TreeAt(px) && !TreeNoRays(px))
        {
            float z = LinearEyeDepth(raw);
            float3 P = ViewPos(px, z);
            float3 N = tex2Dlod(_RIPBL_Normal0, float4((floor(i.pos.xy) + 0.5) * _RIPBL_Size01.xy, 0, 0)).xyz;
            float gap = 0.1 + 0.002 * z;         // (grows with the distance as the errors of the depth and the normal do)
            // An object one or two pixels wide has no normal of its own in the depth (ReconstructNormal takes a pixel
            // of what is behind it): it is taken to face the camera. Told by its row of pixels, no three of which lie
            // on a line (in 1/z, straight on a plane).
            float iz = 1.0 / z;
            float l1 = InvEyeDepthAt(px - float2(1, 0)), l2 = InvEyeDepthAt(px - float2(2, 0));
            float r1 = InvEyeDepthAt(px + float2(1, 0)), r2 = InvEyeDepthAt(px + float2(2, 0));
            float bend = min(min(abs(2.0 * l1 - l2 - iz), abs(2.0 * r1 - r2 - iz)), abs(l1 + r1 - 2.0 * iz));
            bool thin = bend * z * z > gap;
            if (thin) N = normalize(-P);
            [branch]
            if (thin || abs(dot(N, _RIPBL_ToWorld[1].xyz)) < 0.7)
            {
                float pixelsPerM = _RIPBL_Grid.y / z;
                float width = 0.0;
                [unroll]
                for (int side = 0; side < 2; side++)
                {
                    float reach = 0.0;
                    float on = 0.0, past = 2.0;                  // metres: still the object, and past its edge
                    bool edge = false;
                    [unroll]
                    for (int k = 0; k < 7; k++)
                    {
                        // 0.125, 0.25, 0.5, 1, 2 m up to the first place beyond the edge, then halfway between the two
                        float m = edge ? 0.5 * (on + past) : min(0.125 * (float)(1 << k), 2.0);
                        float2 q = floor(px + float2((side == 0 ? m : -m) * pixelsPerM, 0.0)) + 0.5;
                        float along = m;
                        bool same = true;
                        // (beyond the edge of the screen: unknown, the object goes on)
                        if (q.x > 0.0 && q.x < _RIPBL_Screen.z)
                        {
                            float3 D = ViewPos(q, DepthAt(q)) - P;
                            float off = dot(D, N);
                            same = off >= -gap - BL_ROUND * m;
                            if (off < gap) along = max(m, length(D));
                        }
                        if (same) { on = m; reach = max(reach, along); }
                        else { past = m; edge = true; }
                    }
                    width += reach;
                }
                depth = clamp(width * width, max(BL_THIN_MIN, TexelSize(z)), BL_THICKNESS);
            }
        }
        return float4(depth, 0, 0, 0);
    }

    // The depth of the object that the full-resolution pixel sp shows (the top-left pixel of a level-0 block)
    float ObjectDepth(float2 sp)
    {
#if defined(SHADER_API_D3D11)
        return _RIPBL_Depths.Load(int3(floor((sp - 0.5) / _RIPBL_Size0.zw + 0.5), 0)).r;
#else
        return BL_THICKNESS;
#endif
    }

    // The table around the full-resolution pixel px (anywhere: off the screen, the nearest zone's)
    ScreenTable ReadTable(float2 px)
    {
        float2 zone = clamp(px * _RIPBL_Screen.xy * float2(BL_ZONES_X, BL_ZONES_Y), 0.5, float2(BL_ZONES_X, BL_ZONES_Y) - 0.5);
        float2 uv = zone / float2(6.0 * BL_ZONES_X, BL_ZONES_Y);
        ScreenTable t;
        t.up = tex2Dlod(_RIPBL_Zones, float4(uv, 0, 0));
        t.side = tex2Dlod(_RIPBL_Zones, float4(uv.x + 1.0 / 6.0, uv.y, 0, 0));
        t.down = tex2Dlod(_RIPBL_Zones, float4(uv.x + 2.0 / 6.0, uv.y, 0, 0));
        t.albedo = tex2Dlod(_RIPBL_Zones, float4(uv.x + 3.0 / 6.0, uv.y, 0, 0)).rgb;
        t.albedoUp = tex2Dlod(_RIPBL_Zones, float4(uv.x + 5.0 / 6.0, uv.y, 0, 0)).rgb;
        t.mean = tex2Dlod(_RIPBL_Zones, float4(uv.x + 4.0 / 6.0, uv.y, 0, 0)).rgb;
        return t;
    }

    // The table around sp into t, unless read already (read: whether it is): for a caller with several branches
    // that may each need it
    void TableOnce(inout ScreenTable t, inout bool read, float2 sp)
    {
        [branch]
        if (!read)
        {
            t = ReadTable(sp);
            read = true;
        }
    }

    // The table's entry for a surface with the (unit) view-space normal n
    float4 TableAt(ScreenTable t, float3 n, float3 up)
    {
        float ny = dot(n, up);
        return ny >= 0.0 ? lerp(t.side, t.up, ny) : lerp(t.side, t.down, -ny);
    }

    // What such a surface sends: sun = how much of the sun reaches it (in the sun or not, 0..1) x the cosine of
    // its normal with the sun's direction. The part of the sun that a shadow lets through (_RIPBL_Apply.y)
    // arrives in the shade as well, by that cosine: the table's light does not hold it (GatherTap).
    // part: the part of that light which arrives there (LightPart).
    float3 Unseen(ScreenTable t, float3 n, float3 up, float sun, float3 albedo, float part)
    {
        return albedo * (part * TableAt(t, n, up).rgb + (sun * (1.0 - _RIPBL_Apply.y) + _RIPBL_Apply.y * saturate(dot(n, _RIPBL_Sun.xyz))) * _RIPBL_SunLight.rgb);
    }

    // The part of the table's light in the shade and share in the sun that a surface the screen does not show gets,
    // dist metres from the point: here (the point's own: EnclosedPart) within BL_ENCLOSED, all of it by twice that.
    // The table holds what the surfaces on screen get, nearly all out in the open: without this a closed passage is
    // nearly as light as the facade outside to its far end. Where the sun's shadow map says what is in the sun, that
    // stands.
    float LightPart(float here, float dist)
    {
        return lerp(here, 1.0, saturate(dist / BL_ENCLOSED - 1.0));
    }

    // How much of the sun reaches a surface, 0..1, from its direct light (sunlight capped at the sun's own, so a
    // lamp counts as the sun up to the sun's light) over what the full sun would give it (sunHere, its cosine
    // times the sun's light): measured above what a shadow lets through (_RIPBL_Apply.y), which every
    // surface facing the sun gets (Unseen)
    float SunShare(float3 direct, float sunHere)
    {
        float ratio = sunHere > 1e-3 ? dot(min(direct, _RIPBL_SunLight.rgb), 1.0) / sunHere : 0.0;
        return saturate((ratio - _RIPBL_Apply.y) / max(1.0 - _RIPBL_Apply.y, 1e-3));
    }

    // This frame's direct light at the full-resolution pixel px (never negative: the buffer holds what the lights
    // added, and nothing has been taken from it yet)
    float3 DirectLight(float2 px)
    {
        return max(tex2Dlod(_RIPBL_Light, float4(px * _RIPBL_Screen.xy, 0, 0)).rgb, 0.0);
    }

    // LastAmbient: the ambient light and the bounce on the surface that the full-resolution pixel sp shows (depth z,
    // view-space normal n) when its radiance was captured last frame: what last frame's result left there (BounceAt),
    // read at the history texel nearest to where the point was, if that texel's own point (at the capture's depth)
    // lies on the point's surface, as pass 17 asks. Where the history holds no frame of this surface, without the
    // accumulation or without D3D11: the open light (OpenLight, with mean) and no bounce. Next to a strong bounce
    // that is too little light, so an albedo too high: the albedos depend on the accumulation being on.
    // Left out: the blurs after the accumulation, and the ambient occlusion's own result over that light (about 2%;
    // more on trees, whose albedo comes out too low by as much). On a tree, where the effect is off, the light is
    // the game's ambient by the game's own normal.
    // FetchLast makes the reads, FetchLastRaw the same without the test of the accumulation (for Gather, which tests
    // it once and asks for the reads of several points first), HeldLast says whether they are of the point's surface,
    // LastAmbientFrom does the rest.
    struct LastReads
    {
        float3 Q;           // the point in last frame's view space
        float2 k;           // the history texel nearest to where it was
        float4 h;           // that texel of the history (0 where it is not read: no frame held)
        float depth;        // the capture's depth at that texel last frame
        bool tree;          // the point is on a tree (TreeAt): the effect is off there, the rest is not read
        float3 ng;          // then the game's own normal there (world space, not normalised)
    };

    LastReads FetchLastRaw(float2 sp, float z)
    {
        LastReads l = (LastReads)0;
#if defined(SHADER_API_D3D11)
        // (as TreeAt, keeping the normal)
        [branch]
        if (_RIPBL_Trees > 0.5)
        {
            float4 game = GameNormalsAt(sp);
            l.tree = game.a < _GTAO_Trees.y;
            l.ng = game.rgb * 2.0 - 1.0;
        }
        [branch]
        if (!l.tree)
        {
            l.Q = mul(_RIPBL_ToPrev, float4(ViewPos(sp, z), 1.0)).xyz;
            float e = max(-l.Q.z, 1e-4);
            float2 ndc = float2(l.Q.x * _RIPBL_PrevProj.x / e - _RIPBL_PrevProj.z,
                                l.Q.y * _RIPBL_PrevProj.y / e - _RIPBL_PrevProj.w);
            l.k = floor(((ndc * 0.5 + 0.5) * _RIPBL_Screen.zw - 0.5) / _RIPBL_Size0.zw + 0.5);
            // (read at the nearest texel inside: HeldLast asks for k itself to be inside)
            int3 at = int3(clamp(l.k, 0.0, _RIPBL_Size0.xy - 1.0), 0);
            l.h = _RIPBL_HistoryTex.Load(at);
            l.depth = _RIPBL_PrevTex.Load(at).a;
        }
#endif
        return l;
    }

    // (nothing read without the accumulation: no frame held, so LastAmbientFrom gives the open light)
    LastReads FetchLast(float2 sp, float z)
    {
        LastReads l = (LastReads)0;
        [branch]
        if (_RIPBL_Temporal.x > 0.0) l = FetchLastRaw(sp, z);
        return l;
    }

    // Whether the history texel read holds the surface with the view-space normal n that the point lies on
    bool HeldLast(LastReads l, float3 n)
    {
        float e = -l.Q.z;
        bool inside = all(l.k >= 0.0) && all(l.k < _RIPBL_Size0.xy);
        bool held = false;
        [branch]
        if (l.h.a >= 1.0 && l.depth > 0.0 && e > 0.1 && inside)
        {
            // That texel's own point last frame, in last frame's view space (as pass 17 builds it)
            float2 tn = (l.k * _RIPBL_Size0.zw + 0.5) * _RIPBL_Screen.xy * 2.0 - 1.0;
            float3 T = float3((tn.x + _RIPBL_PrevProj.z) / _RIPBL_PrevProj.x * l.depth,
                              (tn.y + _RIPBL_PrevProj.w) / _RIPBL_PrevProj.y * l.depth, -l.depth);
            float3 Nq = mul((float3x3)_RIPBL_ToPrev, n);
            held = abs(dot(T - l.Q, Nq)) < TexelSize(e) + 0.002 * e;
        }
        return held;
    }

    // The full-resolution pixel that shows the view-space point Q (ViewPos inverted; Q in front of the camera)
    float2 PixelOf(float3 Q)
    {
        float2 ndc = float2(Q.x / (_RIPBL_Proj.x * -Q.z) - _RIPBL_Proj.z, Q.y / (_RIPBL_Proj.y * -Q.z) - _RIPBL_Proj.w);
        return (ndc * 0.5 + 0.5) * _RIPBL_Screen.zw;
    }

    // The part of its sky that the full-resolution pixel sp (depth z, view-space normal n) had last frame, as a share of
    // BL_ENCLOSED_SHARE: 1 = out in the open; unknown where it is not known (no accumulation, a surface new on screen)
    float SkyPart(float2 sp, float z, float3 n, float unknown)
    {
        LastReads l = FetchLast(sp, z);
        float part = unknown;
        [branch]
        if (HeldLast(l, n)) part = saturate(2.0 * frac(l.h.a) / BL_ENCLOSED_SHARE);
        return part;
    }

    // LightPart's "here" for the surfaces near the full-resolution pixel sp (depth z, view-space normal n): 1 out in
    // the open, less where the point's share of its sky last frame is under BL_ENCLOSED_SHARE. What faces down (a
    // vault, the underside of a balcony) has no sky of its own to tell: it is as enclosed as the ground below it, a
    // street, a pavement or whatever looks up there on screen; BL_ROOFED and up (LightPart) where the screen does not show it. A known
    // limit: where a zone shows nothing but the inside of a passage its light is brought down twice.
    float EnclosedPart(float2 sp, float z, float3 n, float3 up)
    {
        float down = saturate(-1.0 - 4.0 * dot(n, up));
        float part = 1.0;
        [branch]
        if (down < 1.0) part = SkyPart(sp, z, n, 1.0);
        [branch]
        if (down > 0.0 && _RIPBL_Temporal.x > 0.0)
        {
            // Straight down from the point, a place every BL_BELOW_STEP metres, each asked for the ground the screen
            // shows there: the one nearest to the vertical tells how far below it is, and the place that far below is
            // asked last
            float3 P = ViewPos(sp, z);
            float drop = 0.0;
            float4 ground = 0.0;        // normal and depth of the last ground found
            float2 below = 0.0;         // and its pixel
            float aside = 1e9;          // how far to the side it is, over how far below, squared
            [unroll]
            for (int i = 1; i <= 9; i++)
            {
                float3 X = P - up * (i < 9 ? BL_BELOW_STEP * i : drop);
                float2 q = X.z < -0.1 ? floor((PixelOf(X) - 0.5) / _RIPBL_Size0.zw + 0.5) : -1.0;
                float4 g = tex2Dlod(_RIPBL_Normal0, float4((q + 0.5) * _RIPBL_Size01.xy, 0, 0));
                float2 c = q * _RIPBL_Size0.zw + 0.5;
                float3 S = ViewPos(c, g.a) - P;
                float h = -dot(S, up);
                float side = dot(S, S) / max(h * h, 1e-4) - 1.0;
                [flatten]
                if (all(q >= 0.0) && all(q < _RIPBL_Size0.xy) && g.a < BL_SKY_DEPTH && dot(g.xyz, up) > 0.7 && h > 1.0 && side < aside)
                {
                    aside = side;
                    drop = h;
                    ground = g;
                    below = c;
                }
            }
            // (all of it up to half as far to the side as it is below, none from as far on)
            // (not found, or new on screen: taken to lie as far below as the camera, and from far up out in the
            // open again, as LightPart has it. A known limit: a balcony or a loggia's floor may lie in between)
            float roofed = LightPart(BL_ROOFED, dot(P, up));
            float belowPart = roofed;
            [branch]
            if (aside < 1.0) belowPart = lerp(roofed, SkyPart(below, ground.a, ground.xyz, roofed), saturate((1.0 - aside) / 0.75));
            part = lerp(part, belowPart, down);
        }
        return part;
    }

    float3 LastAmbientFrom(LastReads l, float3 n, float3 up, float3 mean)
    {
        // (one variable and one return: with a return in each branch FXC keeps what they leave unset alive through the trace)
        float3 result = 0.0;
        [branch]
        if (l.tree)
        {
            float len = length(l.ng);
            float3 ng = len > 0.1 ? l.ng / len : float3(0, 1, 0);
            float3 ambient = AmbientSH(ng);
            // (with the occlusion's "Normal-map relief in the ambient light", the mean on the leaf's two faces)
            result = _GTAO_FlatAmbient.w > 0.5 ? 0.5 * (ambient + AmbientSH(-ng)) : ambient;
        }
        else
        {
            [branch]
            if (HeldLast(l, n))
            {
                // As BounceAt reads a texel: the share is of the part of the hemisphere above the horizon.
                // The fade by last frame's depth, as it was applied.
                float free = max(0.5 + 0.5 * dot(n, up), 1e-3);
                float fade = 1.0 - saturate((-l.Q.z - _RIPBL_Apply.z) / (_RIPBL_Apply.w - _RIPBL_Apply.z));
                float openShare = OpenShare(saturate(2.0 * frac(l.h.a)), free);
                result = AmbientLeft(mul((float3x3)_RIPBL_ToWorld, n), free, fade, openShare)
                       + (_RIPBL_Apply.x * fade) * max(l.h.rgb, 0.0);
            }
            else result = OpenLight(n, up, mean);
        }
        return result;
    }

    float3 LastAmbient(float2 sp, float z, float3 n, float3 up, float3 mean)
    {
        return LastAmbientFrom(FetchLast(sp, z), n, up, mean);
    }

    // The light on that surface (LastAmbient's arguments): this frame's direct light at the pixel plus LastAmbient
    float3 LightOn(float2 sp, float z, float3 n, float3 up, float3 mean)
    {
        return DirectLight(sp) + LastAmbient(sp, z, n, up, mean);
    }

    // Radiance c over the light on it, scaled back to 1 above 1 keeping its hue (the albedo: fragAlbedo, GatherTap,
    // the trace)
    float3 AlbedoOf(float3 c, float3 light)
    {
        float3 albedo = max(c, 0.0) / max(light, 1e-4);
        return albedo / max(max(albedo.r, albedo.g), max(albedo.b, 1.0));
    }

    // ---------------- Passes 5 and 23: what the surfaces on screen send ----------------
    // Taps of level 2 (a texel of 4 x 4 of level 0: one surface's light, normal and depth). A tap counts for the
    // two directions its world normal lies between, up and upright or upright and down, by its height n.y (no
    // step as a surface turns), and is in the sun by SunShare of this frame's direct light over its area (a lamp's
    // light counts as the sun's up to the sun's own: at dusk a weak sun's share comes out too high). Its albedo is
    // read as AlbedoAt reads it; the average leans on the sunlit surfaces' (the light buffer holds nearly all their
    // light; where LastAmbient falls back on the open light, that leaves out what covers the sky in the shade).
    struct Gathered
    {
        float3 shadeUp, shadeSide, shadeDown;       // sums of the light in the shade, by direction (without the
                                                    // accumulation: of the radiance)
        float3 wShade, wLit, wFace;                 // x: up, y: upright, z: down
        float3 sum;
        float n;
        float4 albedoLit, albedoAll;                // the albedos of the surfaces not facing up, and their weight (Lit: each
                                                    // times its share in the sun)
        float4 albedoUp;                            // those of the surfaces facing up, and their weight
    };

    // What one tap reads: the level-2 texel's radiance, normal and depth, and the direct light over its area. The
    // reads do not wait for the test of the tap, and those of several taps are asked for together: with few pixels
    // to run, passes 5 and 23 cost the time of the reads one after the other.
    struct TapReads
    {
        float2 k2;
        float4 c, nz;
        float3 direct;      // the sum of the 16 reads
        float directMax;
        LastReads last;     // LastAmbient's reads at the level-0 texel whose depth and normal the tap holds
    };

    TapReads FetchTap(float2 origin, float2 extent, float count, float u, float v)
    {
        TapReads r;
        // (the level-2 texel k2 stands for the level-0 texel 4 k2, as every level halves the one before)
        r.k2 = floor((origin + extent * float2(u, v) / count) / _RIPBL_Size23.xy);
        float2 uv = (r.k2 + 0.5) * _RIPBL_Size23.xy;
        r.c = tex2Dlod(_RIPBL_Color2, float4(uv, 0, 0));
        r.nz = tex2Dlod(_RIPBL_Normal2, float4(uv, 0, 0));
        r.direct = 0.0;
        r.directMax = 0.0;
        r.last = (LastReads)0;
        return r;
    }

    // LastAmbient's reads (only with the accumulation on: see Gather)
    void FetchLastAt(inout TapReads r)
    {
        r.last = FetchLastRaw((r.k2 * 4.0 + PlaceInBlock(length(r.nz.xyz))) * _RIPBL_Size0.zw + 0.5, r.nz.a);
    }

    // The direct light over the tap's area, one read per level-0 texel (one read at its corner would take a sunlit
    // tap whose corner lies in a balcony's shadow for one in the shade)
    void FetchDirect(inout TapReads r)
    {
        [unroll]
        for (int d = 0; d < 16; d++)
        {
            float3 dl = DirectLight(min(r.k2 * 4.0 + float2(d & 3, d >> 2), _RIPBL_Size0.xy - 1.0) * _RIPBL_Size0.zw + 0.5);
            r.direct += dl;
            r.directMax = max(r.directMax, dot(min(dl, _RIPBL_SunLight.rgb), 1.0));
        }
    }

    void GatherTap(inout Gathered g, TapReads r, float3 up, float sunAll, float3 mean, bool wantLight)
    {
        float4 c = r.c;
        float4 nz = r.nz;
        nz.xyz = normalize(nz.xyz + 1e-6);
        [branch]
        if (c.r >= 0.0 && nz.a < BL_SKY_DEPTH)
        {
            float3 direct = r.direct * (1.0 / 16.0);
            float directMax = r.directMax;
            float cosSun = saturate(dot(nz.xyz, _RIPBL_Sun.xyz));
            float sunHere = cosSun * sunAll;
            float lit = SunShare(direct, sunHere);
            float ny = dot(nz.xyz, up);
            float3 w = float3(saturate(ny), 1.0 - abs(ny), saturate(-ny));
            // In the shade: only a tap that no sunlight reaches anywhere beyond what a shadow lets through
            // (_RIPBL_Apply.y; 1e-3 of the sun: only rounding passes), because a tap in the sun sends several times
            // what one in the shade does. The game lights each read by its own normal (normal maps), hence up to 0.25
            // more cosine than the tap's: without it a relief of a few degrees throws out all the shaded ground, which
            // faces the sun (a grazing sunlit read that slips in carries no more light than a shaded one). At night
            // every tap is in the shade, and the lamps' light is in the table's.
            float3 ws = directMax <= (_RIPBL_Apply.y * min(cosSun + 0.25, 1.0) + 1e-3) * sunAll ? w : 0.0;
            // The share in the sun among the surfaces turned towards it, by their cosine (the caller
            // multiplies by the surface's own cosine: a face turned away is not counted twice)
            g.wLit += w * (lit * cosSun);
            g.wFace += w * cosSun;
            g.sum += c.rgb;
            g.n += 1.0;
            [branch]
            if (wantLight)
            {
                float3 light = direct + LastAmbientFrom(r.last, nz.xyz, up, mean);
                float3 albedo = AlbedoOf(c.rgb, light);
                // Without the accumulation that light is a guess that knows nothing of what covers the sky: the
                // radiance, for the caller to divide by the average albedo
                float3 through = min(_RIPBL_Apply.y * cosSun * _RIPBL_SunLight.rgb, direct);
                light = _RIPBL_Temporal.x <= 0.0 ? max(c.rgb - albedo * through, 0.0) : light - through;
                // (without the accumulation one average for all, which takes the table's radiance back)
                float upward = saturate(4.0 * ny - 2.0);
                float4 rest = (_RIPBL_Temporal.x > 0.0 ? 1.0 - upward : 1.0) * float4(albedo, 1.0);
                g.albedoLit += lit * rest;
                g.albedoAll += rest;
                g.albedoUp += upward * float4(albedo, 1.0);
                g.shadeUp += ws.x * light;
                g.shadeSide += ws.y * light;
                g.shadeDown += ws.z * light;
                g.wShade += ws;
            }
        }
    }

    // count x count taps over the part of the screen from origin, extent wide (uv); mean: the open light's.
    // count is a multiple of 4: four taps of a row are read together, then added. wantLight = false: the caller uses
    // only the sum and the count of the taps.
    Gathered Gather(float2 origin, float2 extent, float count, float3 mean, bool wantLight)
    {
        Gathered g = (Gathered)0;
        float3 up = _RIPBL_ToWorld[1].xyz;
        float sunAll = dot(_RIPBL_SunLight.rgb, 1.0);
        [loop]
        for (float v = 0.5; v < count; v += 1.0)
        {
            [loop]
            for (float u = 0.5; u < count; u += 4.0)
            {
                TapReads r0 = FetchTap(origin, extent, count, u, v);
                TapReads r1 = FetchTap(origin, extent, count, u + 1.0, v);
                TapReads r2 = FetchTap(origin, extent, count, u + 2.0, v);
                TapReads r3 = FetchTap(origin, extent, count, u + 3.0, v);
                [branch]
                if (wantLight)
                {
                    FetchDirect(r0);
                    FetchDirect(r1);
                    FetchDirect(r2);
                    FetchDirect(r3);
                }
                [branch]
                if (wantLight && _RIPBL_Temporal.x > 0.0)
                {
                    FetchLastAt(r0);
                    FetchLastAt(r1);
                    FetchLastAt(r2);
                    FetchLastAt(r3);
                }
                GatherTap(g, r0, up, sunAll, mean, wantLight);
                GatherTap(g, r1, up, sunAll, mean, wantLight);
                GatherTap(g, r2, up, sunAll, mean, wantLight);
                GatherTap(g, r3, up, sunAll, mean, wantLight);
            }
        }
        return g;
    }

    // Pass 5: the whole screen's, into a 6x1 target (each texel goes through all the taps and keeps its part).
    // Texel 0: the average radiance of the known surfaces (16 x 16 taps of the coarsest level). Texels 1-3: the
    // table for surfaces facing up, upright and down: rgb = the average light on those in the shade, a = the
    // share in the sun of those turned towards it (by their cosine). Texel 4: the average albedo of those not facing up
    // (of all of them without the accumulation). Texel 5: that of the
    // surfaces facing up, for the ground out of view (a facade's albedo is no guide to the street's). A direction
    // that hardly any surface faces in the shade (often: down) takes the nearest that has some.
    float4 fragMean(v2f i) : SV_Target
    {
        float3 sum = 0.0;
        float n = 0.0;
        [unroll]
        for (float y = 0.5; y < 16.0; y += 1.0)
        {
            [unroll]
            for (float x = 0.5; x < 16.0; x += 1.0)
            {
                float4 c = tex2Dlod(_RIPBL_Color5, float4(float2(x, y) / 16.0, 0, 0));
                if (c.r >= 0.0 && c.a < BL_SKY_DEPTH)
                {
                    sum += c.rgb;
                    n += 1.0;
                }
            }
        }
        float3 mean = sum / max(n, 1.0);
        Gathered g = Gather(0.0, 1.0, 16.0, mean, true);
        // (a direction counts as held from the weight of two taps on)
        float3 held = step(2.0, g.wShade);
        // (sunlit albedos first, with the weight of two taps of all of these: no step as the sun sets)
        // (as the walls on screen fall below two taps, the ground's takes their place)
        float few = min(g.albedoAll.a, 2.0);
        float ground = min(g.albedoUp.a, 2.0 - few);
        float3 albedoMean = g.n < 1.0 ? 0.5
                          : (g.albedoLit.rgb + few * g.albedoAll.rgb / max(g.albedoAll.a, 1e-4) + ground * g.albedoUp.rgb / max(g.albedoUp.a, 1e-4))
                            / max(g.albedoLit.a + few + ground, 1e-4);
        float3 perLight = _RIPBL_Temporal.x > 0.0 ? 1.0 : 1.0 / max(albedoMean, 0.05);
        float3 shadeUp = g.shadeUp * perLight / max(g.wShade.x, 1e-4);
        float3 shadeSide = g.shadeSide * perLight / max(g.wShade.y, 1e-4);
        float3 shadeDown = g.shadeDown * perLight / max(g.wShade.z, 1e-4);
        // With no surface in the shade at all: the open light, with the average radiance on screen from below the horizon
        // (with no surface known at all, the average albedo under the sky)
        float3 below = n >= 1.0 ? mean : albedoMean * _RIPBL_Sky.rgb;
        float3 nearest = held.x >= held.z ? shadeUp : shadeDown;
        float3 up = _RIPBL_ToWorld[1].xyz;
        float3 upright = _RIPBL_ToWorld[0].xyz;     // the world's x direction, in view space
        shadeSide = held.y > 0.5 ? shadeSide
                  : (held.x + held.z > 0.5 ? nearest
                     : OpenLight(upright, up, below));
        shadeUp = held.x > 0.5 ? shadeUp
                : (held.y + held.z > 0.5 ? shadeSide : OpenLight(up, up, below));
        shadeDown = held.z > 0.5 ? shadeDown : (held.x + held.y > 0.5 ? shadeSide : OpenLight(-up, up, below));
        float litAll = dot(g.wLit, 1.0) / max(dot(g.wFace, 1.0), 1e-4);
        float3 litShare = g.wFace > 1e-4 ? g.wLit / max(g.wFace, 1e-4) : litAll;
        float texel = floor(i.pos.x);
        return texel < 0.5 ? float4(mean, 1.0)
             : texel < 1.5 ? float4(shadeUp, litShare.x)
             : texel < 2.5 ? float4(shadeSide, litShare.y)
             : texel < 3.5 ? float4(shadeDown, litShare.z)
             : texel < 4.5 ? float4(albedoMean, 1.0)
             : float4((g.albedoUp.rgb + 1e-3 * albedoMean) / (g.albedoUp.a + 1e-3), 1.0);
    }

    // Pass 23: the same for each of BL_ZONES_X x BL_ZONES_Y zones of the screen (8 x 8 taps each), into six tiles
    // side by side, each one zone per texel: up, upright, down (rgb = the light in the shade, a = the share in the
    // sun), the average albedo of what does not face up (of everything without the accumulation), the average
    // radiance, the average albedo of what faces up. The whole screen's values
    // (pass 5) count as BL_ZONE_PRIOR taps more. Read bilinear between the zones' centres (ReadTable).
    float4 fragZones(v2f i) : SV_Target
    {
        float2 cell = floor(i.pos.xy);
        float tile = floor(cell.x / BL_ZONES_X);
        float2 zone = float2(cell.x - tile * BL_ZONES_X, cell.y);
        float3 mean = tex2Dlod(_RIPBL_Mean, float4(0.5 / 6.0, 0.5, 0, 0)).rgb;
        float4 allUp = tex2Dlod(_RIPBL_Mean, float4(1.5 / 6.0, 0.5, 0, 0));
        float4 allSide = tex2Dlod(_RIPBL_Mean, float4(2.5 / 6.0, 0.5, 0, 0));
        float4 allDown = tex2Dlod(_RIPBL_Mean, float4(3.5 / 6.0, 0.5, 0, 0));
        float3 allAlbedoUp = tex2Dlod(_RIPBL_Mean, float4(5.5 / 6.0, 0.5, 0, 0)).rgb;
        float3 allAlbedo = tex2Dlod(_RIPBL_Mean, float4(4.5 / 6.0, 0.5, 0, 0)).rgb;
        float2 extent = 1.0 / float2(BL_ZONES_X, BL_ZONES_Y);
        // (tile 4 needs only the sum and the count)
        Gathered g = Gather(zone * extent, extent, 8.0, mean, abs(tile - 4.0) > 0.5);
        float k = BL_ZONE_PRIOR;
        float few = min(g.albedoAll.a, 2.0);
        float3 albedo = (g.albedoLit.rgb + few * g.albedoAll.rgb / max(g.albedoAll.a, 1e-4) + k * allAlbedo) / (g.albedoLit.a + few + k);
        float3 perLight = _RIPBL_Temporal.x > 0.0 ? 1.0 : 1.0 / max(albedo, 0.05);
        float4 result;
        [flatten]
        if (tile < 0.5)
            result = float4((g.shadeUp * perLight + k * allUp.rgb) / (g.wShade.x + k), (g.wLit.x + k * allUp.a) / (g.wFace.x + k));
        else if (tile < 1.5)
            result = float4((g.shadeSide * perLight + k * allSide.rgb) / (g.wShade.y + k), (g.wLit.y + k * allSide.a) / (g.wFace.y + k));
        else if (tile < 2.5)
            result = float4((g.shadeDown * perLight + k * allDown.rgb) / (g.wShade.z + k), (g.wLit.z + k * allDown.a) / (g.wFace.z + k));
        else if (tile < 3.5)
            result = float4(albedo, 1.0);
        else if (tile < 4.5)
            result = float4((g.sum + k * mean) / (g.n + k), 1.0);
        else
            // (without the accumulation the tables' light is a radiance over the average albedo: that one takes it back)
            result = float4(_RIPBL_Temporal.x > 0.0 ? (g.albedoUp.rgb + k * allAlbedoUp) / (g.albedoUp.a + k) : albedo, 1.0);
        return result;
    }

    // ---------------- Pass 6: trace ----------------

    // Two values inside 0..1 for the texel k, different in every texel and unlike its neighbours' (blue noise: what
    // it leaves behind is fine grain, which the blur removes; see _RIPBL_Noise). Read again further away
    // (BL_NOISE_SECOND, BL_NOISE_THIRD) they are two more, with nothing in common with the first.
    float2 Noise(float2 k)
    {
        // The texture holds whole numbers 0..255: moved to the middle of their steps, so that 0 and 255 stay apart
        // when a shift wraps them around
        return (tex2Dlod(_RIPBL_Noise, float4((k + 0.5) / BL_NOISE_SIZE, 0, 0)).rg * 255.0 + 0.5) / 256.0;
    }

    // Normal + depth of the level-L texel (L = 0..3) that contains the level-0 position tgt, and the
    // full-resolution pixel sp it stands for.
    float4 GeometryAt(float2 tgt, float L, out float2 sp)
    {
        // Exact powers of two (exp2 is not guaranteed exact)
        float f = 1.0;
        if (L > 0.5) f = 2.0;
        if (L > 1.5) f = 4.0;
        if (L > 2.5) f = 8.0;
        float2 kk = floor(tgt / f);
        float4 r;
        // Nested [branch]es: only one texture is read
        [branch]
        if (L < 0.5) r = tex2Dlod(_RIPBL_Normal0, float4((kk + 0.5) * _RIPBL_Size01.xy, 0, 0));
        else
        {
            [branch]
            if (L < 1.5) r = tex2Dlod(_RIPBL_Normal1, float4((kk + 0.5) * _RIPBL_Size01.zw, 0, 0));
            else
            {
                [branch]
                if (L < 2.5) r = tex2Dlod(_RIPBL_Normal2, float4((kk + 0.5) * _RIPBL_Size23.xy, 0, 0));
                else         r = tex2Dlod(_RIPBL_Normal3, float4((kk + 0.5) * _RIPBL_Size23.zw, 0, 0));
            }
        }
        // (where in the block the chosen level-0 texel lies: fragMipNormal; level 0 is its own texel, unit length)
        float2 at = 0.0;
        [branch]
        if (L > 0.5)
        {
            float len2 = dot(r.xyz, r.xyz);
            float inv = rsqrt(max(len2, 1e-12));
            at = PlaceInBlock(len2 * inv);
            r.xyz = len2 > 0.25 ? r.xyz * inv : r.xyz;
        }
        sp = (kk * f + at) * _RIPBL_Size0.zw + 0.5;
        return r;
    }

    // Radiance (r < 0: unknown) + depth of the level-L texel (L = 0..5) that contains the level-0 position tgt
    float4 RadianceLevel(float2 tgt, float L)
    {
        float4 r;
        [branch]
        if (L < 2.5)
        {
            [branch]
            if (L < 0.5) r = tex2Dlod(_RIPBL_Color0, float4((floor(tgt) + 0.5) * _RIPBL_Size01.xy, 0, 0));
            else
            {
                [branch]
                if (L < 1.5) r = tex2Dlod(_RIPBL_Color1, float4((floor(tgt * 0.5) + 0.5) * _RIPBL_Size01.zw, 0, 0));
                else         r = tex2Dlod(_RIPBL_Color2, float4((floor(tgt * 0.25) + 0.5) * _RIPBL_Size23.xy, 0, 0));
            }
        }
        else
        {
            [branch]
            if (L < 3.5) r = tex2Dlod(_RIPBL_Color3, float4((floor(tgt * 0.125) + 0.5) * _RIPBL_Size23.zw, 0, 0));
            else
            {
                [branch]
                if (L < 4.5) r = tex2Dlod(_RIPBL_Color4, float4((floor(tgt * 0.0625) + 0.5) * _RIPBL_Size45.xy, 0, 0));
                else         r = tex2Dlod(_RIPBL_Color5, float4((floor(tgt * 0.03125) + 0.5) * _RIPBL_Size45.zw, 0, 0));
            }
        }
        return r;
    }

    // The light that the side of an object the screen does not show sends towards the point, from the side it does
    // show (radiance c, read as for a surface facing the point: RadianceAt; view-space normal n; d = from the
    // object towards the point). The side shown sends its radiance into the half of the directions in front of it;
    // that half, projected on spherical harmonics of order 1, is 1/2 + 3/4 n.d (the projection of a step over a
    // hemisphere, not the clamped cosine of an irradiance). Evaluated towards the point it stands in for the side
    // that faces it: d faces away from n, so it gives between 0 (from n.d = -2/3 on) and half of c. Our own reading
    // of an idea of Pascal Gilcher's. It knows nothing of the sun on the hidden side: the trace asks the sun's shadow
    // map for it (Trace).
    // Against the path tracer it is closer than Unseen here (too bright on a shaded street), but too dark for a
    // building's other faces ("Real building shapes"): those keep Unseen.
    float3 HiddenSide(float3 c, float3 n, float3 d)
    {
        return c * max(0.5 + 0.75 * dot(n, d), 0.0);
    }

    // Radiance of the surface at the level-0 position tgt, whose own texel is at level lvl and depth z, averaged
    // over a texel as wide as the gap between the steps (level wide): a diffuse surface receives the light of
    // the whole area between two samples, not of one point of it. Where that wide texel belongs to another
    // surface (or is unknown) the sample's own texel is used. a = 1 when the radiance is known.
    float4 RadianceAt(float2 tgt, float lvl, float wide, float z)
    {
        float4 c = RadianceLevel(tgt, wide);
        [branch]
        if (wide > lvl + 0.5 && (c.r < 0.0 || abs(c.a - z) > 0.1 * z)) c = RadianceLevel(tgt, lvl);
        return float4(c.rgb, c.r >= 0.0 ? 1.0 : 0.0);
    }

    // The average albedo around for a surface with the (unit) view-space normal n
    float3 AverageAlbedo(ScreenTable t, float3 n, float3 up)
    {
        return dot(n, up) > 0.7 ? t.albedoUp : t.albedo;
    }

    // Whether c, a level-0 texel of last frame's radiance, holds the surface at depth z
    bool KnownAt(float4 c, float z)
    {
        return c.r >= 0.0 && abs(c.a - z) <= 0.1 * z;
    }

    // Pass 25: the albedo of the object each level-0 texel shows: what the texel sent last frame over the light on it
    // then (LightOn: AlbedoOf); a = 0 where the radiance is unknown. The texel holds the average of its block's pixels
    // at about its depth, the light is read at one pixel (the block's top-left): across the edge of a shadow the
    // albedo comes out too high or too low. (A pass of its own: the trace needs it in five places, one or more times a
    // texel, and it is a third of the code of the search's loop.)
    float4 fragAlbedo(v2f i) : SV_Target
    {
        float2 k = floor(i.pos.xy);
        float2 uv = (k + 0.5) * _RIPBL_Size01.xy;
        float4 nz = tex2Dlod(_RIPBL_Normal0, float4(uv, 0, 0));
        float4 result = 0.0;
        [branch]
        if (nz.a < BL_SKY_DEPTH)
        {
            float4 c = tex2Dlod(_RIPBL_Color0, float4(uv, 0, 0));
            [branch]
            if (KnownAt(c, nz.a))
            {
                float2 sp = k * _RIPBL_Size0.zw + 0.5;
                result = float4(AlbedoOf(c.rgb, LightOn(sp, nz.a, nz.xyz, _RIPBL_ToWorld[1].xyz, ReadTable(sp).mean)), 1.0);
            }
        }
        return result;
    }

    // Pass 25's texel for the full-resolution pixel sp (the top-left pixel of a level-0 block)
    float4 AlbedoTexel(float2 sp)
    {
#if defined(SHADER_API_D3D11)
        return _RIPBL_Albedo.Load(int3(floor((sp - 0.5) / _RIPBL_Size0.zw + 0.5), 0));
#else
        return 0.0;
#endif
    }

    // That object's albedo; where it is not known, the average of the surfaces around that face as it does (normal n)
    // (t: the table around sp)
    float3 AlbedoAt(float2 sp, float3 n, float3 up, ScreenTable t)
    {
        float4 a = AlbedoTexel(sp);
        return a.a > 0.5 ? a.rgb : AverageAlbedo(t, n, up);
    }

    // Horizon cosine of a sample S (relative to the point), as in the ambient occlusion: measured above the
    // tangent plane (the sample sits on a texel centre, slightly off the slice), unless the sample overhangs the
    // point from the other side.
    float HorizonCos(float3 S, float dist, float3 V, float3 N, float lowCos, float3 sd)
    {
        float c = dot(S, V) / dist;
        float3 T = S - V * (dot(S, N) / max(dot(N, V), 0.05));
        float cRef = dot(T, sd) > 0.0 ? dot(T, V) / max(length(T), 1e-5) : lowCos;
        return clamp(c - cRef + lowCos, -1.0, 1.0);
    }

    // Cosine-weighted share of the slice between the view direction and the angle h (the GTAO paper's closed
    // form, one side; h is negative on the other side and the result is positive on both)
    float ArcWeight(float h, float n, float cosN, float sinN)
    {
        return 0.25 * (cosN + 2.0 * h * sinN - cos(2.0 * h - n));
    }

    // The slice's hemisphere (the angles n - pi/2 .. n + pi/2 from the view direction) is cut into BL_SECTORS
    // sectors of equal cosine weight. SliceY = where the angle h falls, 0..1 from one tangent to the other;
    // sy = (the weight below the view direction, 1 / the total weight).
    float SliceY(float h, float n, float cosN, float sinN, float2 sy)
    {
        return saturate((sign(h) * ArcWeight(h, n, cosN, sinN) + sy.x) * sy.y);
    }

    // The sectors lo .. hi - 1 (whole numbers, 0 <= lo <= hi <= BL_SECTORS = 32)
    uint SectorBits(float lo, float hi)
    {
        uint count = (uint)(hi - lo);
        uint bits = count >= 32u ? 0xFFFFFFFFu : ((1u << count) - 1u);
        return lo >= 32.0 ? 0u : (bits << (uint)lo);
    }

    // The sectors between the slice positions ya and yb. Their ends are rounded with the pixel's own offset, so a
    // sector narrower than 1/32 still counts in the average of the neighbouring texels.
    uint SectorsBetween(float ya, float yb, float roundNoise)
    {
        return SectorBits(floor(min(ya, yb) * BL_SECTORS + roundNoise), floor(max(ya, yb) * BL_SECTORS + roundNoise));
    }

    // The sectors that a surface faded to w (0 .. 1: the end of the search radius) still covers: that part of the
    // 32, evenly spread (bit-reversed order), turned by the pixel's own offset fadeNoise (0 .. 1). The average over
    // the frames and the neighbours is w of each sector, in its own place. (Not pulled towards the tangent instead:
    // the lower part of the same wall is already there, and the upper part would send next to nothing.)
    uint FadeMask(float w, float fadeNoise)
    {
        uint mask = 0xFFFFFFFFu;
        [branch]
        if (w < 1.0)
        {
            float place = fadeNoise * 32.0;
            uint count = (uint)floor(max(w, 0.0) * 32.0 + frac(place));        // 0 .. 32
            uint turn = (uint)place & 31u;
            // Bit i is set where i, its 5 bits reversed, is below count
            uint less = 0u;
            less = (count & 1u) != 0u ? (0x0000FFFFu | less) : (0x0000FFFFu & less);
            less = (count & 2u) != 0u ? (0x00FF00FFu | less) : (0x00FF00FFu & less);
            less = (count & 4u) != 0u ? (0x0F0F0F0Fu | less) : (0x0F0F0F0Fu & less);
            less = (count & 8u) != 0u ? (0x33333333u | less) : (0x33333333u & less);
            less = (count & 16u) != 0u ? (0x55555555u | less) : (0x55555555u & less);
            mask = count >= 32u ? 0xFFFFFFFFu : (turn == 0u ? less : (less << turn) | (less >> (32u - turn)));
        }
        return mask;
    }

    float CountSectors(uint v)
    {
        v = v - ((v >> 1) & 0x55555555u);
        v = (v & 0x33333333u) + ((v >> 2) & 0x33333333u);
        v = (v + (v >> 4)) & 0x0F0F0F0Fu;
        return (float)((v * 0x01010101u) >> 24);
    }

    // The weight of the sectors v: kindWeight.x for each one above the world's horizon, .y for each one below
    float Weigh(uint v, uint ground, float2 kindWeight)
    {
        return CountSectors(v & ~ground) * kindWeight.x + CountSectors(v & ground) * kindWeight.y;
    }

    // The angle, from the view direction, of a place in the sectors v (count of them, at least one): "at"
    // (0 .. count) counts across those sectors alone, its whole part the sector and its fraction the place in it.
    // With a noise for "at" every part of v is taken as often as it weighs, but for the two ends of the slice:
    // a sector's ends are the masks' own, shifted by roundNoise, so the first sector is cut short at its tangent
    // and a strip as wide beyond the last belongs to none. The angle of the place is found by halving the slice,
    // then along a straight line between the last two ends: within a hundredth of a sector, so next to nothing
    // outside v is ever taken.
    float SectorAngle(uint v, float count, float at, float roundNoise, float n, float cosN, float sinN, float2 sy)
    {
        float skip = min(floor(at), count - 1.0);
        float sector = 0.0;
        [unroll]
        for (int width = 16; width > 0; width /= 2)
        {
            float lower = CountSectors(v & ((1u << (uint)width) - 1u));
            if (skip >= lower)
            {
                skip -= lower;
                sector += width;
                v >>= (uint)width;
            }
        }
        float2 ends = saturate((sector + float2(0.0, 1.0) - roundNoise) / BL_SECTORS);
        float place = lerp(ends.x, ends.y, frac(at));
        float hLo = n - BL_HALF_PI, hHi = n + BL_HALF_PI;
        float yLo = 0.0, yHi = 1.0;
        [unroll]
        for (int halving = 0; halving < BL_SECTOR_HALVINGS; halving++)
        {
            float hMid = 0.5 * (hLo + hHi);
            float yMid = SliceY(hMid, n, cosN, sinN, sy);
            if (yMid < place)
            {
                hLo = hMid;
                yLo = yMid;
            }
            else
            {
                hHi = hMid;
                yHi = yMid;
            }
        }
        return lerp(hLo, hHi, saturate((place - yLo) / max(yHi - yLo, 1e-6)));
    }

    // ---- The sun's shadow map as a second view of the scene ----

    // The map in this frame's view space, as pass 14 wrote it: four texels for each cascade. 0, 1, 2: view space -> the
    // map's uv and depth; 3: xy = corner of its tile (uv), z = metres per texel, 0 = not usable, w = metres towards the
    // sun per unit of depth, with the sign of the platform's depth: nothing is assumed about it.
    // The four are 64 numbers. A trace that held them from its first ray to its last would need more registers than a
    // graphics card has for a texel (255 numbers on NVIDIA's) and would keep part of what it works with in memory, the
    // search on screen included. So whoever needs them reads them again and lets them go. row: any value, always the same
    // texel (one row, clamped); a loop gives its counter, so that the compiler cannot tell and read them once for all.
    float4 SunData(float x, float row)
    {
        return tex2Dlod(_RIPBL_SunData, float4((x + 0.5) / 17.0, row, 0, 0));
    }

    // False: the map was not drawn this frame (or there is no sun)
    bool SunMapDrawn()
    {
        return abs(SunData(16.0, 0.5).r - _RIPBL_SunRays.y) < 0.5;
    }

    // The map's depth in the texel that holds uv
    float SunMapAt(float2 uv)
    {
        return tex2Dlod(_RIPBL_SunMap, float4((floor(uv * _RIPBL_SunSize.xy) + 0.5) * _RIPBL_SunSize.zw, 0, 0)).r;
    }

    // Whether a cascade's tile (its texel 3 in SunData) holds the place s of the map (uv and depth), a texel of the copy
    // away from its edges
    bool InTile(float3 s, float4 tile)
    {
        float2 lo = tile.xy + _RIPBL_SunSize.zw;
        float2 hi = tile.xy + _RIPBL_SunRays.zw - _RIPBL_SunSize.zw;
        return s.x > lo.x && s.y > lo.y && s.x < hi.x && s.y < hi.y && s.z > 0.0 && s.z < 1.0;
    }

    // The sun's view above the view-space point Q, or above a place just clear of the surface there: BL_SUN_CLEAR and two
    // of the map's texels along its normal n (0: Q itself). gap = how far towards the sun the first surface the sun sees
    // is (m; positive: that place is in its shadow). The answer: metres per texel of the map there, 0 = the map does not
    // hold that place (nothing is known: as if lit, with nothing below). The cascade is the first whose tile holds it, not
    // the one the game would shade it with: towards the corners of a tile the game may have left out what casts no
    // shadow into that cascade's part of the view, and there the sky stays open, as without the map.
    // row: SunData's.
    float SunAt(float3 Q, float3 n, float row, out float gap)
    {
        float3 place = 0.0;
        float depthScale = 0.0;
        float texel = 0.0;
        [unroll]
        for (int c = 0; c < 4; c++)
        {
            float4 tile = SunData(4.0 * c + 3.0, row);
            float4 q = float4(Q + n * (BL_SUN_CLEAR + 2.0 * tile.z), 1.0);
            float3 s = float3(dot(SunData(4.0 * c, row), q), dot(SunData(4.0 * c + 1.0, row), q), dot(SunData(4.0 * c + 2.0, row), q));
            [flatten]
            if (texel <= 0.0 && tile.z > 0.0 && InTile(s, tile))
            {
                place = s;
                depthScale = tile.w;
                texel = tile.z;
            }
        }
        gap = texel > 0.0 ? (SunMapAt(place.xy) - place.z) * depthScale : -1e5;
        return texel;
    }

    // SunAt for a caller inside the search: the cascades one after the other, up to the first that holds the place (the
    // same answer; one cascade's four texels read where the first holds it, not sixteen)
    float SunAtFirst(float3 Q, float3 n, float row, out float gap)
    {
        float3 place = 0.0;
        float depthScale = 0.0;
        float texel = 0.0;
        [loop]
        for (float c = 0.0; c < 4.0; c += 1.0)
        {
            float4 tile = SunData(4.0 * c + 3.0, row);
            float4 q = float4(Q + n * (BL_SUN_CLEAR + 2.0 * tile.z), 1.0);
            float3 s = float3(dot(SunData(4.0 * c, row), q), dot(SunData(4.0 * c + 1.0, row), q), dot(SunData(4.0 * c + 2.0, row), q));
            if (tile.z > 0.0 && InTile(s, tile))
            {
                place = s;
                depthScale = tile.w;
                texel = tile.z;
                break;
            }
        }
        gap = texel > 0.0 ? (SunMapAt(place.xy) - place.z) * depthScale : -1e5;
        return texel;
    }

    // A ray from the point P (normal N, texelP = the map's texel there) along D through the sun's shadow map, up to
    // maxDist. a = 1 when something stops it, xyz = that surface's view-space normal, hitT = how far along the ray
    // it is, sunCos = the cosine of that normal with the sun's direction where the map shows the surface lit (0 in
    // the shade). Seen from the sun the map is a sheet: its place along the sun's direction is the position's + gap.
    // The ray is stopped where it goes from one side of the sheet to the other while the sheet is the same surface on
    // both sides of the crossing; where the sheet jumps the ray has only crossed the side of a shadow in the air.
    // The map's texels make steps of a sloping surface: once the crossing is closed in on, its two sides are a texel
    // or two apart and the margin (BL_SUN_CLEAR + two texels) is what a step may measure, so a surface counts as one
    // up to a slope of about 2 + 0.1 m / texel (with texels of 0.14 m: level ground under a sun higher than 20
    // degrees, a wall that faces a sun lower than 70). A steeper sheet is taken for a jump and the ray goes on: the
    // sky stays open, as without the map.
    // What stops the ray counts in full up to maxDist. A caller that takes no surface nearer than minHit gets -D as
    // the normal and 0 as sunCos for one (a = 1 and hitT as always; the slope's four reads of the map are saved).
    // row: SunData's.
    float4 SunRay(float3 P, float3 N, float3 D, float maxDist, float minHit, float texelP, float row,
                  out float hitT, out float sunCos)
    {
        float4 result = float4(0, 0, 0, 0);
        hitT = 0.0;
        sunCos = 0.0;
        float rise = dot(D, N);
        // The first sample is clear of the point's own surface, whatever the map's texels make of it
        float t0 = (BL_SUN_CLEAR + 2.0 * texelP) / max(rise, 0.1);
        [branch]
        if (rise > 0.1 && t0 < maxDist)
        {
            float3 L = _RIPBL_Sun.xyz;
            float along = dot(D, L);
            float across = sqrt(saturate(1.0 - along * along));     // metres across the sun's direction per metre of ray
            // The ray in each cascade: its place there at t metres is from + by * t (uv and depth)
            // and the stretch of the ray that lies inside its tile (InTile's box), from span.x to span.y metres (none:
            // x > y), worked out once: a turn of the loop below then asks two numbers per cascade instead of the box
            float3 from[4], by[4];
            float2 span[4], scale[4];       // scale: the tile's z and w
            float2 inside = 0.5 * _RIPBL_SunRays.zw - _RIPBL_SunSize.zw;
            [unroll]
            for (int c = 0; c < 4; c++)
            {
                float4 u = SunData(4.0 * c, row), v = SunData(4.0 * c + 1.0, row), w = SunData(4.0 * c + 2.0, row);
                from[c] = float3(dot(u, float4(P, 1.0)), dot(v, float4(P, 1.0)), dot(w, float4(P, 1.0)));
                by[c] = float3(dot(u.xyz, D), dot(v.xyz, D), dot(w.xyz, D));
                float4 tile = SunData(4.0 * c + 3.0, row);
                float2 centre = tile.xy + 0.5 * _RIPBL_SunRays.zw;
                float3 lo = float3(centre - inside, 0.0), hi = float3(centre + inside, 1.0);
                float3 per = 1.0 / (abs(by[c]) < 1e-12 ? 1e-12 : by[c]);
                float3 t1 = (lo - from[c]) * per, t2 = (hi - from[c]) * per;
                float3 enter = min(t1, t2), leave = max(t1, t2);
                span[c] = tile.z > 0.0 ? float2(max(enter.x, max(enter.y, enter.z)), min(leave.x, min(leave.y, leave.z)))
                                       : float2(1.0, -1.0);
                scale[c] = tile.zw;
            }
            float perStep = 1.0 / _RIPBL_SunLight.w;
            // One loop reads the map in one place, for the steps along the ray and for the halvings that close in on a
            // crossing: neighbouring texels run together, and each would wait for the others' halvings in a loop of
            // their own. x = how far along the ray, y = gap, z = texel (SunAt's):
            float3 a = 0.0;         // the last place on the near side
            float3 b = 0.0;         // while a crossing is closed in on: the nearest place found on its far side
            float3 stepped = 0.0;   // and where the step that crossed ended
            float cascadeB = 0.0;   // (b's cascade)
            float halvings = 0.0;   // how many are left
            float j = 0.0;          // the step (0: the first sample)
            bool done = false;
            [loop]
            for (float turn = 0.0; turn < (_RIPBL_SunLight.w + 1.0) * (BL_SUN_HALVINGS + 1); turn += 1.0)
            {
                if (done || j > _RIPBL_SunLight.w) break;
                bool closing = halvings > 0.0;
                float f = j * perStep;
                float t = closing ? 0.5 * (a.x + b.x) : t0 + (maxDist - t0) * f * sqrt(f);
                // SunAt at P + D * t
                float3 place = 0.0;
                float3 here = float3(t, -1e5, 0.0);
                float depthScale = 0.0;
                float cascade = 0.0;
                [unroll]
                for (int m = 3; m >= 0; m--)        // (the first that holds it: the last to be written)
                {
                    [flatten]
                    if (t > span[m].x && t < span[m].y)
                    {
                        place = from[m] + by[m] * t;
                        here.z = scale[m].x;
                        depthScale = scale[m].y;
                        cascade = m;
                    }
                }
                if (here.z > 0.0) here.y = (SunMapAt(place.xy) - place.z) * depthScale;
                // On the other side of the sheet: from now on, or still, between a and here; else a comes up to here
                bool crossed = j > 0.5 && (here.y > 0.0) != (a.y > 0.0);
                if (!closing && crossed) stepped = here;
                if (crossed)
                {
                    b = here;
                    cascadeB = cascade;
                }
                else a = here;
                halvings = closing ? halvings - 1.0 : (crossed ? BL_SUN_HALVINGS : 0.0);
                if (halvings < 0.5)
                {
                    if (closing)
                    {
                        // Closed in on (to 1/64 of the step): the same surface on both sides? (A side the map does not
                        // hold has its sheet 100 km down: never the same surface.)
                        done = abs((a.x - b.x) * along + a.y - b.y)
                               <= BL_SUN_SLOPE * (b.x - a.x) * across + BL_SUN_CLEAR + 2.0 * max(a.z, b.z);
                        if (!done) a = stepped;
                    }
                    j += 1.0;
                }
            }
            [branch]
            if (done)
            {
                // From the shaded side: the underside of what casts the shadow, in the shade; its normal is taken to
                // face the ray. From the lit side: the sunlit sheet itself, with the slope it has around the crossing
                // as its normal (along two axes across the sun's direction, on each the gentler of the two sides: the
                // other may lie across an edge of the sheet; three texels each way: nearer, the map's own steps make
                // the cosine of a sunlit wall too large).
                float3 normal = -D;
                [branch]
                if (a.y <= 0.0 && b.x >= minHit)
                {
                    // (All in b's cascade: a place it does not hold counts as the map's edge, 100 km down.)
                    float3 e1 = normalize(cross(L, abs(L.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0)));
                    float3 e2 = cross(L, e1);
                    float d = 3.0 * b.z;
                    float4 u = SunData(4.0 * cascadeB, row), v = SunData(4.0 * cascadeB + 1.0, row), w = SunData(4.0 * cascadeB + 2.0, row);
                    float4 tileB = SunData(4.0 * cascadeB + 3.0, row);
                    float4 Q = float4(P + D * b.x, 1.0);
                    float3 at = float3(dot(u, Q), dot(v, Q), dot(w, Q));
                    float3 along1 = d * float3(dot(u.xyz, e1), dot(v.xyz, e1), dot(w.xyz, e1));
                    float3 along2 = d * float3(dot(u.xyz, e2), dot(v.xyz, e2), dot(w.xyz, e2));
                    float4 around;              // the gaps at + e1, + e2, - e1, - e2
                    [unroll]
                    for (int k = 0; k < 4; k++)
                    {
                        float3 q = at + (k < 2 ? 1.0 : -1.0) * (k == 0 || k == 2 ? along1 : along2);
                        around[k] = InTile(q, tileB) ? (SunMapAt(q.xy) - q.z) * tileB.w : -1e5;
                    }
                    float2 ahead = around.xy - b.y;
                    float2 behind = b.y - around.zw;
                    float2 slope = clamp(lerp(ahead, behind, step(abs(behind), abs(ahead))) / d, -4.0, 4.0);
                    normal = normalize(L - slope.x * e1 - slope.y * e2);
                    sunCos = dot(normal, L);
                }
                result = float4(normal, 1.0);
                hitT = b.x;
            }
        }
        return result;
    }

    // The albedo of a surface Q that a ray through the sun's shadow map found (around: its zone's table). Where the
    // screen shows something at that place, or in front of it by no more than radius, the search's in metres
    // (with the buildings' shapes: by no more than the building shown there
    // is deep, where that is known), that is most often another face of the same object, and its albedo is taken,
    // unless only one of the two faces up (a street behind the facade shown there, a wall behind a street): there, as
    // elsewhere, the average around it.
    float3 FoundAlbedo(float3 Q, bool facesUp, ScreenTable around, float2 div, float radius, float3 up)
    {
        float3 albedo = facesUp ? around.albedoUp : around.albedo;
        [branch]
        if (-Q.z > 0.1)
        {
            float2 tgtQ = PixelOf(Q) / div;
            [branch]
            if (tgtQ.x >= 0.0 && tgtQ.y >= 0.0 && tgtQ.x < _RIPBL_Size0.x && tgtQ.y < _RIPBL_Size0.y)
            {
                float2 spQ;
                float4 gQ = GeometryAt(tgtQ, 0.0, spQ);
                float margin = TexelSize(gQ.a) + 0.02 * gQ.a;
                float reach = gQ.a + radius;
                [branch]
                if (_RIPBL_Sun.w > 0.0)
                {
                    float end = tex2Dlod(_RIPBL_Back, float4(((spQ - 0.5) / div + 0.5) * _RIPBL_Size01.xy, 0, 0)).a;
                    if (end > 0.0) reach = end + margin + BL_SHAPE_SKIN;      // (the building may stand that far outside)
                }
                [branch]
                if (gQ.a < -Q.z + margin && -Q.z < reach)
                {
                    [branch]
                    if (facesUp == (dot(gQ.xyz, up) > 0.7)) albedo = AlbedoAt(spQ, gQ.xyz, up, around);
                }
            }
        }
        return albedo;
    }

    // One slice of the search: the plane through the view direction and a screen direction
    struct Slice
    {
        float2 dir;             // the screen direction
        float3 orthoDir;        // that direction in view space, at right angles to the view direction
        float cosN, n, sinN;    // the angle of the normal projected into the slice, from the view direction
        float2 sy;              // SliceY's two constants
        float sectorWeight;     // what one sector of this slice weighs in the pixel's total (before Trace's kindScale)
        float tilt;             // the angle of the world's up direction in the slice, from the projected normal
        uint ground;            // the sectors that look below the world's horizon
    };

    Slice SliceAt(float s, float slices, float dirNoise, float roundNoise, float2 px, float z, float3 P, float3 V, float3 N, float3 up)
    {
        float phi = (s + dirNoise) * UNITY_PI / slices;
        float2 dir = float2(cos(phi), sin(phi));
        // The slices are to be evenly spread around the view direction. Around the pixel on screen is the same only at
        // the centre of the image: elsewhere the perspective stretches the screen away from the centre. This takes the
        // even direction around V to the screen (exact: the smallest turn that takes the camera's axis to V, then the
        // projection). The sign: the axes of the pixels against those of the view.
        float2 vs = V.xy * sign(_RIPBL_Proj.xy);
        dir = normalize(dir + vs * (dot(dir, vs) / (V.z * (1.0 + V.z))));

        // View-space direction matching the screen offset, and the normal projected into the slice
        float3 dirV = ViewPos(px + dir * (_RIPBL_Size0.zw / _RIPBL_Size0.z), z) - P;
        float3 orthoDir = dirV - dot(dirV, V) * V;
        float3 axis = normalize(cross(orthoDir, V));
        float3 projN = N - axis * dot(N, axis);
        float projLen = length(projN);
        float cosN = saturate(dot(projN, V) / max(projLen, 1e-5));
        float n = sign(dot(orthoDir, projN)) * acos(cosN);
        float sinN = sin(n);

        // 32 sectors of equal weight; one sector of this slice weighs sectorWeight in the pixel's total (Trace
        // then scales it by the sector's kind)
        float2 sy = float2(ArcWeight(n - BL_HALF_PI, n, cosN, sinN), 1.0 / max(cosN + n * sinN, 1e-5));
        float sectorWeight = projLen / (sy.y * BL_SECTORS);

        // The sectors that look below the world's horizon are at one end of the slice: nothing found there
        // means ground that the screen does not show, not sky
        float tilt = atan2(dot(normalize(orthoDir), up), dot(V, up)) - n;
        tilt -= 2.0 * UNITY_PI * floor((tilt + UNITY_PI) / (2.0 * UNITY_PI));     // -pi .. pi
        float groundFrom = tilt >= 0.0 ? 0.0 : SliceY(n + BL_HALF_PI + tilt, n, cosN, sinN, sy);
        float groundTo = tilt >= 0.0 ? SliceY(n - BL_HALF_PI + tilt, n, cosN, sinN, sy) : 1.0;
        uint ground = SectorBits(floor(groundFrom * BL_SECTORS + roundNoise), floor(groundTo * BL_SECTORS + roundNoise));

        Slice sl;
        sl.dir = dir;
        sl.orthoDir = orthoDir;
        sl.cosN = cosN;
        sl.n = n;
        sl.sinN = sinN;
        sl.sy = sy;
        sl.sectorWeight = sectorWeight;
        sl.tilt = tilt;
        sl.ground = ground;
        return sl;
    }

    // The normal that the hemisphere of the level-0 texel k is searched around. The depth gives the normal of the
    // flat faces a model is made of (N): on the inside of an arch or on a column each face would have its own light, a
    // step at every edge. The models' smooth normals are in the game's normal buffer, with the normal maps on top; the
    // mean over the texel's block leaves most of that relief out. Taken from it: the turn away from N, cut to 25
    // degrees (enough for a curve of 8 sides or more; beyond that it is a box shaded as if it were round). Left out:
    // pixels turned more than 45 degrees away (another surface's) and trees (the game bends
    // the normals of their leaves upwards).
    // Everything that asks whether two points lie on one surface keeps N.
    float3 SmoothNormal(float2 k, float3 N)
    {
        float3 result = N;
#if defined(SHADER_API_D3D11)
        [branch]
        if (_RIPBL_GameNormals > 0.5)
        {
            float3 Nw = mul((float3x3)_RIPBL_ToWorld, N);
            float2 div = _RIPBL_Size0.zw;
            float2 stride = max(div * 0.25, 1.0);      // 4 x 4 pixels of the block (all of them up to a block of 4 x 4)
            float3 sum = 0.0;
            [loop]
            for (float y = 0.0; y < div.y; y += stride.y)
            {
                [loop]
                for (float x = 0.0; x < div.x; x += stride.x)
                {
                    float4 game = GameNormalsAt(k * div + float2(x, y) + 0.5);
                    float3 ng = game.rgb * 2.0 - 1.0;
                    float len = length(ng);
                    bool tree = abs(_RIPBL_Trees) > 0.5 && game.a < _GTAO_Trees.y;
                    if (!tree && len > 0.1 && dot(ng, Nw) > 0.7 * len) sum += ng / len;
                }
            }
            float along = dot(sum, Nw);
            [branch]
            if (along > 0.0)
            {
                float3 turn = sum / along - Nw;       // at right angles to Nw, as long as the tangent of the angle
                turn *= min(1.0, BL_SMOOTH_TAN / max(length(turn), 1e-4));
                result = normalize(mul(Nw + turn, (float3x3)_RIPBL_ToWorld));      // (a rotation: its transpose turns back)
            }
        }
#endif
        return result;
    }

    // withSun: a constant of the entry point (pass 6: false, pass 16: true), so pass 6 holds none of the sun's map
    float4 Trace(v2f i, bool withSun)
    {
        float2 k = floor(i.pos.xy);
        float4 nz = tex2Dlod(_RIPBL_Normal0, float4((k + 0.5) * _RIPBL_Size01.xy, 0, 0));
        float z = nz.a;
        // (the first two returns: also pass 24's, which keeps these texels from getting here; the same tests in both)
        if (z > _RIPBL_Apply.w) return float4(0, 0, 0, 1);      // the sky, or beyond the fade: no work

        float2 div = _RIPBL_Size0.zw;
        float2 px = k * div + 0.5;
        if (TreeAt(px)) return float4(0, 0, 0, BL_TREE_TEXEL);      // a tree: the effect is off there (TreeAt)
        float3 P = ViewPos(px, z);
        float3 N = nz.xyz;                      // of the flat face the texel lies on
        float3 Ns = SmoothNormal(k, N);         // of the curved surface that face stands for: the hemisphere searched
        float3 V = normalize(-P);
        float3 up = _RIPBL_ToWorld[1].xyz;      // the world's up direction, in view space

        // World radius (grows with distance), and converted to level-0 texels
        float texelsPerM = _RIPBL_Grid.y / (z * div.x);
        float reach = _RIPBL_Radius.x + z * _RIPBL_Radius.y;
        float radiusT = reach * texelsPerM;
        if (radiusT < 1.5) return float4(0, 0, 0, 1);

        // Every texel has its own direction, step offset, roundings and value for the sun's rays, unlike its
        // neighbours'. A pattern repeated in every 4x4 block would make the light jump along straight lines through
        // the whole image; noise leaves fine grain, which the blur and the accumulation remove. With the accumulation
        // each value is shifted every frame, so a texel's frames add up to evenly spread directions and steps; values
        // read from the same place of the noise are shifted by different amounts (shifted alike, the same two would
        // meet in every frame).
        float2 noise = Noise(k);
        float2 noise2 = Noise(k + BL_NOISE_SECOND);
        float dirNoise = frac(noise.x + _RIPBL_Temporal.y);
        float stepNoise = frac(noise.y + _RIPBL_Temporal.z);
        float roundNoise = frac(noise2.x + _RIPBL_Temporal.w);
        // Fewer slices in the distance: the accuracy comes from the steps of a slice, more slices only smooth the
        // grain. The count falls from the quality level's to BL_FAR_SLICES while the radius shrinks from BL_FAR_FROM
        // to BL_FAR_TO of the screen's height (a 40 m radius under a 45 degree field of view: from about 200 m to
        // 500 m away); in between the noise settles the fraction.
        float slices = _RIPBL_Grid.z;
        float distant = saturate((BL_FAR_FROM - radiusT * _RIPBL_Size01.y) / (BL_FAR_FROM - BL_FAR_TO));
        slices = floor(lerp(slices, min(slices, BL_FAR_SLICES), distant) + frac(noise2.y + _RIPBL_Temporal.y + _RIPBL_Temporal.w));
        float steps = _RIPBL_Grid.w;
        float invSteps = 1.0 / steps;

        // The sun's shadow map, where it holds this point with texels small enough (not on trees: TreeNoRays)
        float sunTexel = 0.0;
        bool sunRays = false;
        [branch]
        if (withSun && !TreeNoRays(px))
        {
            float unusedGap;
            sunTexel = SunAt(P, 0.0, 0.5, unusedGap);
            sunRays = sunTexel > 0.0 && SunMapDrawn();
        }
        float sunNoise = 0.0;           // the rays' own value
        float hiddenNoise = 0.0;        // the choice's among the sides turned away (hiddenPick)
        [branch]
        if (sunRays)
        {
            float2 noise3 = Noise(k + BL_NOISE_THIRD);
            sunNoise = noise3.x;
            hiddenNoise = noise3.y;
        }

        // The share of the sun for this point alone, used in place of the zone's for a hidden side within BL_NEAR: its
        // direct light over what an unshadowed sun would give it (SunShare; at dusk a lamp's light passes for the
        // sun's). When the point looks away from the sun its own surface stands between the sun and what is in front
        // of it: no share.
        float sunHere = saturate(dot(N, _RIPBL_Sun.xyz)) * dot(_RIPBL_SunLight.rgb, 1.0);
        float litHere = SunShare(DirectLight(px), sunHere);

        // How enclosed the point is, for the surfaces near it that the screen does not show (LightPart)
        float partHere = EnclosedPart(px, z, N, up);

        // The weight of a sector by its kind, x: above the world's horizon, y: below. "Ground color light" leaves its
        // part of the light from under the horizon to the game's ground colour (BounceAt puts it in).
        float2 kindScale = float2(1.0, 1.0 - _RIPBL_GroundMix);

        // The height above the point of the lowest surface found so far that looks up (the point's own, if it
        // does): the ground, as far as this texel's search knows
        float groundHeight = dot(N, up) > 0.7 ? 0.0 : 1e9;
        float3 light = 0.0;
        float open = 0.0;        // sky left open by this search
        [loop]
        for (float s = 0.0; s < slices; s += 1.0)
        {
            Slice sl = SliceAt(s, slices, dirNoise, roundNoise, px, z, P, V, Ns, up);
            float2 dir = sl.dir;
            float3 orthoDir = sl.orthoDir;
            float cosN = sl.cosN, n = sl.n, sinN = sl.sinN;
            float2 sy = sl.sy;
            float tilt = sl.tilt;
            uint ground = sl.ground;
            // One sector's weight, by its kind (x: above the world's horizon, y: below)
            float2 kindWeight = sl.sectorWeight * kindScale;

            uint covered = 0u;
            // Which sectors a faded surface keeps
            float fadeNoise = frac(noise2.y + 0.7548777 * s + _RIPBL_Temporal.z + _RIPBL_Temporal.w);
            // A ground found by this slice's search, for the albedo of the ground it did not reach
            float2 groundPixel = 0.0;
            float groundZ = -1.0;       // its depth, -1 = none
            // The sample of a side turned away from the point that the sun's shadow map is asked about after the
            // search: the weight of all of the slice's, and of the one kept its pixel, normal + depth and radiance
            float hiddenWeight = 0.0;
            float hiddenPick = frac(hiddenNoise + 0.7548777 * s + _RIPBL_Temporal.z - _RIPBL_Temporal.w);
            float2 hiddenPixel = 0.0;
            float4 hiddenGeometry = 0.0;
            float3 hiddenRadiance = 0.0;
            [loop]
            for (int sideIndex = 0; sideIndex < 2; sideIndex++)
            {
                float side = sideIndex == 0 ? 1.0 : -1.0;
                float3 sd = side * orthoDir;
                float lowCos = -side * sinN;              // the tangent plane: cos(n + side * pi/2)
                float yT = sideIndex == 0 ? 1.0 : 0.0;    // the tangent's end of the slice
                // How far this side is searched, in texels: up to the radius or the edge of the image, whichever comes first.
                // All the steps fall on the image, and what it shows counts whole however far across the screen it is.
                float2 sdir = side * dir;
                float2 toEdge = (step(0.0, sdir) * _RIPBL_Size0.xy - sign(sdir) * (k + 0.5)) / max(abs(sdir), 1e-6);
                float sideT = min(radiusT, min(toEdge.x, toEdge.y));
                // The previous sample of the march (at first the point itself)
                float3 prevS = 0.0, prevN = N;
                float prevY = yT;
                bool prevSolid = true;
                float prevD = 0.0;            // how far along the march it is, in texels
                float3 prevLight = 0.0;       // what it sends to the point, if known
                bool prevLit = false;         // whether it is
                // The extra samples: with only the steps, a step could jump over a whole wall (the side of a passage
                // seen from its mouth is a few texels wide on screen) and leave its sectors open. Where a sample
                // leaves such sectors behind it, the place halfway to the previous one is sampled first, then that
                // sample again.
                float halfway = -1.0;         // where, while it is that sample's turn
                float extra = BL_BETWEEN;     // how many are left
                float j = 0.0;                // the step

                [loop]
                for (float turn = 0.0; turn < steps + 2.0 * BL_BETWEEN; turn += 1.0)
                {
                    if (j >= steps) break;
                    float t = (j + stepNoise) * invSteps;
                    float rt = sqrt(t);
                    // t^1.5: dense near the point, at least one texel further per step
                    float d = max(t * rt * sideT, j + 1.0);
                    bool between = halfway > 0.0;
                    if (between) d = halfway;
                    if (d > sideT) break;       // the steps left are all beyond it
                    float2 tgt = k + 0.5 + side * dir * d;
                    bool solid = false;
                    [branch]
                    if (tgt.x >= 0.0 && tgt.y >= 0.0 && tgt.x < _RIPBL_Size0.x && tgt.y < _RIPBL_Size0.y)
                    {
                        // Level of the geometry and of the radiance: texel as large as the gap to the next step
                        // (the geometry's levels keep the nearest of their texels: nothing in front is skipped), but
                        // never wider than half the distance: such a block lies wholly ahead of the point (one that
                        // held the point's own texel would find the point in front of itself and hide half the
                        // slice) and its nearest texel stays within 45 degrees of the slice.
                        float gap = between ? d - prevD : 1.5 * rt * sideT * invSteps;
                        float lx = min(gap, 0.5 * d);
                        float lvl = step(2.0, lx) + step(4.0, lx) + step(8.0, lx);
                        float wide = step(2.0, lx) + step(4.0, lx) + step(8.0, lx) + step(16.0, lx) + step(32.0, lx);
                        float2 sp;
                        float4 g = GeometryAt(tgt, lvl, sp);
                        [branch]
                        if (g.a < BL_SKY_DEPTH)
                        {
                            solid = true;
                            float3 X = ViewPos(sp, g.a);
                            float3 S = X - P;
                            float dist = max(length(S), 1e-5);
                            float cRaw = dot(S, V) / dist;
                            float c = max(HorizonCos(S, dist, V, Ns, lowCos, sd), lowCos);
                            float y = SliceY(side * acos(c), n, cosN, sinN, sy);
                            float facing = -dot(g.xyz, S);       // > 0: the sample's surface looks at the point
                            bool lit = false;                    // its light was read and it faces the point
                            // The albedo of the sample's object and the table around it, read once, only
                            // where a surface the screen does not show needs them
                            float3 albedo = 0.0;
                            bool albedoRead = false;
                            ScreenTable around = (ScreenTable)0;
                            bool aroundRead = false;
                            [branch]
                            if (c > lowCos)
                            {
                                // What the sample hides. On the same plane as the previous sample (a continuous
                                // surface): everything between the two directions. So also where the two surfaces
                                // look at each other, each in front of the other's plane (the two sides of an inner
                                // corner, the opposite walls of a passage), but where this sample's object is thinner
                                // than BL_THICKNESS (a person on the ground). Otherwise only what an object as deep
                                // along the camera ray as ObjectDepth says would hide: what is behind an object in
                                // front (the wall behind a car, the ground under a canopy) stays open.
                                float3 dS = S - prevS;
                                float lo = prevY;
                                float slack = 0.05 * length(dS) + TexelSize(g.a);
                                float beforePrev = dot(dS, prevN);         // how far in front of the previous one's plane
                                float prevBefore = -dot(dS, g.xyz);        // and that one of this sample's plane
                                bool joined = prevSolid && ((abs(beforePrev) <= slack && dot(prevN, g.xyz) > 0.9)
                                                            || (min(beforePrev, prevBefore) > slack && ObjectDepth(sp) > 0.99 * BL_THICKNESS));
                                [branch]
                                if (!joined)
                                {
                                    float3 Sb = S + X * (ObjectDepth(sp) / max(length(X), 1e-5));
                                    float cb = dot(Sb, V) / max(length(Sb), 1e-5) + (c - cRaw);
                                    lo = SliceY(side * acos(clamp(cb, lowCos, 1.0)), n, cosN, sinN, sy);
                                    // (the sectors between the previous sample and what this one hides, still open)
                                    [branch]
                                    if (prevSolid && !between && extra > 0.0 && d - prevD >= 2.0 && (lo - prevY) * side < 0.0
                                        && CountSectors(SectorBits(floor(min(prevY, lo) * BL_SECTORS + roundNoise),
                                                                   floor(max(prevY, lo) * BL_SECTORS + roundNoise)) & ~covered) >= BL_BETWEEN_SECTORS)
                                    {
                                        halfway = 0.5 * (prevD + d);
                                        extra -= 1.0;
                                        continue;
                                    }
                                }
                                // (nothing at the end of the radius)
                                float fade = saturate((1.0 - dist / reach) * _RIPBL_Radius.z);
                                uint sectors = SectorsBetween(lo, y, roundNoise) & FadeMask(fade, fadeNoise);
                                uint fresh = sectors & ~covered;
                                covered |= sectors;
                                [branch]
                                if (fresh != 0u)
                                {
                                    // Those sectors now show this sample's surface. Facing the point: its radiance
                                    // last frame, or Unseen if that is not known. Turned away, they show a side of
                                    // the same object that the screen does not: HiddenSide of the side shown if that
                                    // was on screen last frame, else Unseen.
                                    float w = Weigh(fresh, ground, kindWeight);
                                    float4 radiance = RadianceAt(tgt, lvl, wide, g.a);
                                    [branch]
                                    if (facing > 0.0)
                                    {
                                        [branch]
                                        if (radiance.a < 0.5)
                                        {
                                            // (its share of the sun from its direct light, as Gather reads it)
                                            TableOnce(around, aroundRead, sp);
                                            float cosSample = saturate(dot(g.xyz, _RIPBL_Sun.xyz));
                                            float sunSample = cosSample * dot(_RIPBL_SunLight.rgb, 1.0);
                                            float litSample = SunShare(DirectLight(sp), sunSample);
                                            radiance.rgb = Unseen(around, g.xyz, up, litSample * cosSample, AverageAlbedo(around, g.xyz, up), LightPart(partHere, dist));
                                        }
                                        // Joined to the previous sample, the sectors show the surface between the
                                        // two: the mean of their light (this sample's alone is the far end's)
                                        light += w * (joined && prevLit ? 0.5 * (radiance.rgb + prevLight) : radiance.rgb);
                                        prevLight = radiance.rgb;
                                        lit = true;
                                    }
                                    else
                                    {
                                        float3 faceN = S * (-1.0 / dist);
                                        [branch]
                                        if (radiance.a > 0.5)
                                        {
                                            light += w * HiddenSide(radiance.rgb, g.xyz, faceN);
                                            // Whether the sun reaches the side the point sees is asked after the
                                            // search, for one such sample of the slice, kept with the chance of its
                                            // part of the weight so far. One random value serves every choice: past
                                            // each it is stretched back to 0..1. (A place clear of the point's own
                                            // surface must lie before the sample, else the ray would not set out.)
                                            [branch]
                                            if (sunRays && w > 0.0 && BL_SUN_CLEAR + 2.0 * sunTexel < dot(S, N) * (1.0 - 1e-3))
                                            {
                                                hiddenWeight += w;
                                                float part = w / hiddenWeight;
                                                [branch]
                                                if (hiddenPick < part)
                                                {
                                                    hiddenPick /= part;
                                                    hiddenPixel = sp;
                                                    hiddenGeometry = g;
                                                    hiddenRadiance = radiance.rgb;
                                                }
                                                else hiddenPick = (hiddenPick - part) / max(1.0 - part, 1e-6);
                                            }
                                        }
                                        else
                                        {
                                            // Not on screen last frame either: Unseen, with the object's albedo, right
                                            // next to the point (BL_NEAR) in the sun as much as the point is
                                            TableOnce(around, aroundRead, sp);
                                            albedo = AlbedoAt(sp, g.xyz, up, around);
                                            albedoRead = true;
                                            float beside = saturate(2.0 - dist / BL_NEAR);
                                            float part = LightPart(partHere, dist);
                                            float sunShare = lerp(part * TableAt(around, faceN, up).a, litHere, beside);
                                            light += w * Unseen(around, faceN, up, sunShare * saturate(dot(faceN, _RIPBL_Sun.xyz)), albedo, part);
                                        }
                                    }
                                }
                                // Real building shapes: the sample's building goes on down to its far face,
                                // somewhere between the sample and the tangent (it is further along the sample's
                                // camera ray): no need to look for it once all of that is covered
                                [branch]
                                if (_RIPBL_Sun.w > 0.0 && (SectorsBetween(yT, y, roundNoise) & ~covered) != 0u)
                                {
                                    float4 back = tex2Dlod(_RIPBL_Back, float4(((sp - 0.5) / div + 0.5) * _RIPBL_Size01.xy, 0, 0));
                                    [branch]
                                    if (back.a > g.a)
                                    {
                                        float3 Sr = X * (back.a / g.a) - P;       // that face, on the sample's camera ray
                                        float cr = dot(Sr, V) / max(length(Sr), 1e-5) + (c - cRaw);
                                        float yr = SliceY(side * acos(clamp(cr, lowCos, 1.0)), n, cosN, sinN, sy);
                                        // The side of the building that the point sees there: the far face, if it
                                        // looks at the point (the floor added to the models has no normal: never). If
                                        // not, another side, which stands before the stretch of the camera ray inside
                                        // the building: taken as far as its nearest place (the far face may be 30 m
                                        // away and the side seen, a passage's wall, 3 m). That place also says how
                                        // much of the building the end of the radius leaves: the roof of a tall
                                        // building is further than its foot.
                                        bool farFace = dot(back.xyz, Sr) < 0.0;
                                        float3 run = Sr - S;
                                        float nearDist = length(S + run * saturate(-dot(S, run) / max(dot(run, run), 1e-8)));
                                        float sideDist = farFace ? length(Sr) : nearDist;
                                        float fadeR = saturate((1.0 - nearDist / reach) * _RIPBL_Radius.z);
                                        uint rest = SectorsBetween(yr, y, roundNoise) & FadeMask(fadeR, fadeNoise);
                                        uint freshRest = rest & ~covered;
                                        covered |= rest;
                                        [branch]
                                        if (freshRest != 0u)
                                        {
                                            // Unseen, with the albedo of the side the screen shows. A side other than
                                            // the far face is taken to face the point. Where the far face is turned
                                            // towards the sun and the sun's shadow map holds it, the map says whether
                                            // it is lit.
                                            float w = Weigh(freshRest, ground, kindWeight);
                                            float3 faceN = farFace ? back.xyz : Sr * (-1.0 / max(length(Sr), 1e-5));
                                            float part = LightPart(partHere, sideDist);
                                            // (as for a side turned away; else the walls beside a portico's vault
                                            // would have the sun of the street where the ground below is out of view)
                                            float beside = saturate(2.0 - sideDist / BL_NEAR);
                                            TableOnce(around, aroundRead, sp);
                                            float sunShare = lerp(part * TableAt(around, faceN, up).a, litHere, beside);
                                            float towardsSun = dot(back.xyz, _RIPBL_Sun.xyz);
                                            [branch]
                                            if (sunRays && farFace && towardsSun > 0.0)
                                            {
                                                // (clear of the face itself, as the rays start; the building drawn may
                                                // stand up to BL_SHAPE_SKIN outside its model's face: a shadow that
                                                // shallow, measured across the wall, is its own)
                                                float gapR;
                                                if (SunAtFirst(P + Sr, back.xyz, turn, gapR) > 0.0)
                                                    sunShare = gapR * towardsSun > BL_SHAPE_SKIN ? 0.0 : 1.0;
                                            }
                                            if (!albedoRead) albedo = AlbedoAt(sp, g.xyz, up, around);
                                            light += w * Unseen(around, faceN, up, sunShare * saturate(dot(faceN, _RIPBL_Sun.xyz)), albedo, part);
                                        }
                                    }
                                }
                            }
                            // The ground: a surface that looks up and is no higher than the lowest one found
                            // (but for BL_GROUND_STEP and a slope of BL_GROUND_RISE). A roof, or the top of an
                            // object, is not the ground: its albedo is not the albedo of the ground further on,
                            // and its height is not the level at which the sun's shadow map is asked about it.
                            [branch]
                            if (facing > 0.0 && dot(g.xyz, up) > 0.7)
                            {
                                float height = dot(S, up);
                                if (height <= groundHeight + BL_GROUND_STEP + BL_GROUND_RISE * dist)
                                {
                                    groundPixel = sp;
                                    groundZ = g.a;
                                }
                                groundHeight = min(groundHeight, height);
                            }
                            prevS = S;
                            prevN = g.xyz;
                            prevY = y;
                            prevLit = lit;
                        }
                    }
                    prevSolid = solid;       // the sky, or the edge of the screen, breaks the chain
                    prevD = d;
                    halfway = -1.0;
                    if (!between) j += 1.0;
                }

            }
            // The slice's rays through the sun's shadow map, cast by one loop, each texel its own one after the other: 0 =
            // to a side turned away from the point, 1 to 3 = to the open sky, 4 = below the horizon. (Neighbouring
            // texels run together: with a loop for each kind, each texel would wait at each for those that have one.)
            // 0: The sides turned away from the point: one ray for each slice asks the map about the sample kept, and
            // what the answer changes in that sample's light counts for the weight of them all. Over the frames and
            // the neighbours each side gets what a ray of its own would have given it; rays cast from within the
            // search cost most of the trace. (A frame's light can come out below zero: cut off, it would raise the
            // average.)
            // The side not shown may be in the sun when the side shown is not (the top of a balcony seen from below),
            // or the other way round. It lies before the sample on the ray from the point to it, within the object:
            // where something stops the ray no nearer than BL_THICKNESS before the sample, the ray has reached it.
            // - Stopped from above, that side is lit, by sunCos, if the ray stops no further than the sample (the map's
            //   margin allowed, along the ray); further on, a lit surface is something behind it.
            // - Stopped from below (a ray already in the shade, leaving through a lit side shown, BL_HIDDEN_MARGIN
            //   past the sample at most) it is in the shade: only the part a shadow lets through (_RIPBL_Apply.y), by
            //   the cosine of the normal taken there, which faces the ray (too much for a side turned from the sun,
            //   which gets none in the game). Known limits: so also where the map took a lit side not shown for a
            //   jump, or one step of the ray passed both the edge of a shadow in the air and that side.
            // - Where the ray says nothing (it does not set out, goes on, or is stopped nearer or behind), and on
            //   trees (the side of a leaf not shown is the same leaf), HiddenSide of the radiance stays as it is.
            // The sun on the side reached is that with the sample's albedo. The rest of its light is HiddenSide's of
            // what the side shown sent without its own sun: the level-0 texel at sp less the sun on it (where that
            // texel is not known: the radiance read, times the part of the light on it that is not the sun's). The sun
            // is read at sp alone, the texel is its block's average: across the edge of a shadow on the side shown,
            // some of its sun stays or too much goes.
            // 1 to 3: The sectors still open to the sky, in BL_SUN_ANGLES equal angles of the slice: one ray for each
            // angle that has any, and what stops the ray closes them. The ray is aimed into one of those open sectors,
            // each as often as the others (the noise picks which, and where in it): over the frames the open sectors
            // close as far as they truly are. (Aimed anywhere in its angle, it would be stopped by what the screen has
            // already found there, and close the open sky beside it.) The ray stays above the horizon: the first sky
            // sector may reach a little below it, where a ray would find the ground.
            // With one ray per slice (the option's lowest quality) the ray is aimed into the open sectors of the whole
            // slice and what stops it closes them all: the same over the frames, with more grain in each.
            // 4: The sectors below the horizon where the search found nothing (beyond the farthest ground found, hidden
            // behind something nearer, a wall whose foot is not in view): a ray into one of them, chosen alike. What
            // stops it (the sunlit facade across the street, out of view, or the sunlit street itself) is what those
            // sectors show. Where nothing does (ground in the shade, or sunlit by a sun lower than about 20 degrees,
            // too steep a sheet, or beyond the end of the ray: SunRay) they show the ground, after the loop; the map says whether the place where
            // the ray meets the level of the lowest ground found, a little above it, is in the sun. A known limit: the
            // lowest surface found may be a sill or a balcony, and that level is then in the air.
            uint lost = kindWeight.y > 0.0 ? ~covered & ground : 0u;    // (nothing to weigh at "Ground color light" 1)
            // Where the table is read for the ground: where the ray meets its level, else at the ground found, else at
            // the point; and how far that is (none found: not known, taken as right below the point)
            float2 groundAt = groundZ > 0.0 ? groundPixel : px;
            float groundDist = groundZ > 0.0 ? length(ViewPos(groundPixel, groundZ) - P) : 0.0;
            float mapShare = -1.0;      // the map's answer about it: 1 in the sun, 0 in the shade, -1 none
            [branch]
            if (sunRays)
            {
                // The sectors of each ray (one for 0); what a ray closes is its own sectors only, so the lists stand
                // from the start
                uint sky = ~(covered | ground);
                uint3 angles = uint3(sky, 0u, 0u);
                [branch]
                if (_RIPBL_SunRays.x > 1.5)
                {
                    float third = UNITY_PI / BL_SUN_ANGLES;
                    uint first = SectorBits(0.0, floor(SliceY(n - BL_HALF_PI + third, n, cosN, sinN, sy) * BL_SECTORS + roundNoise));
                    uint firstTwo = SectorBits(0.0, floor(SliceY(n - BL_HALF_PI + 2.0 * third, n, cosN, sinN, sy) * BL_SECTORS + roundNoise));
                    angles = uint3(sky & first, sky & firstTwo & ~first, sky & ~(first | firstTwo));
                }
                uint hidden = 0u;
                [branch]
                if (hiddenWeight > 0.0) hidden = TreeAt(hiddenPixel) || TreeNoRays(hiddenPixel) ? 0u : 1u;
                float3 sliceDir = normalize(orthoDir);
                uint below = lost;
                float hiddenSun = -1.0;     // the sun on the side turned away, as a cosine; -1: the ray says nothing
                [loop]
                for (float r = 0.0; r < 2.0 + BL_SUN_ANGLES; r += 1.0)
                {
                    // The first of the rays left
                    float kind = hidden != 0u ? 0.0 : angles.x != 0u ? 1.0 : angles.y != 0u ? 2.0 : angles.z != 0u ? 3.0 : 4.0;
                    uint set = kind < 0.5 ? hidden : kind < 1.5 ? angles.x : kind < 2.5 ? angles.y : kind < 3.5 ? angles.z : below;
                    if (set == 0u) break;
                    if (kind < 0.5) hidden = 0u;
                    else if (kind < 1.5) angles.x = 0u;
                    else if (kind < 2.5) angles.y = 0u;
                    else if (kind < 3.5) angles.z = 0u;
                    else below = 0u;

                    float count = CountSectors(set);
                    float3 D;
                    float maxDist = reach;
                    float nearest = 0.0;
                    float dist = 0.0;
                    [branch]
                    if (kind < 0.5)
                    {
                        float3 S = ViewPos(hiddenPixel, hiddenGeometry.a) - P;
                        dist = max(length(S), 1e-5);
                        D = S / dist;
                        maxDist = dist + BL_HIDDEN_MARGIN;
                        nearest = dist - BL_THICKNESS;
                    }
                    else
                    {
                        // (The ray's place among its sectors; R2 sequence. The place's shift over the frames is not the
                        // rounding's own: shifted alike, the place within a sector, which is counted from the rounded
                        // end, never moved)
                        float turnOf = kind < 3.5 ? kind - 1.0 + BL_SUN_ANGLES * s : BL_SUN_ANGLES * slices + s;
                        float place = frac(sunNoise + 0.7548777 * turnOf + _RIPBL_Temporal.y - _RIPBL_Temporal.w);
                        float h = SectorAngle(set, count, place * count, roundNoise, n, cosN, sinN, sy);
                        // Above the horizon, or below it (the rounded sector where the ground meets the horizon reaches
                        // a little to the other side)
                        if (kind < 3.5) h = clamp(h, n - BL_HALF_PI + max(tilt, 0.0), n + BL_HALF_PI + min(tilt, 0.0));
                        else h = tilt >= 0.0 ? min(h, n - BL_HALF_PI + tilt) : max(h, n + BL_HALF_PI + tilt);
                        D = V * cos(h) + sliceDir * sin(h);
                    }
                    float fall = dot(D, up);
                    if (kind > 3.5 && fall >= -1e-3) maxDist = 0.0;     // (level: it meets no ground, no ray)

                    float hitT, sunCos;
                    float4 stopped = SunRay(P, N, D, maxDist, nearest, sunTexel, r, hitT, sunCos);
                    [branch]
                    if (stopped.a > 0.5 && kind > 0.5)
                    {
                        // The surface found is not on the screen: Unseen, lit as the map shows it
                        float3 Q = P + D * hitT;
                        ScreenTable around = ReadTable(-Q.z > 0.1 ? PixelOf(Q) : px);
                        // (stopped from the shaded side, its normal is only the ray turned back: an underside or a wall)
                        float3 albedo = FoundAlbedo(Q, sunCos > 0.0 && dot(stopped.xyz, up) > 0.7, around, div, reach, up);
                        light += count * (kind < 3.5 ? kindWeight.x : kindWeight.y)
                                 * Unseen(around, stopped.xyz, up, sunCos, albedo, LightPart(partHere, hitT));
                        if (kind < 3.5) covered |= set;
                        else lost = 0u;
                    }
                    else if (stopped.a > 0.5)
                    {
                        if (hitT >= nearest && (sunCos <= 0.0 || hitT <= dist + (BL_SUN_CLEAR + 2.0 * sunTexel) / max(abs(dot(stopped.xyz, D)), 0.2)))
                            hiddenSun = _RIPBL_Apply.y * saturate(dot(stopped.xyz, _RIPBL_Sun.xyz)) + (1.0 - _RIPBL_Apply.y) * sunCos;
                    }
                    else if (kind > 3.5 && maxDist > 0.0 && groundHeight < -BL_SUN_CLEAR)
                    {
                        // Where the ray meets the level of the lowest ground found, if one was found below the point
                        groundDist = groundHeight / fall;
                        float3 Q = P + D * groundDist;
                        if (-Q.z > 0.1) groundAt = PixelOf(Q);
                        float gapQ;
                        if (SunAtFirst(Q, up, r, gapQ) > 0.0) mapShare = gapQ > 0.0 ? 0.0 : 1.0;
                    }
                }
                // What the side turned away sends (here and not in the loop, which would keep all of this for its rays)
                [branch]
                if (hiddenSun >= 0.0)
                {
                    // (AlbedoAt's albedo, with its reads kept for the rest of the light)
                    float2 sp = hiddenPixel;
                    float4 g = hiddenGeometry;
                    ScreenTable around = ReadTable(sp);
                    float4 c0 = RadianceLevel((sp - 0.5) / div + 0.5, 0.0);
                    float4 texel = AlbedoTexel(sp);
                    bool known = texel.a > 0.5;
                    float3 directSeen = DirectLight(sp);
                    float3 lightSeen = directSeen;
                    [branch]
                    if (!known) lightSeen += LastAmbient(sp, g.a, g.xyz, up, around.mean);
                    float3 albedo = known ? texel.rgb : AverageAlbedo(around, g.xyz, up);
                    float through = _RIPBL_Apply.y;
                    float cosSeen = saturate(dot(g.xyz, _RIPBL_Sun.xyz));
                    float litSeen = SunShare(directSeen, cosSeen * dot(_RIPBL_SunLight.rgb, 1.0));
                    float3 sunSeen = min(_RIPBL_SunLight.rgb * (cosSeen * (through + (1.0 - through) * litSeen)), directSeen);
                    float3 rest = known ? max(c0.rgb - albedo * sunSeen, 0.0)
                                        : hiddenRadiance * saturate(1.0 - sunSeen / max(lightSeen, 1e-4));
                    float3 towards = normalize(P - ViewPos(sp, g.a));
                    // (what the search added for these samples is HiddenSide of the radiance: the difference from it)
                    light += hiddenWeight * (HiddenSide(rest - hiddenRadiance, g.xyz, towards) + albedo * _RIPBL_SunLight.rgb * hiddenSun);
                }
            }
            // The ground the screen does not show, in the sectors below the horizon where neither the search nor the ray
            // found anything: Unseen, with the albedo of the ground this slice found, if any. Where the map did not say
            // whether it is in the sun, the table's share does. A known limit: where no ground was found (the street
            // below a facade close to the camera is out of view) groundAt is the point itself, and what looks up in its
            // zone may be only a sunlit sill: the street then counts as sunlit as the sill, and the wall above shows a
            // light patch.
            [branch]
            if (lost != 0u)
            {
                ScreenTable around = ReadTable(groundAt);
                float part = LightPart(partHere, groundDist);
                float sunShare = mapShare >= 0.0 ? mapShare : part * around.up.a;
                float3 albedo = groundZ > 0.0 ? AlbedoAt(groundPixel, up, up, around) : around.albedoUp;
                light += CountSectors(lost) * kindWeight.y * Unseen(around, up, up, sunShare * saturate(dot(up, _RIPBL_Sun.xyz)), albedo, part);
            }
            open += CountSectors(~(covered | ground)) * kindWeight.x;
        }
        // The share of the ambient light that still arrives: the open part of the hemisphere. Not clipped at 1: one
        // frame's slices may weigh more than the whole view, up to pi/2, and others less; only the average over the
        // frames is the share, which BounceAt then limits.
        // Written as a part of the sky this hemisphere holds, what lies above the world's horizon (half of it for a
        // wall): that is what the blurs and the accumulation may mix between surfaces turned a little differently
        // (as a part of the whole hemisphere it would step at every edge of an arch). Facing down there is next to no
        // sky, and a single sector would count many times over: hence the floor, which no light depends on (BounceAt
        // multiplies by that small part again).
        float freeS = max(0.5 + 0.5 * dot(Ns, up), 0.02);
        return float4(light / slices, open / (slices * freeS));
    }

    // ---------------- Pass 24: the texels the trace skips ----------------
    // Written before the trace on the texels that Trace leaves at once (the sky, beyond the fade, trees), with what it
    // would write there, and marked in the stencil of the same target: the stencil test takes them out before the trace's
    // pixels are grouped to run together. Left to the trace alone, a group (32 or 64 pixels) with a single texel to search
    // costs as much as a full one: in a forest the few gaps between the crowns cost as much as a whole screen.
    float4 fragSkip(v2f i) : SV_Target
    {
        float2 k = floor(i.pos.xy);
        float z = tex2Dlod(_RIPBL_Normal0, float4((k + 0.5) * _RIPBL_Size01.xy, 0, 0)).a;
        bool far = z > _RIPBL_Apply.w;
        bool skip = far || TreeAt(k * _RIPBL_Size0.zw + 0.5);
        clip(skip ? 1.0 : -1.0);
        return float4(0, 0, 0, far ? 1.0 : BL_TREE_TEXEL);
    }

    float4 fragTrace(v2f i) : SV_Target
    {
        return Trace(i, false);
    }

    float4 fragTraceSun(v2f i) : SV_Target
    {
        return Trace(i, true);
    }

    // ---------------- Pass 7 / 19: blur ----------------
    // Pass 7 is run twice (horizontal, vertical) for each blur; the steps and the weights are BounceLight.cs's
    // (Record). A neighbour counts only if it lies on the centre's tangent plane and faces the same way, so light
    // does not leak around edges and corners; a texel on a tree (BL_TREE_TEXEL) is neither blurred nor taken.
    // strength scales the neighbours' weights.
    float4 Blurred(v2f i, float strength)
    {
        float2 k = floor(i.pos.xy);
        float2 uv0 = (k + 0.5) * _RIPBL_Size01.xy;
        float4 centre = tex2Dlod(_RIPBL_Src, float4(uv0, 0, 0));
        float4 nz = tex2Dlod(_RIPBL_Normal0, float4(uv0, 0, 0));
        float z = nz.a;
        float4 result = centre;
        // (not the sky, not beyond the fade: nothing was traced there; not a tree, BL_TREE_TEXEL: kept as marked)
        [branch]
        if (z <= _RIPBL_Apply.w && strength > 0.0 && centre.a >= 0.0)
        {
            float2 div = _RIPBL_Size0.zw;
            float3 P = ViewPos(k * div + 0.5, z);
            float3 N = nz.xyz;
            float tol = TexelSize(z);
            float4 sum = centre;
            float wsum = 1.0;
            [unroll]
            for (int t = -2; t <= 2; t++)
            {
                float wk = strength * (abs(t) == 1 ? _RIPBL_Blur.z : _RIPBL_Blur.w);
                if (t != 0 && wk > 0.0)
                {
                    float2 q = k + _RIPBL_Blur.xy * t;
                    if (q.x >= 0.0 && q.y >= 0.0 && q.x < _RIPBL_Size0.x && q.y < _RIPBL_Size0.y)
                    {
                        float2 uv = (q + 0.5) * _RIPBL_Size01.xy;
                        float4 nq = tex2Dlod(_RIPBL_Normal0, float4(uv, 0, 0));
                        float3 dP = ViewPos(q * div + 0.5, nq.a) - P;
                        // The tolerance grows a little with the distance (about 2 degrees): on ground seen at a
                        // grazing angle the neighbours are far apart, and the normal comes from the depth
                        float w = wk * saturate(2.0 - 2.0 * abs(dot(dP, N)) / (tol + 0.03 * length(dP)))
                                     * step(BL_ONE_FACING, dot(N, nq.xyz));
                        float4 v = tex2Dlod(_RIPBL_Src, float4(uv, 0, 0));
                        if (v.a < 0.0) w = 0.0;     // a tree (BL_TREE_TEXEL)
                        sum += v * w;
                        wsum += w;
                    }
                }
            }
            result = sum / wsum;
        }
        return result;
    }

    float4 fragBlur(v2f i) : SV_Target
    {
        return Blurred(i, 1.0);
    }

    // Pass 19: the widest blur while the light accumulates over time. The frames a texel holds remove the grain
    // without spreading the light: the blur is at full strength on a texel that holds one frame (new on the screen,
    // uncovered, the accumulation paused) and falls to nothing at BL_DENOISE_FRAMES frames. _RIPBL_History already
    // holds this frame's count.
    float4 fragDenoise(v2f i) : SV_Target
    {
        float frames = floor(tex2Dlod(_RIPBL_History, float4((floor(i.pos.xy) + 0.5) * _RIPBL_Size01.xy, 0, 0)).a);
        return Blurred(i, saturate((BL_DENOISE_FRAMES - frames) / (BL_DENOISE_FRAMES - 1.0)));
    }

    // ---------------- Pass 17 / 18: accumulation over time ----------------
    // Pass 17: this frame's result (after the 4x4 blur) joins the average of the frames before, up to
    // 1 / _RIPBL_Temporal.x of them (C#: fewer while the camera moves). The point seen by this texel is moved to where
    // the previous frame's camera saw it (as pass 2 does for the radiance) and the history is read there, between
    // four texels. What keeps a trail from forming, and what is left of one:
    // - a texel of the history counts only if the surface the previous frame saw there (its depth is in the
    //   capture) is this point's surface, on its tangent plane; with nothing left the texel starts again from this
    //   frame alone;
    // - the share's history is kept within BL_SHARE_SLACK of the range of this frame's values on the texel and on
    //   eight neighbours of the same surface, so the shade of a car that has left drops at once. The neighbours are
    //   BL_SHARE_REACH texels away: with adjacent ones, which share the texel's noise after the first blur, the range
    //   cuts the history back to this frame's blotch. The slack grows as they get fewer, without limit with none: on
    //   what is one texel wide (a railing's bars, a lamp post) the range is little more than the texel's own noise;
    // - the light's history has no such limit: one blurred frame is blotchy and the neighbours are as wrong as the
    //   texel, so a range taken from them leaves blotches that boil. The price: light that has changed while the
    //   surface stayed is late by the frames held (behind a car that passes by, or where the camera's movement
    //   changes what the screen holds);
    // - a texel on a tree (BL_TREE_TEXEL) is written as 0 (no frame held: the history's readers leave it out) and is
    //   no neighbour for the share's range.
    // Written as rgb = light, a = frames held + share / 2 (32-bit float: both stay exact enough).
    float4 fragAccumulate(v2f i) : SV_Target
    {
        float2 k = floor(i.pos.xy);
        float2 uv0 = (k + 0.5) * _RIPBL_Size01.xy;
        float4 cur = tex2Dlod(_RIPBL_Src, float4(uv0, 0, 0));
        if (cur.a < 0.0) return 0.0;       // a tree (BL_TREE_TEXEL): no frame held
        float4 nz = tex2Dlod(_RIPBL_Normal0, float4(uv0, 0, 0));
        float z = nz.a;
        float frames = 1.0;
        [branch]
        if (z <= _RIPBL_Apply.w)       // not the sky, not beyond the fade (nothing was traced there)
        {
            float2 div = _RIPBL_Size0.zw;
            float3 P = ViewPos(k * div + 0.5, z);
            float3 N = nz.xyz;
            float3 Q = mul(_RIPBL_ToPrev, float4(P, 1.0)).xyz;
            float3 Nq = mul((float3x3)_RIPBL_ToPrev, N);
            float e = -Q.z;
            float4 hist = 0.0;
            float held = 0.0, wsum = 0.0;
            [branch]
            if (e > 0.1)
            {
                float2 ndc = float2(Q.x * _RIPBL_PrevProj.x / e - _RIPBL_PrevProj.z,
                                    Q.y * _RIPBL_PrevProj.y / e - _RIPBL_PrevProj.w);
                // Continuous texel coordinates in the history: texel t holds the full-resolution pixel t x div
                float2 c = ((ndc * 0.5 + 0.5) * _RIPBL_Screen.zw - 0.5) / div;
                float2 base = floor(c);
                float2 f = c - base;
                float tol = TexelSize(e) + 0.002 * e;
                [unroll]
                for (int t = 0; t < 4; t++)
                {
                    float2 o = float2(t & 1, t >> 1);
                    float2 tap = base + o;
                    if (tap.x >= 0.0 && tap.y >= 0.0 && tap.x < _RIPBL_Size0.x && tap.y < _RIPBL_Size0.y)
                    {
                        float2 uv = (tap + 0.5) * _RIPBL_Size01.xy;
                        float4 h = tex2Dlod(_RIPBL_History, float4(uv, 0, 0));
                        float depth = tex2Dlod(_RIPBL_Prev, float4(uv, 0, 0)).a;
                        // The history texel's own point, in the previous frame's view space
                        float2 tn = (tap * div + 0.5) * _RIPBL_Screen.xy * 2.0 - 1.0;
                        float3 T = float3((tn.x + _RIPBL_PrevProj.z) / _RIPBL_PrevProj.x * depth,
                                          (tn.y + _RIPBL_PrevProj.w) / _RIPBL_PrevProj.y * depth, -depth);
                        float n = floor(h.a);
                        float2 b = lerp(1.0 - f, f, o);
                        float w = b.x * b.y * saturate(2.0 - 2.0 * abs(dot(T - Q, Nq)) / tol);
                        if (depth <= 0.0 || n < 1.0) w = 0.0;     // sky, or nothing accumulated there
                        hist += float4(h.rgb, 2.0 * (h.a - n)) * w;
                        held += n * w;
                        wsum += w;
                    }
                }
            }
            [branch]
            if (wsum > 0.05)
            {
                hist /= wsum;
                float lo = cur.a, hi = cur.a;
                float same = 0.0;
                float tolN = TexelSize(z);
                [unroll]
                for (int j = 0; j < 9; j++)
                {
                    if (j != 4)
                    {
                        float2 q = clamp(k + (float2(j % 3, j / 3) - 1.0) * BL_SHARE_REACH, 0.0, _RIPBL_Size0.xy - 1.0);
                        float2 uv = (q + 0.5) * _RIPBL_Size01.xy;
                        float4 nq = tex2Dlod(_RIPBL_Normal0, float4(uv, 0, 0));
                        float3 dP = ViewPos(q * div + 0.5, nq.a) - P;
                        // The same surface as the blur means it (pass 7)
                        if (abs(dot(dP, N)) < 0.5 * (tolN + 0.03 * length(dP)) && dot(N, nq.xyz) > BL_ONE_FACING)
                        {
                            float v = tex2Dlod(_RIPBL_Src, float4(uv, 0, 0)).a;
                            [flatten]
                            if (v >= 0.0)       // not a tree (BL_TREE_TEXEL)
                            {
                                lo = min(lo, v);
                                hi = max(hi, v);
                                same += 1.0;
                            }
                        }
                    }
                }
                // Whole numbers on both sides: the alpha written below holds the count and the share together
                frames = min(floor(held / wsum + 0.5) + 1.0, floor(1.0 / _RIPBL_Temporal.x + 0.5));
                // (the slack is of the whole hemisphere, the share of its part above the horizon)
                float slack = BL_SHARE_SLACK * 64.0 / max(same * same, 0.01) / max(0.5 + 0.5 * dot(N, _RIPBL_ToWorld[1].xyz), 0.02);
                hist.a = clamp(hist.a, lo - slack, hi + slack);
                cur = lerp(hist, cur, 1.0 / frames);
            }
        }
        return float4(cur.rgb, frames + 0.5 * clamp(cur.a, 0.0, 1.99));
    }

    // Pass 18: the accumulated result as the passes after it read it (rgb = light, a = share). A texel that holds
    // no frame is a tree's (pass 17 counts at least this frame everywhere else): marked again (BL_TREE_TEXEL).
    float4 fragResolve(v2f i) : SV_Target
    {
        float4 acc = tex2Dlod(_RIPBL_Src, float4((floor(i.pos.xy) + 0.5) * _RIPBL_Size01.xy, 0, 0));
        return float4(acc.rgb, acc.a < 1.0 ? BL_TREE_TEXEL : 2.0 * frac(acc.a));
    }

    // ---------------- Pass 8 / 9: composite ----------------

    // Bounce light at the full-resolution pixel px: rgb = the light, in light-buffer units (the final pass multiplies
    // the light buffer by the albedo), a = the share of the ambient light that still arrives. Interpolated between
    // the four texels around the pixel, each weighted by how close the pixel is to that texel's surface (its
    // tangent plane) and by whether it faces the same way, so walls do not take the ground's light and back.
    // normal = the pixel's own view-space normal, from the depth (zero on the sky, beyond the fade and on a tree).
    // off = the effect is off at the pixel: on a tree (TreeAt), or where all four texels are on trees, none of
    // them searched (ground seen through a gap in a canopy); the result is then (0, 0, 0, 1), which the callers
    // replace with what "off" asks of each. sky = how much of the ambient light that the share multiplies is the
    // open sky's alone (SkyLight) instead of the game's own: such that share x lerp(game's, sky's, sky) is the
    // game's ambient where the effect is not applied and the trace's share of the sky's where it is, blended by
    // how much it is applied.
    float4 BounceAt(float2 px, bool forOcclusion, out float3 normal, out float sky, out bool off)
    {
        float4 result = float4(0, 0, 0, 1);
        normal = float3(0, 0, 0);
        sky = 0.0;
        off = false;
        float raw = RawDepthAt(px);
        [branch]
        if (!IsSky(raw))
        {
            float z = LinearEyeDepth(raw);
            float fade = 1.0 - saturate((z - _RIPBL_Apply.z) / (_RIPBL_Apply.w - _RIPBL_Apply.z));   // C# keeps w > z
            [branch]
            if (fade > 0.0)
            {
                // (a tree: the effect is off there, see TreeAt)
                off = TreeAt(px);
                [branch]
                if (off) return result;
                float2 div = _RIPBL_Size0.zw;
                float3 P = ViewPos(px, z);
                // The pixel's own normal. A texel's result is the pixel's if the pixel lies on the texel's plane and
                // faces the way the texel does. The plane alone is not enough where two surfaces meet: the underside
                // of a cornice, a few pixels high, lies within a texel's tolerance of the planes of the wall under it
                // and of the cornice's front, and would take the light found for those two.
                normal = ReconstructNormal(px, P, z);
                float3 upDir = _RIPBL_ToWorld[1].xyz;      // the world's up direction, in view space
                float tol = TexelSize(z);
                float2 c = (px - 0.5) / div;
                float2 base = floor(c);
                float2 f = c - base;
                float4 sum = 0.0;
                float wsum = 0.0;
                [unroll]
                for (int t = 0; t < 4; t++)
                {
                    float2 o = float2(t & 1, t >> 1);
                    float2 tap = min(base + o, _RIPBL_Size0.xy - 1.0);
                    float2 uv = (tap + 0.5) * _RIPBL_Size01.xy;
                    float4 nt = tex2Dlod(_RIPBL_Normal0, float4(uv, 0, 0));
                    float2 b = lerp(1.0 - f, f, o);
                    float same = saturate(2.0 - 2.0 * abs(dot(P - ViewPos(tap * div + 0.5, nt.a), nt.xyz)) / tol)
                                 * saturate((dot(normal, nt.xyz) - BL_SAME_FACING) / (BL_ONE_FACING - BL_SAME_FACING));
                    // The small constant keeps a plain interpolation where no texel matches (a face thinner than a
                    // texel that no texel stands on, the edge of a thin object: the light of what is next to it)
                    float w = (b.x * b.y + 0.01) * (same + 0.001);
                    float4 found = tex2Dlod(_RIPBL_GI, float4(uv, 0, 0));
                    // A texel on a tree (BL_TREE_TEXEL) was not searched: no weight. With the four on trees the effect
                    // is off here too.
                    if (found.a < 0.0) w = 0.0;
                    // (the texel's share is a part of the sky its own hemisphere holds: never more than all of it)
                    found.a = saturate(found.a);
                    sum += found * w;
                    wsum += w;
                }
                off = wsum <= 0.0;
                [branch]
                if (off) return result;
                sum /= wsum;
                // The part of the hemisphere above the world's horizon (OpenShare)
                float free = max(0.5 + 0.5 * dot(normal, upDir), 1e-3);
                // (Pass 10: the game's own normal's. The occlusion multiplies the share by SkyLight of that normal,
                // which takes the same part out; with the depth's normal the share would be off by the ratio of the
                // two wherever normal maps or smooth normals turn the surface, from a tenth to twice on leaves.)
                [branch]
                if (forOcclusion)
                {
                    float3 ng = GameNormalsAt(px).rgb * 2.0 - 1.0;
                    float lenG = length(ng);
                    free = max(0.5 + 0.5 * (lenG > 0.1 ? ng.y / lenG : 1.0), 1e-3);
                }
                float open = OpenShare(sum.a, free);
                // "Ground color light". The game lights a surface from below with one flat colour, its ambient on a
                // surface facing down, on the part of the hemisphere under the world's horizon (1 - free). SkyLight
                // leaves that out: here the light from below is the bounce found. The option, a control of look, hands
                // a part of it back to the game's colour: the trace has left that part of the bounce out (Trace,
                // kindScale), and the same part of the game's is put in here. It is flat: no search covers it.
                result = float4(sum.rgb * (_RIPBL_Apply.x * fade), 1.0 - (1.0 - open) * fade);
                [branch]
                if (_RIPBL_GroundMix > 0.0)
                    result.rgb += ((1.0 - free) * _RIPBL_GroundMix * fade) * AmbientSH(float3(0, -1, 0));
                // result.a = (1 - fade) + fade x open: the second term is the sky's part
                sky = result.a > 0.0 ? fade * open / result.a : 0.0;
            }
        }
        return result;
    }

    // Pass 8 (not run while the ambient occlusion applies the effect, pass 10): added to the light buffer (alpha,
    // the specular term, is left alone). The game's ambient light is replaced here by the share of it that still
    // arrives, the open sky's alone as far as BounceAt's sky says (less light, or more where the open sky
    // outweighs the game's colours): the final pass adds the whole ambient on top, so the sum written here can be
    // negative.
    float4 fragComposite(v2f i) : SV_Target
    {
        float3 normal;
        float sky;
        bool off;
        float4 bounce = BounceAt(i.pos.xy, false, normal, sky, off);
        // (off, on a tree: nothing added or taken away; bounce is 0, 0, 0, 1 and sky 0)
        [branch]
        if (bounce.a < 1.0 || sky > 0.0)
        {
            float3 nw = mul((float3x3)_RIPBL_ToWorld, normal);
            float len = length(nw);
            nw = len > 1e-4 ? nw / len : float3(0, 1, 0);
            // What stays is never less than 3% of the ambient (as in GTAO.shader). A known limit: the final pass adds
            // the ambient with the game's per-vertex normals, the one taken away here comes from the depth; where the
            // two differ (the edge of a thin object) the sum can end below zero, a dark outline.
            float3 ambient = AmbientSH(nw);
            bounce.rgb -= ambient - max(bounce.a * lerp(ambient, SkyLight(nw), sky), 0.03 * ambient);
        }
        return float4(bounce.rgb, 0);
    }

    // Pass 9: the light this effect adds drawn over the scene (what a white surface would receive: the bounce and,
    // with "Ground color light", the ground colour's part; the ambient light it takes away is not shown)
    float4 fragDebug(v2f i) : SV_Target
    {
        float3 normal;
        float sky;
        bool off;
        float4 bounce = BounceAt(i.pos.xy, false, normal, sky, off);
        return float4(off ? 0.0 : bounce.rgb, 1);      // (off, on a tree: nothing added)
    }

    // Pass 22: the scene as if every surface were the same plain grey: all the light that the final pass
    // multiplies the textures by (the light buffer as it reads it, with what this effect and the ambient occlusion
    // have added and taken away, and the game's ambient, which the final pass adds itself), on a surface that sends
    // half of it back. The normal comes from the depth, not from the game's own normals: no relief from the
    // textures (but see below). The sky stays as it is.
    float4 fragDebugLight(v2f i) : SV_Target
    {
        float raw = RawDepthAt(i.pos.xy);
        clip(IsSky(raw) ? -1.0 : 1.0);
        float z = LinearEyeDepth(raw);
        float3 nw = mul((float3x3)_RIPBL_ToWorld, ReconstructNormal(i.pos.xy, ViewPos(i.pos.xy, z), z));
        float len = length(nw);
        nw = len > 1e-4 ? nw / len : float3(0, 1, 0);
        // (With the ambient occlusion's "Normal-map relief in the ambient light" the final pass adds one colour instead,
        // and the light buffer holds the rest of the ambient, by the game's normals with the normal maps: exact then,
        // and with that relief.)
        float3 light = tex2Dlod(_RIPBL_LightAll, float4(i.pos.xy * _RIPBL_Screen.xy, 0, 0)).rgb
                     + (_GTAO_FlatAmbient.w > 0.5 ? _GTAO_FlatAmbient.rgb : AmbientSH(nw));
        return float4(max(light, 0.0) * (BL_DEBUG_GREY / BL_REFLECTANCE), 1);
    }

    // Pass 10: at full resolution, for the ambient occlusion in "ambient light only" mode (none of its debug views
    // on), which applies the whole effect in place of pass 8 (GTAO.shader, fragAmbientLegacy): rgb = the bounce, in
    // light-buffer units, a = the share of the ambient light that still arrives (1 where the bounce is not applied:
    // beyond the fade, the sky). GTAO.shader's pass 12 keeps ao x a x lerp(ambient, SkyLight, sky) and adds ao x rgb,
    // with sky = (a - 1 + b) / a and b this effect's distance fade, which it works out from the depth as here.
    // a = -1, rgb = 0: the effect is off here (on a tree, or with no searched texel around it: BounceAt). The occlusion
    // then works as without this effect: its own wide layer, on the game's ambient.
    float4 fragShare(v2f i) : SV_Target
    {
        float3 normal;
        float sky;
        bool off;
        float4 result = BounceAt(i.pos.xy, true, normal, sky, off);
        if (off) result = float4(0, 0, 0, -1);
        return result;
    }

    // ---------------- Pass 11 / 12 / 21: building shapes ----------------
    // The buildings' low-detail models (world space: Extras/BuildingShapes.cs) are drawn on the level-0 grid, both
    // sides of every face, twice. Pass 21 marks in the stencil the texels whose visible surface is itself a face of a
    // model: only that surface is known to be a building (without the mark a tree in a courtyard, or a car, would be
    // made as deep as the building behind it; what stands within ShapeSkin of a model's face, a tree against a wall,
    // still is). Pass 11 then keeps, on those texels and with the depth buffer, the nearest face behind the visible
    // surface. A back face (seen from inside): the building ends there. A front face: another model begins behind
    // this one, and nothing is known.
    // The clip position is computed here from this shader's own pixel convention (ViewPos), so the texel k of the
    // target looks along the same ray as in the other level-0 textures whatever way up the platform draws; which
    // winding the rasteriser then calls "front" is measured by pass 12, with a triangle known to face the camera.
    struct appdataShape { float4 vertex : POSITION; float4 color : COLOR; };
    struct v2fShape
    {
        float4 pos : SV_POSITION;
        float3 view : TEXCOORD0;
        float real : TEXCOORD1;     // 1 = a face of the model, 0 = the floor added to it (Extras/BuildingShapes.cs)
    };

    v2fShape ShapeVertex(float3 viewPos)
    {
        v2fShape o;
        o.view = viewPos;
        o.real = 1.0;
        float z = -viewPos.z;
        // ViewPos inverted: (ndc * z); then the level-0 texel k centred on the full-resolution pixel k * div + 0.5
        float2 h = float2(viewPos.x / _RIPBL_Proj.x - _RIPBL_Proj.z * z, viewPos.y / _RIPBL_Proj.y - _RIPBL_Proj.w * z);
        float2 scale = _RIPBL_Screen.zw * _RIPBL_Size01.xy / _RIPBL_Size0.zw;
        float2 offset = scale - 1.0 + (1.0 - 1.0 / _RIPBL_Size0.zw) * _RIPBL_Size01.xy;
        float2 xy = h * scale + offset * z;
    #if UNITY_UV_STARTS_AT_TOP
        xy.y = -xy.y;       // row 0 of the target is the top of the viewport
    #endif
        // Depth: BL_SHAPE_NEAR / z, in the platform's own range and direction
    #if defined(UNITY_REVERSED_Z)
        o.pos = float4(xy, BL_SHAPE_NEAR, z);
    #else
        o.pos = float4(xy, z - BL_SHAPE_NEAR * (1.0 - UNITY_NEAR_CLIP_VALUE), z);
    #endif
        return o;
    }

    v2fShape vertShape(appdataShape v)
    {
        v2fShape o = ShapeVertex(mul(_RIPBL_ToView, float4(v.vertex.xyz, 1.0)).xyz);
        o.real = v.color.r;
        return o;
    }

    // Pass 12's triangle is already in view space
    v2fShape vertFacing(appdata v)
    {
        return ShapeVertex(v.vertex.xyz);
    }

    // Whether the rasteriser's "front" is a face that looks at the camera (pass 12's answer)
    bool TowardsCamera(float facing)
    {
        return (facing > 0.0) == (tex2Dlod(_RIPBL_Facing, float4(0.5, 0.5, 0, 0)).r > 0.5);
    }

    // How far from the visible surface (depth front) a model's face that looks at the camera still is that surface:
    // the low-detail model is not exactly the drawn one, and at grazing angles the two can be a few texels apart
    float ShapeSkin(float front)
    {
        return BL_SHAPE_SKIN + 2.0 * TexelSize(front);
    }

    // Pass 21: kept (the pass writes the stencil, no colour) where a face of a model that looks at the camera is
    // the visible surface, and that surface is no further than the shapes are drawn. The sky: never.
    float4 fragShapeSkin(v2fShape i, fixed facing : VFACE) : SV_Target
    {
        float2 k = floor(i.pos.xy);
        float front = tex2Dlod(_RIPBL_Normal0, float4((k + 0.5) * _RIPBL_Size01.xy, 0, 0)).a;
        clip(TowardsCamera(facing) ? min(ShapeSkin(front) - abs(-i.view.z - front), _RIPBL_Sun.w - front) : -1.0);
        return float4(0, 0, 0, 0);
    }

    float4 fragFacing(v2fShape i, fixed facing : VFACE) : SV_Target
    {
        return facing > 0.0 ? 1.0 : 0.0;
    }

    float4 fragShape(v2fShape i, fixed facing : VFACE) : SV_Target
    {
        // The face's normal, pointing away from the camera: the outside of a face seen from inside. (Derivatives
        // first: they need the neighbouring pixels, before any of them is discarded.)
        float3 nb = cross(ddx(i.view), ddy(i.view));
        float len = length(nb);
        nb = len > 1e-12 ? nb / len : float3(0, 0, -1);
        if (dot(nb, i.view) < 0.0) nb = -nb;

        float2 k = floor(i.pos.xy);
        float front = tex2Dlod(_RIPBL_Normal0, float4((k + 0.5) * _RIPBL_Size01.xy, 0, 0)).a;
        float z = -i.view.z;
        // Discarded: a face in front of the visible surface, or that surface itself, and everything where the
        // visible surface is further than the shapes are drawn (a fixed distance: no block of the city switches
        // on or off as the camera moves). The sky: both. (A face seen from inside needs only a texel: it is where a
        // thin roof or canopy ends, not the surface again; taken for that, a canopy would be solid down to the
        // ground.) The added floor ends the building with no normal: it is no surface that anything sees.
        bool towards = TowardsCamera(facing);
        clip(min(z - front - (towards ? ShapeSkin(front) : TexelSize(front)), _RIPBL_Sun.w - front));
        return towards ? float4(0, 0, 0, 0) : float4(i.real > 0.5 ? nb : float3(0, 0, 0), z);
    }

    // ---------------- Pass 13 / 14 / 15: the sun's shadow map ----------------

    // Pass 13: the map's depths as they are, one texel of the game's map per texel of the copy (the texel at the
    // same place when the game's map is larger: never an average of depths). Read by position, without a sampler.
    float4 fragSunCopy(v2f i) : SV_Target
    {
    #if defined(SHADER_API_D3D11)
        uint w, h;
        _RIPBL_SunSrc.GetDimensions(w, h);
        float2 texel = floor(i.pos.xy * _RIPBL_SunSize.zw * float2(w, h));
        float depth = _RIPBL_SunSrc.Load(int3((int)texel.x, (int)texel.y, 0)).r;
        return float4(depth, depth, depth, depth);
    #else
        return float4(0, 0, 0, 0);
    #endif
    }

    // Pass 14: the game's own matrices (world space -> the map's uv and depth, one per cascade), valid while it
    // collects the sun's shadows, taken to this frame's view space; and per cascade the tile of the map it is drawn
    // into (the one that holds a point known to be inside the cascade, _RIPBL_SunRef: the order of the tiles is not
    // assumed; a point that falls outside the map or on the edge of a tile: the cascade is not used), the size of
    // its texels and the scale of its depth. The light is orthographic: the lengths of a matrix's rows are the
    // map's scale. A texel is the copy's, or the game's own when its map is the smaller one.
    float4 fragSunData(v2f i) : SV_Target
    {
        float x = floor(i.pos.x);
        float4 result = float4(_RIPBL_SunRays.y, 0, 0, 0);       // texel 16: this frame's stamp
    #if defined(SHADER_API_D3D11)
        [branch]
        if (x < 15.5)
        {
            int c = (int)floor(x * 0.25);
            float row = x - 4.0 * c;
            float4x4 m = unity_WorldToShadow[c];
            float4 inside = c == 0 ? _RIPBL_SunRef[0] : (c == 1 ? _RIPBL_SunRef[1] : (c == 2 ? _RIPBL_SunRef[2] : _RIPBL_SunRef[3]));
            float2 uv = float2(dot(m[0], float4(inside.xyz, 1.0)), dot(m[1], float4(inside.xyz, 1.0)));
            float2 corner = floor(uv / _RIPBL_SunRays.zw) * _RIPBL_SunRays.zw;
            uint w, h;
            _RIPBL_SunSrc.GetDimensions(w, h);
            float2 size = min(float2(w, h), _RIPBL_SunSize.xy);
            float texelsPerM = min(length(m[0].xyz) * size.x, length(m[1].xyz) * size.y);
            float4 toZ = mul(m[2], _RIPBL_ToWorld);
            float zPerM = dot(toZ.xyz, _RIPBL_Sun.xyz);       // depth per metre towards the sun
            float2 inTile = abs(frac(uv / _RIPBL_SunRays.zw) - 0.5);
            bool ok = inside.w > 0.5 && texelsPerM * BL_SUN_MAX_TEXEL > 1.0 && abs(zPerM) > 1e-12 &&
                      uv.x > 0.0 && uv.y > 0.0 && uv.x < 1.0 && uv.y < 1.0 && inTile.x < 0.49 && inTile.y < 0.49;
            float4 tile = ok ? float4(corner, 1.0 / texelsPerM, 1.0 / zPerM) : float4(0, 0, 0, 0);
            result = row < 0.5 ? mul(m[0], _RIPBL_ToWorld) : (row < 1.5 ? mul(m[1], _RIPBL_ToWorld) : (row < 2.5 ? toZ : tile));
        }
    #endif
        return result;
    }

    // Pass 15: the map as the trace reads it, in place of the image: bright where it says "lit", dark where it says
    // "in shadow"; the two must fall on the game's own sunlight and shadows. Green: fine texels, towards red: texels
    // close to the limit. Blue: the map does not hold the point (or is not used there).
    // A face turned away from the sun is dark whatever the map says: the map is read clear of the surface, and
    // beside a wall that the sun grazes from behind that place is in the sun.
    float4 fragSunDebug(v2f i) : SV_Target
    {
        float2 px = i.pos.xy;
        float raw = RawDepthAt(px);
        float3 result = float3(0, 0, 0);
        [branch]
        if (!IsSky(raw))
        {
            result = float3(0, 0, 0.5);
            float3 P = ViewPos(px, LinearEyeDepth(raw));
            float2 k = min(floor((px - 0.5) / _RIPBL_Size0.zw), _RIPBL_Size0.xy - 1.0);
            float3 N = tex2Dlod(_RIPBL_Normal0, float4((k + 0.5) * _RIPBL_Size01.xy, 0, 0)).xyz;
            // Clear of the surface, as the rays start
            float gap;
            float texel = SunAt(P, N, 0.5, gap);
            [branch]
            if (SunMapDrawn() && texel > 0.0 && _RIPBL_SunRays.x > 0.5)
            {
                float coarse = saturate(texel / BL_SUN_MAX_TEXEL);
                bool shaded = gap > 0.0 || dot(N, _RIPBL_Sun.xyz) <= 0.0;
                result = float3(coarse, 1.0 - coarse, 0.0) * (shaded ? 0.1 : 1.0);
            }
        }
        return float4(result, 1);
    }

    ENDCG

    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        Pass   // 0 - capture the frame for the next one
        {
            CGPROGRAM
            #pragma vertex vertBlit
            #pragma fragment fragCapture
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 1 - level 0 normals
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragNormal
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 2 - level 0 radiance (the capture moved onto this frame)
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragScene
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 3 - coarser radiance level
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragMipColor
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 4 - coarser normal level
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragMipNormal
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 5 - what the surfaces on screen send (6x1)
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragMean
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 6 - trace (whole-number operations on the sector masks: shader model 4)
        {
            Stencil     // (not where pass 24 has marked the texel as skipped)
            {
                Ref 1
                Comp NotEqual
            }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragTrace
            #pragma target 4.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 7 - blur
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragBlur
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 8 - add to the light buffer
        {
            Blend One One
            ColorMask RGB
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragComposite
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 9 - debug: bounce light only
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragDebug
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 10 - the bounce and the share of the ambient light, for the ambient occlusion to apply
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragShare
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 11 - building shapes: the first face behind the visible surface, where pass 21 marked it
        {
            ZWrite On
            ZTest LEqual
            Stencil
            {
                Ref 1
                Comp Equal
            }
            CGPROGRAM
            #pragma vertex vertShape
            #pragma fragment fragShape
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 12 - which winding is a front face (1x1)
        {
            CGPROGRAM
            #pragma vertex vertFacing
            #pragma fragment fragFacing
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 13 - copy of the sun's shadow map (read by position: shader model 4)
        {
            CGPROGRAM
            #pragma vertex vertSun
            #pragma fragment fragSunCopy
            #pragma target 4.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 14 - the shadow map's matrices and tiles (17x1; asks the game's map for its size: shader model 4)
        {
            CGPROGRAM
            #pragma vertex vertSun
            #pragma fragment fragSunData
            #pragma target 4.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 15 - debug: the sun's shadow map as read
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragSunDebug
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 16 - trace, with the rays through the sun's shadow map
        {
            Stencil     // (not where pass 24 has marked the texel as skipped)
            {
                Ref 1
                Comp NotEqual
            }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragTraceSun
            #pragma target 4.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 17 - accumulation over time
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragAccumulate
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 18 - the accumulated result, unpacked
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragResolve
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 19 - the widest blur, fading with the frames accumulated
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragDenoise
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 20 - how deep the objects are
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragDepths
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 21 - building shapes: the texels whose visible surface is a face of a model (stencil only)
        {
            ColorMask 0
            Stencil
            {
                Ref 1
                Comp Always
                Pass Replace
            }
            CGPROGRAM
            #pragma vertex vertShape
            #pragma fragment fragShapeSkin
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 22 - debug: all the light on a plain grey scene
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragDebugLight
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 23 - what the surfaces on screen send, zone by zone
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragZones
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 24 - the texels the trace skips: their result, and a mark in the stencil
        {
            Stencil
            {
                Ref 1
                Comp Always
                Pass Replace
            }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragSkip
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }

        Pass   // 25 - the albedo of every level-0 texel
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragAlbedo
            #pragma target 4.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }
    }
    Fallback Off
}
