// "Sun step" for Render It! Plus (written from scratch; tested in game).
//
// The game recomputes the sun rotation every frame: even with the day/night cycle stopped it changes
// by a few hundredths of a degree. The shadow map is a grid seen from the sun, so it slides over the city
// and shadow edges flicker. Here the sun is held until it has moved by at least "step" degrees:
// for almost every frame the shadow map is identical and the flicker disappears. 0 = off.
//
// Applied in two places, both idempotent and allocation-free:
//  - postfix on DayNightProperties.UpdateLighting (right after the game writes the rotation);
//  - LateUpdate of the component on the mod's object, in case the rotation is rewritten elsewhere.
using HarmonyLib;
using UnityEngine;

namespace RenderIt.Extras
{
    public static class SunStep
    {
        static Light _light;
        static Quaternion _held;
        static float _heldBias;
        static bool _hasHeld;

        // Note: in Unity 5.x Quaternion ==/!= have a ~0.16 degree tolerance and Quaternion.Angle cannot resolve
        // angles below ~0.06 degrees (float precision of the dot product). So we compare the forward and up
        // vectors (roll also rotates the shadow-map grid) and always rewrite the rotation.
        public static void Apply()
        {
            // Editors (and the main menu) or everything off: the game moves the sun itself
            if (!Loading.InGame || MasterSwitch.Off) { _hasHeld = false; return; }
            float step = ModConfig.Instance.SunStepDegrees;
            // Off (also NaN from a hand-edited file): nothing read or held; the first frame with a step holds the sun
            if (!(step > 0f)) { _hasHeld = false; return; }
            DayNightProperties dnp = DayNightProperties.instance;
            Light sun = dnp != null ? dnp.sunLightSource : null;
            if (sun == null) { _hasHeld = false; return; }

            Transform t = sun.transform;
            Quaternion current = t.rotation;
            float bias = sun.shadowBias;
            if (sun != _light || !_hasHeld)
            {
                _light = sun;
                Hold(current, bias);
                return;
            }

            float chord = 2f * Mathf.Sin(0.5f * step * Mathf.Deg2Rad);   // distance between unit vectors at that angle
            float limit = chord * chord;
            Vector3 df = current * Vector3.forward - _held * Vector3.forward;
            Vector3 du = current * Vector3.up - _held * Vector3.up;
            // A large bias change is intentional (profile, slider): follow it at once; a small one follows the sun.
            bool biasJump = Mathf.Abs(bias - _heldBias) > 0.02f * Mathf.Max(Mathf.Abs(_heldBias), 0.01f);

            if (df.sqrMagnitude >= limit || du.sqrMagnitude >= limit)
            {
                Hold(current, bias);          // the sun has moved enough: take a step
                return;
            }
            t.rotation = _held;               // still within the step: stay where it was
            // With "Override shadow bias" the game no longer recomputes it: any change is the user's, follow it.
            if (biasJump || RenderIt.Managers.ProfileManager.Instance.ActiveProfile.SunShadowBiasEnabled) _heldBias = bias;
            else sun.shadowBias = _heldBias;  // also the bias the game recomputes from the sun height
        }

        static void Hold(Quaternion rotation, float bias)
        {
            _held = rotation;
            _heldBias = bias;
            _hasHeld = true;
        }

        public static void Reset()
        {
            _hasHeld = false;
            _light = null;
        }
    }

    [HarmonyPatch(typeof(DayNightProperties), "UpdateLighting")]
    public static class SunStepUpdateLightingPatch
    {
        // In Harmony 2 postfixes run from highest to lowest priority: Last = after other mods.
        [HarmonyPriority(Priority.Last)]
        static void Postfix()
        {
            SunStep.Apply();
        }
    }

    public class SunStepController : MonoBehaviour
    {
        void LateUpdate()
        {
            SunStep.Apply();
        }

        void OnDestroy()
        {
            SunStep.Reset();
        }
    }
}
