// Render It! Plus - sun shadow collector for Cities: Skylines 1 (Unity 5.6.7, built-in pipeline).
//
// Based on Unity's built-in shader "Hidden/Internal-ScreenSpaceShadows" (Unity 5.6.7f1 built-in shader sources),
// Copyright (c) 2016 Unity Technologies, MIT license: LICENSE-Unity-builtin-shaders.txt.
// Changes by Render It! Plus (written for this project, no code from other mods):
//  - cascade blending made a runtime option (_RIPSS_Misc.x = width), also with split spheres (stable fit),
//    which Unity's own version did not support; the last cascade is never blended into "no shadow";
//  - optional soft sun shadows (PCSS): blocker search with Load() on the shadow map, penumbra from the real angular
//    size of the sun and the blocker distance in metres, wide Vogel-disk PCF with receiver plane depth bias taken
//    from the depth neighbours (not ddx/ddy), kernel kept inside its cascade tile. Small penumbras keep Unity's
//    exact 5x5 PCF, so most of the image looks like vanilla; skipped entirely where no penumbra can exceed it;
//  - optional contact shadows computed in the same pass (ContactShadowsCore.cginc), at the light's shadow strength
//    and combined with min() so they never darken a penumbra twice. Skipped where the shadow map is already dark.
// With every option off it gives the same result as Unity's shader (PCF 5x5).
// The city camera sets _RIPSS_Misc.w = 1 only during its own render: other cameras get vanilla + cascade blending.

