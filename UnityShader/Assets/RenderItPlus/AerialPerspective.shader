// Aerial perspective for Render It! Plus - Cities: Skylines 1 (Unity 5.6, built-in). Written from scratch.
//
// Single-scattering physical model, like Unreal Engine's "aerial perspective" (SkyAtmosphere,
// Hillaire 2020) and Bruneton 2017, simplified for a city seen over a few km:
// - Rayleigh (air): sigma_s = (5.802, 13.558, 33.1) x 1e-6 /m at sea level, 8 km scale height.
// - Mie (aerosol/haze): extinction from meteorological visibility (Koschmieder: beta = 3.912 / V),
//    colour from the Angstrom exponent, single-scattering albedo (continental aerosols 0.83-0.95),
//    ~1.2 km scale height, Cornette-Shanks phase function with g = 0.8.
// - Exponential density with height, integrated in closed form along the camera -> pixel ray.
// - Scattered light: the sun (colour and intensity of the game's light, already reddened by the game) with
//    the phase functions, plus isotropic ambient (game sky/equator colours) instead of multiple scattering.
// - Like UE: mean (monochrome) transmittance in alpha, scattered colour in RGB:
//    result = scene * T + scattered light (Blend One SrcAlpha), no frame copy.
// - "Match the sky": a small pass measures the colour of the game's own sky just above the horizon (this frame,
//    before the haze is drawn) and the model's haze colour in the same directions; their ratio (smoothed over
//    time, in a persistent 1x1 texture) tints the scattered light. The haze then fades into the sky the player
//    sees, whatever wavelengths, Mie or exposure the sky uses. Pass 1 = that measurement.
// - "Sky only brightness": pass 2 multiplies the sky pixels only, before the two passes above.
// - "Physical sky colour": pass 2 also takes the game's tone curve off the sky (GameSkyX, PhysicalSkyGain).
// - Ozone ignored: it absorbs at 10-40 km altitude, irrelevant for horizontal paths of a few km.
//
// Light units: in Unity a white surface facing the sun reflects I_sun (no 1/pi), so the physical
// sun irradiance is pi * I_sun: the C# side already passes that value in _RIPAP_Sun.

