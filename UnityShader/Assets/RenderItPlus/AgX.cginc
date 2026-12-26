// AgX-style tonemapper for Render It! Plus. Written from scratch, MIT.
//
// Used by PPv1/LutGenAgX.shader (a copy of PostProcessing v1's LUT generator with an extra TONEMAPPING_AGX branch):
// AgX is baked into the colour grading LUT, so it costs nothing per frame. It runs on the graded scene colour
// before PostProcessing's YRGB curves, which clamp to 0-1.
//
// AgX (Troy Sobotka's idea, as in Blender 4): the colour is pulled slightly towards white by an "inset" matrix
// (very saturated lights desaturate gracefully instead of skewing in hue), encoded as log2 between -12.47 and
// +4.03 stops, passed through a sigmoid, and the inset is undone. The sigmoid is our own tunable curve (pivot =
// middle grey 0.18 -> 0.5 encoded, slope 1.92, toe power 3.5, shoulder power 5.1), fitted to the shape of
// Blender's base contrast within 0.01, and normalised so 0 -> 0 and the top of the range -> 1.
#ifndef RIP_AGX_INCLUDED
#define RIP_AGX_INCLUDED

// x = shadow lift (linear, after the exposure: opens the very dark sky-lit shadows of CS1 that the AgX toe crushes;
//     black stays black, see AgXTonemap), y = extra saturation (1 = none),
// z = exposure (EV) before AgX, w = toe power (0 = default 3.5; lower = the darks reach black more gradually)
float4 _RIPAGX_Params;
// x = shadow saturation: 1 = AgX as designed (its per-channel toe adds saturation to the darks, up to 1.2-1.5x),
//     0 = the darks keep the scene's colours, as a camera does (see AgXTonemap)
float4 _RIPAGX_Params2;

#define AGX_MIN_EV (-12.47393)
#define AGX_MAX_EV (4.026069)

static const float3x3 AgXInset = float3x3(
    0.842479062253094, 0.0784335999999992, 0.0792237451477643,
    0.0423282422610123, 0.878468636469772, 0.0791661274605434,
    0.0423756549057051, 0.0784336, 0.879142973793104);
static const float3x3 AgXOutset = float3x3(
    1.19687900512, -0.09802088114, -0.09902974408,
    -0.052896851757, 1.151903129904, -0.098961176845,
    -0.052971635514, -0.098043450117, 1.151073672641);

float3 AgXSigmoidRaw(float3 x, float toePower)
{
    const float p = 0.6060606;   // (log2(0.18) - min) / (max - min)
    const float y0 = 0.5;
    const float s = 1.92;
    float3 d = x - p;
    float3 below = step(d, 0.0);            // 1 below the pivot (toe), 0 above (shoulder)
    float3 lim = lerp(1.0 - y0, y0, below);
    float3 pw = lerp(5.1, toePower, below);
    float3 u = abs(d) * s / lim;
    return y0 + sign(d) * lim * u / pow(1.0 + pow(u, pw), 1.0 / pw);
}

// Toe power 3.5 = the Blender-like base curve: steep toe, everything under ~0.3% of white ends in the first 1-2
// levels of 8 bits. Lower values reach black more gradually (2.0: 0.4% linear -> level 9 instead of 3) while middle
// grey gets a little darker (8-bit level 128 -> 123 at 2.0, 118 at 1.5). Baked into the LUT: no per-frame cost.
float3 AgXSigmoid(float3 x)
{
    float toePower = _RIPAGX_Params.w > 0.0 ? clamp(_RIPAGX_Params.w, 1.2, 3.5) : 3.5;
    // Normalise so 0 -> 0 and 1 -> 1 (for 3.5: sigmoid(0) = 0.00719, sigmoid(1) = 0.98892)
    float lo = AgXSigmoidRaw(float3(0, 0, 0), toePower).x;
    float hi = AgXSigmoidRaw(float3(1, 1, 1), toePower).x;
    return (AgXSigmoidRaw(x, toePower) - lo) / (hi - lo);
}

float3 AgXTonemap(float3 c)
{
    // Shadow lift k with a black point: c + k * c^2 / (c^2 + t^2), t = 0.15 k. Ordinary shadows get the full
    // lift k (same as a flat veil), values far below t (under a car, deep AO corners) fade to no lift,
    // so pure black stays black.
    c = max(c, 0.0) * exp2(_RIPAGX_Params.z);
    float3 scene = c;   // scene colour after the exposure, before the lift (see "Darks like a camera" below)
    float k = max(_RIPAGX_Params.x, 0.0);
    float t = 0.15 * k;
    c += k * c * c / (c * c + t * t + 1e-12);
    c = mul(AgXInset, max(c, 0.0));
    c = clamp(log2(max(c, 1e-10)), AGX_MIN_EV, AGX_MAX_EV);
    c = (c - AGX_MIN_EV) / (AGX_MAX_EV - AGX_MIN_EV);
    c = AgXSigmoid(c);

    float sat = _RIPAGX_Params.y;
    float luma = dot(c, float3(0.2126, 0.7152, 0.0722));
    c = luma + sat * (c - luma);

    c = mul(AgXOutset, c);
    c = saturate(pow(max(c, 0.0), 2.2));   // the encoded value is ~gamma 2.2: back to linear, as the LUT expects

    // Darks like a camera: the curve applied to each channel is steepest in the toe, where it spreads the channels
    // apart and adds saturation (1.1-1.5x from 2 to 8 stops under mid grey; Blender's AgX does the same). A linear
    // sensor keeps the ratios between the channels. So in the darks the colour is never more saturated than the
    // scene (taken after the exposure, before the shadow lift): where the curve added saturation, the result moves
    // to the scene colour scaled to AgX's own luminance (same brightness, the scene's hue and saturation). Where AgX
    // is already less saturated than the scene (the lift's neutral veil, mid tones) it stays as it is. Full while the
    // brightest channel is 1 stop or more under mid grey, none from mid grey up: highlights and their path to white
    // are untouched. Baked into the LUT: no per-frame cost.
    float keep = 1.0 - saturate(_RIPAGX_Params2.x);
    if (keep > 0.0)
    {
        const float3 W = float3(0.2126, 0.7152, 0.0722);
        float yIn = dot(scene, W);
        float yOut = dot(c, W);
        float3 cam = scene * (yOut / max(yIn, 1e-10));
        cam = yOut + sat * (cam - yOut);
        // Out of range (only very saturated colours near the end of the blend): towards grey at the same luminance
        float top = max(max(cam.r, cam.g), cam.b);
        if (top > 1.0) cam = yOut + (cam - yOut) * (1.0 - yOut) / max(top - yOut, 1e-6);
        // "Dark" by the brightest channel, not by luminance: a saturated blue or purple light has a low luminance
        // but is bright, and keeps AgX's path to white
        float lv = max(max(scene.r, scene.g), scene.b);
        float w = keep * (1.0 - smoothstep(-1.0, 0.0, log2(max(lv, 1e-10) / 0.18)));
        // Only to take away what the curve added: where AgX is already less saturated than the scene (towards
        // mid grey and above) it is kept as it is
        cam = saturate(cam);
        float sC = (max(max(c.r, c.g), c.b) - min(min(c.r, c.g), c.b)) / max(max(max(c.r, c.g), c.b), 1e-10);
        float sM = (max(max(cam.r, cam.g), cam.b) - min(min(cam.r, cam.g), cam.b)) / max(max(max(cam.r, cam.g), cam.b), 1e-10);
        w *= saturate((sC - sM) * 50.0);
        c = lerp(c, cam, w);
    }
    return c;
}

#endif