Shader "Hidden/RenderItPlus/SunShadows" {
Properties {
	_ShadowMapTexture ("", any) = "" {}
}

CGINCLUDE
#include "UnityCG.cginc"
#include "UnityShadowLibrary.cginc"

struct appdata {
	float4 vertex : POSITION;
	float2 texcoord : TEXCOORD0;
#ifdef UNITY_STEREO_INSTANCING_ENABLED
	float3 ray[2] : TEXCOORD1;
#else
	float3 ray : TEXCOORD1;
#endif
	UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct v2f {
	float4 pos : SV_POSITION;
	// xy uv / zw screenpos
	float4 uv : TEXCOORD0;
	// View space ray, for perspective case
	float3 ray : TEXCOORD1;
	// Orthographic view space positions (need xy as well for oblique matrices)
	float3 orthoPosNear : TEXCOORD2;
	float3 orthoPosFar  : TEXCOORD3;
	UNITY_VERTEX_INPUT_INSTANCE_ID
	UNITY_VERTEX_OUTPUT_STEREO
};

v2f vert (appdata v)
{
	v2f o;
	UNITY_SETUP_INSTANCE_ID(v);
	UNITY_TRANSFER_INSTANCE_ID(v, o);
	UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
	float4 clipPos = UnityObjectToClipPos(v.vertex);
	o.pos = clipPos;
	o.uv.xy = v.texcoord;
	o.uv.zw = ComputeNonStereoScreenPos(clipPos);
#ifdef UNITY_STEREO_INSTANCING_ENABLED
	o.ray = v.ray[unity_StereoEyeIndex];
#else
	o.ray = v.ray;
#endif
	clipPos.y *= _ProjectionParams.x;
	float3 orthoPosNear = mul(unity_CameraInvProjection, float4(clipPos.x,clipPos.y,-1,1)).xyz;
	float3 orthoPosFar  = mul(unity_CameraInvProjection, float4(clipPos.x,clipPos.y, 1,1)).xyz;
	orthoPosNear.z *= -1;
	orthoPosFar.z *= -1;
	o.orthoPosNear = orthoPosNear;
	o.orthoPosFar = orthoPosFar;
	return o;
}

UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
#include "ContactShadowsCore.cginc"

UNITY_DECLARE_SHADOWMAP(_ShadowMapTexture);
float4 _ShadowMapTexture_TexelSize;

// Render It! Plus options (all 0 = vanilla).
float4 _RIPSS_Misc;   // x = cascade blend width (0 = off, fraction of the cascade), y = cascade count (QualitySettings), w = city camera rendering (0/1)
float4 _RIPSS_Soft;   // x = tan(sun angular radius) x penumbra scale, y = max penumbra (texels), z = blocker taps, w = filter taps (0 = soft off)
float4 _RIPSS_CamPos; // xyz = city camera position: the camera-dependent parts run only if the camera being rendered is that one

#if defined (SHADOWS_SPLIT_SPHERES)
	#define GET_CASCADE_WEIGHTS(wpos, z)    getCascadeWeights_splitSpheres(wpos)
#else
	#define GET_CASCADE_WEIGHTS(wpos, z)	getCascadeWeights( wpos, z )
#endif

#if defined (SHADOWS_SINGLE_CASCADE)
	#define GET_SHADOW_COORDINATES(wpos,cascadeWeights)	getShadowCoord_SingleCascade(wpos)
#else
	#define GET_SHADOW_COORDINATES(wpos,cascadeWeights)	getShadowCoord(wpos,cascadeWeights)
#endif

inline float3 computeCameraSpacePosFromDepth(v2f i);

inline fixed4 getCascadeWeights(float3 wpos, float z)
{
	fixed4 zNear = float4( z >= _LightSplitsNear );
	fixed4 zFar = float4( z < _LightSplitsFar );
	fixed4 weights = zNear * zFar;
	return weights;
}

inline fixed4 getCascadeWeights_splitSpheres(float3 wpos)
{
	float3 fromCenter0 = wpos.xyz - unity_ShadowSplitSpheres[0].xyz;
	float3 fromCenter1 = wpos.xyz - unity_ShadowSplitSpheres[1].xyz;
	float3 fromCenter2 = wpos.xyz - unity_ShadowSplitSpheres[2].xyz;
	float3 fromCenter3 = wpos.xyz - unity_ShadowSplitSpheres[3].xyz;
	float4 distances2 = float4(dot(fromCenter0,fromCenter0), dot(fromCenter1,fromCenter1), dot(fromCenter2,fromCenter2), dot(fromCenter3,fromCenter3));
	fixed4 weights = float4(distances2 < unity_ShadowSplitSqRadii);
	weights.yzw = saturate(weights.yzw - weights.xyz);
	return weights;
}

inline float4 getShadowCoord( float4 wpos, fixed4 cascadeWeights )
{
	float3 sc0 = mul (unity_WorldToShadow[0], wpos).xyz;
	float3 sc1 = mul (unity_WorldToShadow[1], wpos).xyz;
	float3 sc2 = mul (unity_WorldToShadow[2], wpos).xyz;
	float3 sc3 = mul (unity_WorldToShadow[3], wpos).xyz;
	float4 shadowMapCoordinate = float4(sc0 * cascadeWeights[0] + sc1 * cascadeWeights[1] + sc2 * cascadeWeights[2] + sc3 * cascadeWeights[3], 1);
#if defined(UNITY_REVERSED_Z)
	float  noCascadeWeights = 1 - dot(cascadeWeights, float4(1, 1, 1, 1));
	shadowMapCoordinate.z += noCascadeWeights;
#endif
	return shadowMapCoordinate;
}

inline float4 getShadowCoord_SingleCascade( float4 wpos )
{
	return float4( mul (unity_WorldToShadow[0], wpos).xyz, 0);
}

inline float3 combineShadowcoordComponents (float2 baseUV, float2 deltaUV, float depth, float2 receiverPlaneDepthBias)
{
	float3 uv = float3( baseUV + deltaUV, depth );
	uv.z += dot (deltaUV, receiverPlaneDepthBias); // apply the depth bias
	return uv;
}

inline float3 computeCameraSpacePosFromDepthAndInvProjMat(v2f i)
{
	float zdepth = SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, i.uv.xy);
	#if defined(UNITY_REVERSED_Z)
		zdepth = 1 - zdepth;
	#endif
	float4 clipPos = float4(i.uv.zw, zdepth, 1.0);
	clipPos.xyz = 2.0f * clipPos.xyz - 1.0f;
	float4 camPos = mul(unity_CameraInvProjection, clipPos);
	camPos.xyz /= camPos.w;
	camPos.z *= -1;
	return camPos.xyz;
}

inline float3 computeCameraSpacePosFromDepthAndVSInfo(v2f i)
{
	float zdepth = SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, i.uv.xy);
	// 0..1 linear depth, 0 at camera, 1 at far plane.
	float depth = lerp(Linear01Depth(zdepth), zdepth, unity_OrthoParams.w);
#if defined(UNITY_REVERSED_Z)
	zdepth = 1 - zdepth;
#endif
	float3 vposPersp = i.ray * depth;
	float3 vposOrtho = lerp(i.orthoPosNear, i.orthoPosFar, zdepth);
	float3 camPos = lerp(vposPersp, vposOrtho, unity_OrthoParams.w);
	return camPos.xyz;
}