Shader "Hidden/RenderItPlus/AerialPerspective"
{
    CGINCLUDE
    #include "UnityCG.cginc"

    sampler2D_float _CameraDepthTexture;

    #define MAP_EDGE 8640.0   // CS1: terrain ends 8640 m from the centre

    float4 _RIPAP_Texel;      // (1/width, 1/height, width, height)
    float4 _RIPAP_Proj;       // (1/P00, 1/P11, P02, P12)
    float4x4 _RIPAP_CamToWorld;
    float4 _RIPAP_CamPos;     // xyz = camera in world space, w = height of "sea level" (m)
    float4 _RIPAP_BetaR;      // rgb = sea-level Rayleigh scattering (/m), w = 1 / Rayleigh scale height
    float4 _RIPAP_BetaMs;     // rgb = Mie scattering (/m), w = 1 / Mie scale height
    float4 _RIPAP_BetaMe;     // rgb = Mie extinction (/m), w = g (anisotropy)
    float4 _RIPAP_Sun;        // rgb = sun irradiance (pi * colour * intensity * factor)
    float4 _RIPAP_SunDir;     // xyz = direction to the sun (world), w = distance scale
    float4 _RIPAP_Ambient;    // rgb = surrounding sky radiance (ambient * factor), w = start distance (m)
    float4 _RIPAP_Flags;      // x = global strength (0 = off on other cameras), y = flip Y
    float4 _RIPAP_EdgeExt;    // rgb = edge haze extinction (/m), w = start (m from the centre, square map)
    float4 _RIPAP_EdgeSca;    // rgb = edge haze scattering (/m), w = 1 / ramp width (m)
    float4 _RIPAP_SkyTone;    // x = sky-only gain (2^stops), y = sin(horizon fade angle), 0 = whole sky,
                              // z = share of that darkening the haze colour follows (1 = all, also when the sky pass is off)
    float4 _RIPAP_Match;      // x = 1 match the sky colour, y = blend weight of this frame (time smoothing), z = 1 leave sky pixels untouched
    sampler2D _RIPAP_Gain;    // 1x1: rgb = sky colour / model haze colour (when matching)
    sampler2D _RIPAP_Small;   // low-resolution copy of the frame (pass 1)
    float4 _RIPAP_PhysSky;    // x = 1 "physical sky colour", y = brightness of the linear sky (PhysicalSkyGain)

    // The game's own sky parameters: globals set by DayNightProperties.UpdateSharedAtmosphericProperties every frame
    float4 _BetaR;            // rgb = Rayleigh coefficients (x Rayleigh scattering)
    float4 _BetaM;            // rgb = Mie coefficients
    float4 _MieConst;         // rgb = Mie colour constant (x Mie scattering)
    float4 _MiePhase_g;       // xyz = Henyey-Greenstein terms of the sun's glow
    float4 _SunDir;           // xyz = direction to the sun (world)
    float4 _SkyMultiplier;    // x = SunsetTime, y = Exposure * 4 * DayTime * sqrt(Rayleigh), z = NightTime (1 - DayTime)
    float4 _NightZenithColor;
    float4 _NightHorizonColor;
    float4 _ColorCorrection;  // xy: the game's curve is pow((1 - exp(-x)) * cc.x, cc.y): (1, 2) as the game runs (no tonemapping, linear)

    struct appdata { float4 vertex : POSITION; };
    struct v2f { float4 pos : SV_POSITION; };

    v2f vert(appdata v)
    {
        v2f o;
        o.pos = float4(v.vertex.xy, 0.5, 1.0);
        return o;
    }

    bool IsSky(float raw)
    {
        #if defined(UNITY_REVERSED_Z)
        return raw <= 1e-7;
        #else
        return raw >= 1.0 - 1e-7;
        #endif
    }

    bool SkyAt(float2 uv)
    {
        return IsSky(SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uv, 0, 0)));
    }

    // Integral of exp(-h/H) along a segment from height h0 to h1, length d: result in "ground-equivalent" metres.
    float DensityPath(float h0, float h1, float d, float invH)
    {
        float a = exp(-h0 * invH);
        float dh = (h1 - h0) * invH;
        if (abs(dh) < 1e-3) return d * a * (1.0 - 0.5 * dh);
        return d * (a - exp(-h1 * invH)) / dh;
    }

    float PhaseRayleigh(float mu)
    {
        return 3.0 / (16.0 * UNITY_PI) * (1.0 + mu * mu);
    }

    float PhaseMie(float mu, float g)   // Cornette-Shanks
    {
        float g2 = g * g;
        float k = 3.0 / (8.0 * UNITY_PI) * (1.0 - g2) / (2.0 + g2);
        return k * (1.0 + mu * mu) / pow(max(1.0 + g2 - 2.0 * g * mu, 1e-4), 1.5);
    }

    // Rounded-square radius: (|x|^8 + |z|^8)^(1/8). Like max(|x|, |z|) (the square CS1 map) but without the sharp
    // corner, which drew a vertical crease in the haze and in the sky in the direction of each map corner.
    float MapRadius(float2 xz)
    {
        float2 a = abs(xz) / MAP_EDGE;
        a *= a; a *= a; a *= a;            // ^8, on values near 1 (no overflow)
        return pow(a.x + a.y, 0.125) * MAP_EDGE;
    }

    // Map-edge haze over the part t0..t1 of a ray: ramp over the rounded-square radius (MapRadius) times the height
    // falloff, 8 midpoint samples. Result in "full-density" metres.
    float EdgeSegment(float3 dir, float t0, float t1, float hCam, float invH)
    {
        float dt = (t1 - t0) * 0.125;
        float sum = 0.0;
        [unroll] for (int k = 0; k < 8; k++)
        {
            float t = t0 + (k + 0.5) * dt;
            float2 xz = _RIPAP_CamPos.xz + dir.xz * t;
            float r = MapRadius(xz);
            float ramp = saturate((r - _RIPAP_EdgeExt.w) * _RIPAP_EdgeSca.w);
            float h = max(hCam + dir.y * t, 0.0);
            sum += ramp * exp(-h * invH);
        }
        return sum * dt;
    }

    // Map-edge haze along a ray from the camera. The band is 1 or 2 km wide and the ray can cross the whole map: samples
    // spread over all of it would fall 1-2 km apart, one or none in the band (haze up to twice too thin or too thick,
    // changing as the camera moves). So the part of the ray inside a square where the ramp is 0 for sure is left out:
    // MapRadius is at most 2^(1/8) x max(|x|, |z|), so that square is the ramp's start / 2^(1/8). What is left is the
    // stretch beyond it and, only with the camera itself outside the square, the one before it.
    float EdgePath(float3 dir, float len, float hCam, float invH)
    {
        float s = _RIPAP_EdgeExt.w * 0.917;
        float2 d = abs(dir.xz) > 1e-6 ? dir.xz : 1e-6;
        float2 a = (-s - _RIPAP_CamPos.xz) / d;
        float2 b = (s - _RIPAP_CamPos.xz) / d;
        float2 enter = min(a, b), leave = max(a, b);
        float tIn = max(enter.x, enter.y);
        float tOut = min(leave.x, leave.y);
        if (tIn > tOut) { tIn = 0.5 * (tIn + tOut); tOut = tIn; }   // passes outside a corner: nothing left out, two stretches
        tIn = clamp(tIn, 0.0, len);
        tOut = clamp(tOut, 0.0, len);
        float path = EdgeSegment(dir, tOut, len, hCam, invH);
        [branch] if (tIn > 0.0) path += EdgeSegment(dir, 0.0, tIn, hCam, invH);
        return path;
    }

    float4 Shade(float3 dir, float pathR, float pathM, float edgePath)
    {
        float3 tauR = _RIPAP_BetaR.rgb * pathR;
        float3 tauM = _RIPAP_BetaMe.rgb * pathM + _RIPAP_EdgeExt.rgb * edgePath;
        float3 tau = tauR + tauM;
        float3 T = exp(-tau);
        float3 oneMinusT = 1.0 - T;

        // Scattered fraction of each component along the ray (ratio assumed constant along the path).
        float3 invTau = 1.0 / max(tau, 1e-7);
        float3 fracR = tauR * invTau;                                       // Rayleigh does not absorb
        float3 fracM = (_RIPAP_BetaMs.rgb * pathM + _RIPAP_EdgeSca.rgb * edgePath) * invTau;   // Mie: scattering / total extinction

        float mu = dot(dir, _RIPAP_SunDir.xyz);
        float3 sunPart = _RIPAP_Sun.rgb * (fracR * PhaseRayleigh(mu) + fracM * PhaseMie(mu, _RIPAP_BetaMe.w));
        float3 ambPart = _RIPAP_Ambient.rgb * (fracR + fracM);              // isotropic phase integrated = 1
        float3 inscatter = oneMinusT * (sunPart + ambPart);
        if (_RIPAP_Match.x > 0.5) inscatter *= tex2Dlod(_RIPAP_Gain, float4(0.5, 0.5, 0, 0)).rgb;

        float k = _RIPAP_Flags.x;
        float Tm = dot(T, float3(0.3333, 0.3334, 0.3333));
        return float4(inscatter * k, lerp(1.0, Tm, k));
    }

    // Distance along a horizontal direction from the camera to where the ray leaves MapRadius = r.
    // Bisection (the rounded square has no simple closed form): 14 steps, only on sky pixels.
    // Camera outside (pulled back at the map edge): start from the point of the ray where MapRadius is smallest
    // (found by bisection on the sign of its derivative: MapRadius is convex, so the sign changes once), so the sky
    // gets the same edge haze as the terrain also for rays nearly parallel to a map side. A ray that stays outside
    // takes the haze up to the Euclidean closest point (blend = 0); one that just enters goes from there to the far
    // exit over the first 600 m of depth inside, so the haze changes smoothly as the ray turns (no vertical cut).
    // 14 more steps, sky pixels with the camera outside only.
    float SquareExit(float2 dxz, float r)
    {
        float lo = 0.0, hi = 60000.0;
        float t0 = 0.0, blend = 1.0;
        if (MapRadius(_RIPAP_CamPos.xz) >= r)
        {
            float a = 0.0, b = hi;
            [unroll] for (int j = 0; j < 14; j++)
            {
                float m = 0.5 * (a + b);
                float2 q = (_RIPAP_CamPos.xz + dxz * m) / MAP_EDGE;
                float2 q2 = q * q;
                float2 q7 = q2 * q2 * q2 * q;
                if (dot(q7, dxz) < 0.0) a = m; else b = m;
            }
            float tm = 0.5 * (a + b);
            float m0 = MapRadius(_RIPAP_CamPos.xz + dxz * tm);
            t0 = clamp(-dot(_RIPAP_CamPos.xz, dxz) / max(dot(dxz, dxz), 1e-8), 0.0, hi);
            lo = tm;
            blend = saturate((r - m0) / 600.0);   // 0 when the ray never enters: the result is t0
        }
        [unroll] for (int k = 0; k < 14; k++)
        {
            float mid = 0.5 * (lo + hi);
            if (MapRadius(_RIPAP_CamPos.xz + dxz * mid) < r) lo = mid; else hi = mid;
        }
        return lerp(t0, lo, blend);
    }

    float4 frag(v2f i) : SV_Target
    {
        if (_RIPAP_Flags.x <= 0.0) return float4(0, 0, 0, 1);

        float2 uv = i.pos.xy * _RIPAP_Texel.xy;
        float raw = SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uv, 0, 0));
        bool sky = IsSky(raw);

        float2 ndc = uv * 2.0 - 1.0;
        if (_RIPAP_Flags.y > 0.5) ndc.y = -ndc.y;
        float3 viewDir = float3((ndc.x + _RIPAP_Proj.z) * _RIPAP_Proj.x,
                                (ndc.y + _RIPAP_Proj.w) * _RIPAP_Proj.y,
                                -1.0);
        float edgeInvH = _RIPAP_BetaMs.w * 0.6667;   // edge haze is 1.5x taller than normal haze: also covers the edge mountains
        float hCam = max(_RIPAP_CamPos.y - _RIPAP_CamPos.w, 0.0);

        if (sky)
        {
            if (_RIPAP_Match.z > 0.5) discard;   // nothing to add: no blend, no write
            // The game draws its own sky (which already contains the atmosphere): only the edge haze is added,
            // along the part of the view ray that crosses the band before the end of the terrain (8640 m).
            // Terrain at the map edge and the sky just above it get the same haze, so there is no seam on
            // the horizon; higher up the ray leaves the band quickly and climbs, so the haze fades upwards.
            if (_RIPAP_EdgeExt.g <= 0.0) return float4(0, 0, 0, 1);
            float3 dirS = normalize(mul((float3x3)_RIPAP_CamToWorld, viewDir));
            float tOut = min(SquareExit(dirS.xz, MAP_EDGE), 50000.0);
            float pathEdge = EdgePath(dirS, tOut, hCam, edgeInvH) * _RIPAP_SunDir.w;
            return Shade(dirS, 0.0, 0.0, pathEdge);
        }

        float e = LinearEyeDepth(raw);
        float3 world = mul(_RIPAP_CamToWorld, float4(viewDir * e, 1.0)).xyz;

        float3 ray = world - _RIPAP_CamPos.xyz;
        float dist = length(ray);
        float3 dir = ray / max(dist, 1e-3);
        float startD = min(_RIPAP_Ambient.w, dist);
        float d = (dist - startD) * _RIPAP_SunDir.w;
        if (d <= 0.0) return float4(0, 0, 0, 1);

        // The haze starts at "start distance" from the camera: use the height of that point.
        float h0 = max(_RIPAP_CamPos.y + dir.y * startD - _RIPAP_CamPos.w, 0.0);
        float h1 = max(world.y - _RIPAP_CamPos.w, 0.0);
        float pathR = DensityPath(h0, h1, d, _RIPAP_BetaR.w);
        float pathM = DensityPath(h0, h1, d, _RIPAP_BetaMs.w);

        // Map-edge haze: same integral as for the sky, so terrain at the edge and the sky above it match.
        // MapRadius is convex, so along the segment camera -> point it is largest at one of the two ends: when
        // both are inside the start of the ramp every sample is 0 and the 8-sample integral is skipped (an HLSL
        // ternary would evaluate it anyway).
        float edgePath = 0.0;
        [branch] if (_RIPAP_EdgeExt.g > 0.0 && max(MapRadius(_RIPAP_CamPos.xz), MapRadius(world.xz)) > _RIPAP_EdgeExt.w)
            edgePath = EdgePath(dir, dist, hCam, edgeInvH) * _RIPAP_SunDir.w;

        return Shade(dir, pathR, pathM, edgePath);
    }

    // ---------------- Pass 1: sky colour / model colour near the horizon ----------------
    // Model radiance of an infinitely long ray near the ground in direction dir (what the haze tends to far away).
    float3 ModelHorizon(float3 dir)
    {
        float3 ext = _RIPAP_BetaR.rgb + _RIPAP_BetaMe.rgb;
        float3 fR = _RIPAP_BetaR.rgb / max(ext, 1e-9);
        float3 fM = _RIPAP_BetaMs.rgb / max(ext, 1e-9);
        float mu = dot(dir, _RIPAP_SunDir.xyz);
        return _RIPAP_Sun.rgb * (fR * PhaseRayleigh(mu) + fM * PhaseMie(mu, _RIPAP_BetaMe.w))
             + _RIPAP_Ambient.rgb * (fR + fM);
    }

    float4 fragMatch(v2f i) : SV_Target
    {
        float3 sumSky = 0.0, sumModel = 0.0;
        float n = 0.0;
        float dv = 1.0 / 24.0;
        [loop] for (float y = 0.5; y < 24.0; y += 1.0)
        {
            [loop] for (float x = 0.5; x < 32.0; x += 1.0)
            {
                float2 uv = float2(x / 32.0, y / 24.0);
                // Sky here and one sample above and below: the low-resolution colour is not mixed with terrain.
                if (!SkyAt(uv) || !SkyAt(uv + float2(0, dv * 0.5)) || !SkyAt(uv - float2(0, dv * 0.5))) continue;
                float2 ndc = uv * 2.0 - 1.0;
                if (_RIPAP_Flags.y > 0.5) ndc.y = -ndc.y;
                float3 vd = float3((ndc.x + _RIPAP_Proj.z) * _RIPAP_Proj.x, (ndc.y + _RIPAP_Proj.w) * _RIPAP_Proj.y, -1.0);
                float3 dir = normalize(mul((float3x3)_RIPAP_CamToWorld, vd));
                if (dir.y < 0.005 || dir.y > 0.14) continue;   // only the band 0.3-8 degrees above the horizon
                if (dot(dir, _RIPAP_SunDir.xyz) > 0.98) continue;   // not the sun disc and its glow (sunrise, sunset)
                float3 skyCol = tex2Dlod(_RIPAP_Small, float4(uv, 0, 0)).rgb;
                if (_RIPAP_SkyTone.z < 0.999)
                {
                    // The sky-only pass already ran: undo part of it here, so the haze follows only a share of it
                    float fk = _RIPAP_SkyTone.y > 1e-4 ? smoothstep(0.0, _RIPAP_SkyTone.y, dir.y) : 1.0;
                    float k = max(lerp(1.0, _RIPAP_SkyTone.x, fk), 1e-4);
                    skyCol *= pow(k, _RIPAP_SkyTone.z - 1.0);
                }
                sumSky += skyCol;
                sumModel += ModelHorizon(dir);
                n += 1.0;
            }
        }
        if (n < 4.0) return float4(1, 1, 1, 0);   // no horizon sky in view: keep the previous value
        float3 g = clamp(sumSky / max(sumModel, 1e-6), 0.05, 20.0);
        return float4(g, _RIPAP_Match.y);
    }

    // ---------------- Pass 2: physical sky colour ----------------
    // The game's sky shader (Hidden/DayNight/Skybox, variant HDR_OFF: DayNightProperties.m_Tonemapping is never set)
    // computes per channel a single-scattering sky x (Rayleigh with lambda^-4 and a Mie glow, linear in the light),
    // then writes (1 - exp(-x))^2 (_ColorCorrection = (1, 2)): a tone curve made for 8-bit gamma output, applied to each channel on its own. With
    // the exposure the game and Render It! use, blue and then green reach the flat top of that curve while red does
    // not: near the horizon the sky turns a washed-out cyan white, and darkening it (sky-only brightness, local
    // exposure) turns that grey-cyan. High in the sky the square makes the colour deeper than the light it stands for.
    // GameSkyX is the game's x, transcribed from that shader's bytecode: sky, sunset and night-sky terms (the moon,
    // the stars and the sun's disc left out: they are not there by day, or sit in a few pixels).
    float3 GameSkyX(float3 dir)
    {
        float v = max(dir.y + 0.06, 0.06);   // (the game takes it per vertex and interpolates: close enough)
        float pathR = 8.0 / v;
        float pathM = 1.2 / v;
        float3 night = pathR * _NightZenithColor.rgb * (2.0 - _NightZenithColor.rgb * pathR);
        float3 T = exp(-(_BetaR.rgb * pathR + _BetaM.rgb * pathM));
        float3 A = _SkyMultiplier.x * (1.0 - T - T * night) + night * T;
        float mu = dot(dir, _SunDir.xyz);
        float phase = _MiePhase_g.x * pow(max(_MiePhase_g.y - _MiePhase_g.z * mu, 1e-4), -1.5);
        float ax = A.x >= 0.0 ? max(A.x, 1e-6) : min(A.x, -1e-6);   // (as the game: A.x can go below 0 at dusk)
        float3 mie = pathM * A / ax * _MieConst.rgb;   // (the game also takes the sign of the light; + by day)
        float3 x = (1.0 + mu * mu) * _SkyMultiplier.y * (0.75 * A + phase * mie);
        if (_SunDir.y < 0.25) x += _NightHorizonColor.rgb * night;
        return max(x, 0.0);
    }

    // What the sky pixels are multiplied by so that, by day, they hold brightness * x: linear light in the same ratios
    // the game's scattering gives, for AgX (or the screen) to tone map once. A multiplier, not an inverse of the pixel:
    // clouds, the sun's disc and the moon drawn over the sky keep their place in it. Brightness 1/3 keeps the sky about
    // as bright as the game's (from 1 to 80 degrees above the horizon the two stay within +-15%). Faded out with the
    // daylight (none at night, when the moon and the stars, left out of GameSkyX, are the sky).
    float3 PhysicalSkyGain(float3 dir)
    {
        float3 x = GameSkyX(dir);
        float3 c = pow(max((1.0 - exp(-x)) * _ColorCorrection.x, 1e-6), _ColorCorrection.y);
        float3 g = min(_RIPAP_PhysSky.y * x / max(c, 1e-4), 16.0);
        float day = smoothstep(0.6, 1.0, 1.0 - _SkyMultiplier.z);
        return lerp(1.0, g, day * step(1e-4, x.g));   // (no sky parameters from the game: unchanged)
    }

    // ---------------- Pass 2: sky-only brightness ----------------
    // Multiplies only the sky pixels (Blend DstColor Zero): the game's sky can be darkened without touching
    // the light on the city (the game's sky exposure also drives the ambient light). Fades to no change at
    // the horizon over the chosen angle, so the terrain silhouette never sits on a brightness step.
    // Runs before the aerial perspective, so "match the sky colour" measures the darkened sky.
    float4 fragSky(v2f i) : SV_Target
    {
        float2 uv = i.pos.xy * _RIPAP_Texel.xy;
        if (!SkyAt(uv)) discard;                     // not sky: no read-modify-write of the HDR target
        float2 ndc = uv * 2.0 - 1.0;
        if (_RIPAP_Flags.y > 0.5) ndc.y = -ndc.y;
        float3 vd = float3((ndc.x + _RIPAP_Proj.z) * _RIPAP_Proj.x, (ndc.y + _RIPAP_Proj.w) * _RIPAP_Proj.y, -1.0);
        float3 dir = normalize(mul((float3x3)_RIPAP_CamToWorld, vd));
        float f = _RIPAP_SkyTone.y > 1e-4 ? smoothstep(0.0, _RIPAP_SkyTone.y, dir.y) : 1.0;
        float3 g = lerp(1.0, _RIPAP_SkyTone.xxx, f);
        [branch] if (_RIPAP_PhysSky.x > 0.5) g *= PhysicalSkyGain(dir);
        return float4(g, 1.0);
    }
    ENDCG

    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass   // 0 - haze: scene * transmittance + scattered light
        {
            Blend One SrcAlpha, Zero One   // keep destination alpha
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }
        Pass   // 1 - measure sky / model colour into the persistent 1x1 gain (blended over time)
        {
            Blend SrcAlpha OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragMatch
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }
        Pass   // 2 - physical sky colour and sky-only brightness (multiply)
        {
            Blend DstColor Zero
            ColorMask RGB
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragSky
            #pragma target 3.0
            #pragma exclude_renderers d3d9 d3d11_9x gles
            ENDCG
        }
    }
    Fallback Off
}
