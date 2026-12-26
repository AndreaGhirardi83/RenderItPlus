using HarmonyLib;
using RenderIt.Managers;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;
using UnityEngine.PostProcessing;

namespace RenderIt
{
    [HarmonyPatch(typeof(MaterialFactory), "Get")]
    public static class MaterialFactoryGetPatch
    {
        static bool Prefix(Dictionary<string, Material> ___m_Materials, ref Material __result, string shaderName)
        {
            try
            {
                Material material;

                if (!___m_Materials.TryGetValue(shaderName, out material))
                {
                    // Render It! Plus serves its own copies of the LUT generator (the original plus an AgX branch)
                    // and of the uber shader (built for linear colour space); if its bundle is missing, the original
                    // ones are used and AgX is unavailable.
                    Shader shader = RenderIt.Extras.AgXTonemapper.Replacement(shaderName);
                    if (shader == null) shader = AssetBundleUtils.Find(AssetManager.Instance.AssetBundle, shaderName);

                    if (shader == null)
                        throw new ArgumentException(string.Format("Shader not found ({0})", shaderName));

                    material = new Material(shader)
                    {
                        name = string.Format("PostFX - {0}", shaderName.Substring(shaderName.LastIndexOf("/") + 1)),
                        hideFlags = HideFlags.DontSave
                    };

                    ___m_Materials.Add(shaderName, material);
                }

                __result = material;

                return false;
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] MaterialFactoryGetPatch:Prefix -> Exception: " + e.Message);
                return false;
            }
        }
    }

    // The game works out by itself, from the city camera's size in pixels, the aspect it culls with and gives to its
    // shaders (_ViewportRight): too narrow with dynamic resolution's extra rows. It gets the height in square pixels,
    // the same number at any other time. Called on every frame, and again for the game's thumbnails: dynamic resolution
    // first puts the rows in force or takes them off, by the target the camera has.
    // Patched by itself (Patcher.PatchAll): if it fails, only the extra rows are missing.
    public static class RenderManagerUpdateCameraInfoPatch
    {
        public static bool Applied { get; private set; }
        private static bool _replaced;

        public static void Patch(Harmony harmony)
        {
            Applied = false;
            try
            {
                MethodInfo update = AccessTools.Method(typeof(RenderManager), "UpdateCameraInfo");
                if (update == null) return;
                harmony.Patch(update, transpiler: new HarmonyMethod(typeof(RenderManagerUpdateCameraInfoPatch), nameof(Transpiler)));
                Applied = _replaced;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Render It! Plus] RenderManager.UpdateCameraInfo not patched: " + e.Message);
            }
        }

        public static void Unpatched()
        {
            Applied = false;
        }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo height = AccessTools.PropertyGetter(typeof(Camera), nameof(Camera.pixelHeight));
            MethodInfo squareHeight = AccessTools.Method(typeof(RenderManagerUpdateCameraInfoPatch), nameof(SquareHeight));
            _replaced = false;
            foreach (CodeInstruction instruction in instructions)
            {
                if (instruction.Calls(height))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = squareHeight;
                    _replaced = true;
                }
                yield return instruction;
            }
        }

        public static int SquareHeight(Camera camera)
        {
            RenderIt.Extras.DynamicResolution.SyncRows();
            return CameraUtils.SquareHeight(camera);
        }
    }

    [HarmonyPatch(typeof(DayNightProperties), "UpdateLighting")]
    public static class DayNightPropertiesUpdateLightingPatch
    {
        static void Postfix()
        {
            try
            {
                if (!Loading.InGame) return;    // editors and main menu: the game's own lighting, untouched
                if (MasterSwitch.Off) return;   // everything off: the game's own bias (it recomputes it every frame)

                Profile profile = ProfileManager.Instance.ActiveProfile;   // read once: this runs every frame

                if (profile.SunShadowBiasEnabled)
                {
                    DayNightProperties.instance.sunLightSource.shadowBias = profile.SunShadowBias;
                }

                if (profile.MoonShadowBiasEnabled)
                {
                    DayNightProperties.instance.moonLightSource.shadowBias = profile.MoonShadowBias;
                }
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] DayNightPropertiesUpdateLightingPatch:Postfix -> Exception: " + e.Message);
            }
        }
    }
}