/**
 * PCF shadowmap filtering based on a 5x5 kernel (optimized with 9 taps) - Unity's.
 */
half sampleShadowmap_PCF5x5 (float4 coord, float2 receiverPlaneDepthBias)
{
#if defined(SHADOWS_NATIVE)
	const float2 offset = float2(0.5,0.5);
	float2 uv = (coord.xy * _ShadowMapTexture_TexelSize.zw) + offset;
	float2 base_uv = (floor(uv) - offset) * _ShadowMapTexture_TexelSize.xy;
	float2 st = frac(uv);

	float3 uw = float3( 4-3*st.x, 7, 1+3*st.x );
	float3 u = float3( (3-2*st.x) / uw.x - 2, (3+st.x)/uw.y, st.x/uw.z + 2 );
	u *= _ShadowMapTexture_TexelSize.x;

	float3 vw = float3( 4-3*st.y, 7, 1+3*st.y );
	float3 v = float3( (3-2*st.y) / vw.x - 2, (3+st.y)/vw.y, st.y/vw.z + 2 );
	v *= _ShadowMapTexture_TexelSize.y;

	half shadow;
	half sum = 0.0f;

	half3 accum = uw * vw.x;
	sum += accum.x * UNITY_SAMPLE_SHADOW( _ShadowMapTexture, combineShadowcoordComponents( base_uv, float2(u.x,v.x), coord.z, receiverPlaneDepthBias) );
	sum += accum.y * UNITY_SAMPLE_SHADOW( _ShadowMapTexture, combineShadowcoordComponents( base_uv, float2(u.y,v.x), coord.z, receiverPlaneDepthBias) );
	sum += accum.z * UNITY_SAMPLE_SHADOW( _ShadowMapTexture, combineShadowcoordComponents( base_uv, float2(u.z,v.x), coord.z, receiverPlaneDepthBias) );

	accum = uw * vw.y;
	sum += accum.x * UNITY_SAMPLE_SHADOW( _ShadowMapTexture, combineShadowcoordComponents( base_uv, float2(u.x,v.y), coord.z, receiverPlaneDepthBias) );
	sum += accum.y * UNITY_SAMPLE_SHADOW( _ShadowMapTexture, combineShadowcoordComponents( base_uv, float2(u.y,v.y), coord.z, receiverPlaneDepthBias) );
	sum += accum.z * UNITY_SAMPLE_SHADOW( _ShadowMapTexture, combineShadowcoordComponents( base_uv, float2(u.z,v.y), coord.z, receiverPlaneDepthBias) );

	accum = uw * vw.z;
	sum += accum.x * UNITY_SAMPLE_SHADOW( _ShadowMapTexture, combineShadowcoordComponents( base_uv, float2(u.x,v.z), coord.z, receiverPlaneDepthBias) );
	sum += accum.y * UNITY_SAMPLE_SHADOW( _ShadowMapTexture, combineShadowcoordComponents( base_uv, float2(u.y,v.z), coord.z, receiverPlaneDepthBias) );
	sum += accum.z * UNITY_SAMPLE_SHADOW( _ShadowMapTexture, combineShadowcoordComponents( base_uv, float2(u.z,v.z), coord.z, receiverPlaneDepthBias) );

	shadow = sum / 144.0f;
#else
	// No hardware PCF: simple 3x3 average (Unity's fallback).
	half shadow = 0;
	float2 base_uv = coord.xy;
	float2 ts = _ShadowMapTexture_TexelSize.xy;
	for (int y = -1; y <= 1; y++)
		for (int x = -1; x <= 1; x++)
			shadow += UNITY_SAMPLE_SHADOW(_ShadowMapTexture, combineShadowcoordComponents(base_uv, float2(x * ts.x, y * ts.y), coord.z, receiverPlaneDepthBias));
	shadow /= 9.0;
#endif
	shadow = lerp (_LightShadowData.r, 1.0f, shadow);
	return shadow;
}

