// The part of Unity Post-processing Stack v1's Uber Shader that Render It! Plus uses: colour grading (the LUT) and
// dithering (MIT, (c) Unity Technologies, see LICENSE-PostProcessing.txt), for a game in linear colour space.
//
// Why a copy: the Uber Shader in Render It!'s own bundle was built in a Unity project set to gamma colour space, so
// every variant of it has the gamma branches compiled in. Cities: Skylines is linear: that shader raised the scene to
// ~2.2 before the LUT and undid it afterwards. Tonemappers worked on the wrong values, everything under ~2% of white
// ended at 0 (even with no tonemapper) and the dithering noise was added to linear values, far too strong in the darks.
//
// Not here, because Render It! Plus never turns them on: auto exposure, bloom, depth of field, chromatic aberration,
// vignette, grain, user LUT and the log debug view.
Shader "Hidden/RenderItPlus/Uber Linear"
{
    Properties
    {
        _MainTex ("", 2D) = "white" {}   // declared: Graphics.Blit gives its source only to a declared _MainTex
    }

    CGINCLUDE

        #pragma target 3.0
        #pragma multi_compile __ COLOR_GRADING
        #pragma multi_compile __ DITHERING

        #include "UnityCG.cginc"
        #include "Common.cginc"
        #include "ColorGrading.cginc"

        half _ExposureEV;
        sampler2D _LogLut;
        half3 _LogLut_Params;     // 1 / lut_width, 1 / lut_height, lut_height - 1

        sampler2D _DitheringTex;
        float4 _DitheringCoords;

        float3 EncodeSRGB(float3 c)
        {
            c = max(c, 0.0);
            return lerp(1.055 * pow(max(c, 1e-6), 1.0 / 2.4) - 0.055, c * 12.92, step(c, 0.0031308));
        }

        float3 DecodeSRGB(float3 c)
        {
            c = max(c, 0.0);
            return lerp(pow((c + 0.055) / 1.055, 2.4), c / 12.92, step(c, 0.04045));
        }

        half4 FragUber(VaryingsDefault i) : SV_Target
        {
            float3 color = tex2D(_MainTex, i.uvSPR).rgb;

        #if COLOR_GRADING
            // The LUT is indexed in LogC, blue along the strip
            half3 logC = saturate(LinearToLogC(max(color, 0.0) * _ExposureEV));
            color = saturate(ApplyLut2d(_LogLut, logC, _LogLut_Params));
        #endif

        #if DITHERING
            // Triangular noise of +-1/255 on the encoded value, which is what the screen rounds to 8 bits
            float noise = tex2D(_DitheringTex, i.uv * _DitheringCoords.xy + _DitheringCoords.zw).a * 2.0 - 1.0;
            noise = sign(noise) * (1.0 - sqrt(1.0 - abs(noise)));
            color = DecodeSRGB(EncodeSRGB(color) + noise / 255.0);
        #endif

            return half4(color, 1.0);
        }

    ENDCG

    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        // (0)
        Pass
        {
            CGPROGRAM

                #pragma vertex VertDefault
                #pragma fragment FragUber

            ENDCG
        }
    }
}