half unity_sampleShadowmap( float4 coord )
{
	half shadow = UNITY_SAMPLE_SHADOW(_ShadowMapTexture,coord);
	shadow = lerp(_LightShadowData.r, 1.0, shadow);
	return shadow;
}

// ---------------------------------------------------------------------------------------------------------------
// Render It! Plus additions
// ---------------------------------------------------------------------------------------------------------------

// Cascade index from the weights (one of them is 1).
inline int RIP_CascadeIndex(fixed4 w)
{
	return (int)dot(w, float4(0, 1, 2, 3));
}

// Atlas layout by cascade count: 3-4 = 2x2 tiles, 2 = two tiles side by side, 1 = whole map.
inline float2 RIP_Tiles()
{
#if defined(SHADOWS_SINGLE_CASCADE)
	return float2(1, 1);
#else
	return _RIPSS_Misc.y > 2.5 ? float2(2, 2) : (_RIPSS_Misc.y > 1.5 ? float2(2, 1) : float2(1, 1));
#endif
}

// Shadow-map uv rectangle of the tile 'coord' lies in, inset by 'inset' texels, so wide kernels don't read the
// neighbour cascade. The tile is found from the coordinate itself (order of the tiles not needed).
float4 RIP_TileRect(float4 coord, float inset)
{
	float2 t = _ShadowMapTexture_TexelSize.xy * inset;
	float2 tiles = RIP_Tiles();
	float2 lo = floor(saturate(coord.xy) * tiles * 0.99999) / tiles;
	return float4(lo + t, lo + 1.0 / tiles - t);
}

// Tile of cascade c in Unity's atlas order (0 top-left, 1 right of it, 2 below 0, 3 below 1).
inline float2 RIP_TileOrigin(int c)
{
	float2 tiles = RIP_Tiles();
	return float2(fmod((float)c, tiles.x), floor((float)c / tiles.x)) / tiles;
}

// Largest penumbra possible here (texels) for a caster 400 m above: below 2 texels Unity's filter is as wide,
// so the soft path (and its neighbour taps) is skipped. Returns 0 beyond the shadow distance.
float RIP_MaxPenumbraTexels(fixed4 cascadeWeights)
{
#if defined(SHADOWS_SINGLE_CASCADE)
	int c = 0;
#else
	if (dot(cascadeWeights, float4(1, 1, 1, 1)) < 0.5) return 0.0;
	int c = RIP_CascadeIndex(cascadeWeights);
#endif
	return 400.0 * _RIPSS_Soft.x * length(unity_WorldToShadow[c][0].xyz) * _ShadowMapTexture_TexelSize.z;
}

// Vogel (golden angle) disk of radius 1: point k of n is at radius sqrt((k + 0.5) / n), angle k x 137.5 degrees.
// The direction is advanced by one golden-angle rotation per tap (a 2x2 multiply) instead of a sincos per tap.
static const float2 RIP_GOLDEN = float2(-0.73736888, 0.67549029);   // (cos, sin) of 2.39996323 rad
inline float2 RIP_NextDir(float2 d)
{
	return float2(d.x * RIP_GOLDEN.x - d.y * RIP_GOLDEN.y, d.x * RIP_GOLDEN.y + d.y * RIP_GOLDEN.x);
}

// Receiver plane depth bias (dz/du, dz/dv) in shadow-map space, from the surface's two screen tangents.
// Same formula as Unity's getReceiverPlaneDepthBias, but with tangents from the depth neighbours, which don't
// mix two surfaces at edges like ddx/ddy do.
float2 RIP_ReceiverPlane(RIPSurface s, int c, float zPerUv)
{
	// view space (z negative forward) -> Unity camera space (z positive forward) -> world -> shadow map
	float3 wx = mul((float3x3)unity_CameraToWorld, float3(s.dpx.xy, -s.dpx.z));
	float3 wy = mul((float3x3)unity_CameraToWorld, float3(s.dpy.xy, -s.dpy.z));
	float3 dx = mul((float3x3)unity_WorldToShadow[c], wx);
	float3 dy = mul((float3x3)unity_WorldToShadow[c], wy);
	float det = dx.x * dy.y - dx.y * dy.x;
	if (abs(det) < 1e-20) return float2(0, 0);
	float2 b;
	b.x = dy.y * dx.z - dx.y * dy.z;
	b.y = dx.x * dy.z - dy.x * dx.z;
	b /= det;
	// Surfaces almost parallel to the light: limit the tilt to ~76 degrees (tan 4).
	float maxSlope = 4.0 * zPerUv;
	float l = length(b);
	if (l > maxSlope) b *= maxSlope / l;
	return b;
}

// Soft sun shadow (PCSS). Returns the shadow term like sampleShadowmap_PCF5x5 (with the light's shadow strength).
// The surface (9 depth reads, for the receiver plane) is built here only when a blocker is near: s/have are shared
// with the cascade blend and the contact shadows, so it is built at most once per pixel.
half RIP_SoftShadow(float4 coord, fixed4 cascadeWeights, inout RIPSurface s, inout bool have, float2 uv, float2 pixel)
{
	half result = 1.0;
#if defined(SHADER_API_D3D11)
#if defined(SHADOWS_SINGLE_CASCADE)
	int c = 0;
#else
	int c = RIP_CascadeIndex(cascadeWeights);
	if (dot(cascadeWeights, float4(1, 1, 1, 1)) < 0.5) return 1.0;   // beyond the shadow distance
#endif
	float uvPerM = length(unity_WorldToShadow[c][0].xyz);
	float zPerM = max(length(unity_WorldToShadow[c][2].xyz), 1e-12);
	float2 size = _ShadowMapTexture_TexelSize.zw;
	float texel = _ShadowMapTexture_TexelSize.x;
	float maxTex = _RIPSS_Soft.y;
	float4 rect = RIP_TileRect(coord, 1.5);
	float searchUv = maxTex * texel;
	float nb = _RIPSS_Soft.z;

	// 0) Quick test without the receiver plane, tolerant to slopes up to 45 degrees over the search radius.
	// Safe because a penumbra over 2 texels needs a blocker over 2 / (tan(sun) x scale) texel-lengths away (53.7 at
	// the max scale 8), more than the test can under-read (plane clamp 4 + tolerance 1 = 5 search radii = 50 at High).
	// Keep SunShadowsPenumbraScale <= 8, the plane clamp (4) and MaxTexels (10) in step with this.
	// most lit pixels (and short blockers such as curbs, whose penumbra is tiny anyway) stop here with Unity's
	// filter, without building the surface.
	float tol = searchUv / max(uvPerM, 1e-12) * zPerM;
	float near_ = 0.0;
	float2 dir = float2(1, 0);
	[loop]
	for (float q = 0.0; q < nb; q += 1.0)
	{
		float2 o = dir * (sqrt((q + 0.5) / nb) * searchUv);
		dir = RIP_NextDir(dir);
		float2 tuv = clamp(coord.xy + o, rect.xy, rect.zw);
		float mapZ = _ShadowMapTexture.Load(int3(int2(floor(tuv * size)), 0)).r;
	#if defined(UNITY_REVERSED_Z)
		float dz = mapZ - coord.z;   // reversed: larger = closer to the sun
	#else
		float dz = coord.z - mapZ;
	#endif
		near_ += dz > tol ? 1.0 : 0.0;
	}
	[branch]
	if (near_ < 0.5) return sampleShadowmap_PCF5x5(coord, 0.0);

	[branch]
	if (!have) { s = RIP_Surface(uv); have = true; }
	// One-pixel features (poles, rails, roof edges): no reliable plane, but keep the soft path (flat plane) so
	// their outline does not turn hard inside a wide penumbra.
	float2 plane = s.unreliable ? float2(0, 0) : RIP_ReceiverPlane(s, c, zPerM / max(uvPerM, 1e-12));
	float eps = 0.02 * zPerM;   // 2 cm: the surface itself (slope clamped, texel grid) is not a blocker

	// 1) Blocker search: average depth of what is between the receiver and the sun, inside the largest penumbra.
	float blockers = 0.0, sumDz = 0.0;
	dir = float2(1, 0);
	[loop]
	for (float k = 0.0; k < nb; k += 1.0)
	{
		float2 o = dir * (sqrt((k + 0.5) / nb) * searchUv);
		dir = RIP_NextDir(dir);
		float2 tuv = clamp(coord.xy + o, rect.xy, rect.zw);
		o = tuv - coord.xy;
		float mapZ = _ShadowMapTexture.Load(int3(int2(floor(tuv * size)), 0)).r;
		float recvZ = coord.z + dot(o, plane);
	#if defined(UNITY_REVERSED_Z)
		float dz = mapZ - recvZ;
	#else
		float dz = recvZ - mapZ;
	#endif
		if (dz > eps) { blockers += 1.0; sumDz += dz; }
	}

	// 2) Penumbra width: blocker-receiver distance in metres x tan(sun radius), in shadow-map texels.
	float penTex = blockers > 0.5 ? (sumDz / blockers) / zPerM * _RIPSS_Soft.x * uvPerM * size.x : 0.0;
	// Below ~2 texels Unity's 5x5 tent is as wide and exact: use it, and cross-fade into the disk up to 3.
	half pcf = 1.0;
	[branch]
	if (penTex < 3.0) pcf = sampleShadowmap_PCF5x5(coord, 0.0);
	float radTex = min(penTex, maxTex);
	float fade = saturate(penTex - 2.0);

	[branch]
	if (penTex <= 2.0)
	{
		result = pcf;
	}
	else if (blockers > nb - 0.5 && radTex < 0.55 * maxTex)
	{
		// Every search tap blocked and the disk well inside the searched area (the sparse search reaches only about
		// 0.6 of its radius in some directions): the disk would find the same.
		result = lerp(pcf, _LightShadowData.r, fade);
	}
	else
	{
		// 3) Wide PCF on a Vogel disk, each tap a hardware 2x2 comparison, receiver depth moved along the receiver
		// plane. Taps in proportion to the area (about 0.13 per texel^2, at least 12, at most the quality's).
		// Up to 5 texels the pattern is fixed (no grain); wider ones are rotated per pixel (fixed noise, stable
		// with a still camera) so the taps don't show as rings.
		float radUv = radTex * texel;
		float nf = clamp(ceil(0.41 * radTex * radTex), 12.0, _RIPSS_Soft.w);
		float rot = RIP_Noise(pixel) * 6.2831853 * saturate((radTex - 5.0) / 3.0);
		float2 dirF;
		sincos(rot, dirF.y, dirF.x);
		float z = coord.z;
		// Fractional sampling error of the plane on the texel grid (Unity's static term), towards the sun; at most 0.5 m.
		float frac_ = min(dot(_ShadowMapTexture_TexelSize.xy, abs(plane)), 0.5 * zPerM);
	#if defined(UNITY_REVERSED_Z)
		z += frac_;
	#else
		z -= frac_;
	#endif
		half sum = 0.0;
		[loop]
		for (float j = 0.0; j < nf; j += 1.0)
		{
			float2 o = dirF * (sqrt((j + 0.5) / nf) * radUv);
			dirF = RIP_NextDir(dirF);
			float2 tuv = clamp(coord.xy + o, rect.xy, rect.zw);
			o = tuv - coord.xy;
			sum += UNITY_SAMPLE_SHADOW(_ShadowMapTexture, float3(tuv, z + dot(o, plane)));
		}
		half disk = lerp(_LightShadowData.r, 1.0, sum / nf);
		result = lerp(pcf, disk, fade);
	}
#else
	result = sampleShadowmap_PCF5x5(coord, 0.0);
#endif
	return result;
}

// Cascade blend weight: 0 inside the cascade, 1 at its outer edge (over the last 'width' fraction).
// Returns the weights of the next cascade in 'next' (all 0 when there is none or the point is outside it).
half RIP_CascadeBlend(float3 wpos, float viewZ, fixed4 w, out fixed4 next)
{
	next = fixed4(0, w.xyz);
	half width = _RIPSS_Misc.x;
	// off, beyond the shadow distance, or already in the last cascade (never blend into "no shadow")
	if (width <= 0.0 || dot(w, fixed4(1, 1, 1, 1)) < 0.5 || RIP_CascadeIndex(w) >= (int)_RIPSS_Misc.y - 1) { next = 0; return 0; }
#if defined(SHADOWS_SPLIT_SPHERES)
	float3 f0 = wpos - unity_ShadowSplitSpheres[0].xyz;
	float3 f1 = wpos - unity_ShadowSplitSpheres[1].xyz;
	float3 f2 = wpos - unity_ShadowSplitSpheres[2].xyz;
	float3 f3 = wpos - unity_ShadowSplitSpheres[3].xyz;
	float4 d2 = float4(dot(f0, f0), dot(f1, f1), dot(f2, f2), dot(f3, f3));
	// the point must be inside the next sphere too
	if (dot(float4(d2 < unity_ShadowSplitSqRadii), next) < 0.5) { next = 0; return 0; }
	half ratio = sqrt(dot(d2 / max(unity_ShadowSplitSqRadii, 1e-6), w));
#else
	half4 z4 = (float4(viewZ, viewZ, viewZ, viewZ) - _LightSplitsNear) / max(_LightSplitsFar - _LightSplitsNear, 1e-4);
	half ratio = dot(z4 * w, half4(1, 1, 1, 1));
#endif
	return saturate((ratio - (1.0 - width)) / width);
}

// Shadow from one cascade: soft (city camera, option on, penumbra possible) or Unity's PCF 5x5.
half RIP_CascadeShadow(float4 coord, fixed4 w, inout RIPSurface s, inout bool have, bool soft, float2 uv, float2 pixel)
{
	half r;
	[branch]
	if (soft) r = RIP_SoftShadow(coord, w, s, have, uv, pixel);
	else r = sampleShadowmap_PCF5x5(coord, 0.0);
	return r;
}

// Contact shadows inside the collector: same darkness as the shadow map (light's shadow strength), min() with it.
// eye = eye depth from Unity's own reconstruction (vpos.z), so the cheap exits cost no extra depth read.
half RIP_ApplyContact(half shadow, float4 pos, float2 uv, float eye, RIPSurface s, bool haveSurface)
{
	bool debug = _RIPCS_Fade.z > 0.5;
	half dark = _LightShadowData.r;
	if (!debug && shadow <= dark + 0.002) return shadow;   // already fully in shadow: no need to march
	// sky (far plane) or beyond the fade distance
	if (eye >= _ProjectionParams.z * 0.9999 || eye >= _RIPCS_Fade.x + 1.0 / _RIPCS_Fade.y) return debug ? 1.0 : shadow;
	if (!haveSurface) s = RIP_Surface(uv);
	half contact = lerp(dark, 1.0, RIP_ContactLit(pos, s));
	return debug ? contact : min(shadow, contact);
}

// The camera-dependent parts need the city camera's projection: on only while it renders (w = 1) and only for
// that camera (a camera rendered from inside its render, e.g. by another mod, has another position).
inline bool RIP_CityCamera()
{
	float3 d = _WorldSpaceCameraPos - _RIPSS_CamPos.xyz;
	return _RIPSS_Misc.w > 0.5 && dot(d, d) < 1e-4;
}

/**
 *	Hard shadow
 */
fixed4 frag_hard (v2f i) : SV_Target
{
	UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
	float3 vpos = computeCameraSpacePosFromDepth(i);
	float4 wpos = mul (unity_CameraToWorld, float4(vpos,1));
	fixed4 cascadeWeights = GET_CASCADE_WEIGHTS (wpos, vpos.z);
	half shadow = unity_sampleShadowmap( GET_SHADOW_COORDINATES(wpos, cascadeWeights) );

	[branch]
	if (RIP_CityCamera() && _RIPCS_Test.w > 0.0)
	{
		RIPSurface s = (RIPSurface)0;
		shadow = RIP_ApplyContact(shadow, i.pos, i.uv.xy, vpos.z, s, false);
	}
	return shadow;
}

/**
 *	Soft Shadow (SM 3.0)
 */
fixed4 frag_pcf5x5(v2f i) : SV_Target
{
	UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
	float3 vpos = computeCameraSpacePosFromDepth(i);
	float4 wpos = mul(unity_CameraToWorld, float4(vpos,1));
	fixed4 cascadeWeights = GET_CASCADE_WEIGHTS(wpos, vpos.z);
	float4 coord = GET_SHADOW_COORDINATES(wpos, cascadeWeights);

	bool city = RIP_CityCamera();
	bool wantSoft = city && _RIPSS_Soft.w > 0.0 && RIP_MaxPenumbraTexels(cascadeWeights) > 2.0;
	// The surface (9 depth reads) is built at most once, and only where it is needed: near a blocker for the
	// soft path, or on a lit pixel for the contact shadows.
	RIPSurface s = (RIPSurface)0;
	s.unreliable = true;
	bool haveSurface = false;

	half shadow = RIP_CascadeShadow(coord, cascadeWeights, s, haveSurface, wantSoft, i.uv.xy, i.pos.xy);

#if !defined(SHADOWS_SINGLE_CASCADE)
	fixed4 next;
	half alpha = RIP_CascadeBlend(wpos.xyz, vpos.z, cascadeWeights, next);
	[branch]
	if (alpha > 0.0)
	{
		float4 coordNext = GET_SHADOW_COORDINATES(wpos, next);
	#if !defined(SHADOWS_SPLIT_SPHERES)
		// Close fit: the point must lie inside the next cascade's tile (the split-sphere test does this otherwise).
		float2 lo = RIP_TileOrigin(RIP_CascadeIndex(next));
		float2 hi = lo + 1.0 / RIP_Tiles();
		if (any(coordNext.xy < lo) || any(coordNext.xy > hi)) alpha = 0.0;
	#endif
		half shadowNext = RIP_CascadeShadow(coordNext, next, s, haveSurface, wantSoft, i.uv.xy, i.pos.xy);
		shadow = lerp(shadow, shadowNext, alpha);
	}
#endif

	[branch]
	if (city && _RIPCS_Test.w > 0.0)
		shadow = RIP_ApplyContact(shadow, i.pos, i.uv.xy, vpos.z, s, haveSurface);
	return shadow;
}
ENDCG


// ----------------------------------------------------------------------------------------
// Subshader for hard shadows

SubShader {
	Tags{ "ShadowmapFilter" = "HardShadow" }
	Pass {
		ZWrite Off ZTest Always Cull Off

		CGPROGRAM
		#pragma vertex vert
		#pragma fragment frag_hard
		#pragma multi_compile_shadowcollector
		#pragma target 3.0
		#pragma exclude_renderers d3d9 d3d11_9x gles

		inline float3 computeCameraSpacePosFromDepth(v2f i)
		{
			return computeCameraSpacePosFromDepthAndVSInfo(i);
		}
		ENDCG
	}
}

// ----------------------------------------------------------------------------------------
// Subshader for hard shadows, inverse projection in the pixel shader (oblique projections)

SubShader {
	Tags{ "ShadowmapFilter" = "HardShadow_FORCE_INV_PROJECTION_IN_PS" }
	Pass{
		ZWrite Off ZTest Always Cull Off

		CGPROGRAM
		#pragma vertex vert
		#pragma fragment frag_hard
		#pragma multi_compile_shadowcollector
		#pragma target 3.0
		#pragma exclude_renderers d3d9 d3d11_9x gles

		inline float3 computeCameraSpacePosFromDepth(v2f i)
		{
			return computeCameraSpacePosFromDepthAndInvProjMat(i);
		}
		ENDCG
	}
}

// ----------------------------------------------------------------------------------------
// Subshader that does PCF 5x5 filtering (and the Render It! Plus options) while collecting shadows

Subshader {
	Tags {"ShadowmapFilter" = "PCF_5x5"}
	Pass {
		ZWrite Off ZTest Always Cull Off

		CGPROGRAM
		#pragma vertex vert
		#pragma fragment frag_pcf5x5
		#pragma multi_compile_shadowcollector
		#pragma target 3.0
		#pragma exclude_renderers d3d9 d3d11_9x gles

		inline float3 computeCameraSpacePosFromDepth(v2f i)
		{
			return computeCameraSpacePosFromDepthAndVSInfo(i);
		}
		ENDCG
	}
}

// ----------------------------------------------------------------------------------------
// Same, inverse projection in the pixel shader (oblique projections)

Subshader{
	Tags{ "ShadowmapFilter" = "PCF_5x5_FORCE_INV_PROJECTION_IN_PS" }
	Pass{
		ZWrite Off ZTest Always Cull Off

		CGPROGRAM
		#pragma vertex vert
		#pragma fragment frag_pcf5x5
		#pragma multi_compile_shadowcollector
		#pragma target 3.0
		#pragma exclude_renderers d3d9 d3d11_9x gles

		inline float3 computeCameraSpacePosFromDepth(v2f i)
		{
			return computeCameraSpacePosFromDepthAndInvProjMat(i);
		}
		ENDCG
	}
}

Fallback Off
}
