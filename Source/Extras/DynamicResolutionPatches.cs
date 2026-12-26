using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;

namespace RenderIt.Extras
{
    // Three assumptions of the game that dynamic resolution breaks when its target is not of the screen's size. The calls
    // replaced here give the game's own result at any other time. Each method is patched by itself (from
    // Patcher.PatchAll): if one fails, only that point is missing.
    // - Camera.main and the "MainCamera" tag are the presenter's, which has none of the components some code looks for on
    //   the city camera: a LUT chosen, the cinematic camera, following a line's stop or vehicle, other mods' ICamera. Some keep
    //   what they found, and would be left with a presenter that is gone or no longer moves (rain, info panels). The tools
    //   ask again on every frame and want the presenter: not patched.
    // - The underground view is rendered at the screen's size, and placed by the size of the image it goes on.
    // - The game's own antialiasing ("Default") works at the screen's size: the extra pixels were thrown away there.
    public static class DynamicResolutionPatches
    {
        public static void Patch(Harmony harmony)
        {
            Patch(harmony, typeof(ColorCorrectionManager), "SetLUT", nameof(CityCameraTranspiler));
            Patch(harmony, typeof(CinematicCameraController), "SetUIVisible", nameof(CityCameraTranspiler));
            Patch(harmony, typeof(CinematicCameraPanel), "Start", nameof(CityCameraTranspiler));
            Patch(harmony, typeof(CityServiceWorldInfoPanel), "Start", nameof(CityCameraTranspiler));
            Patch(harmony, typeof(WorldInfoPanel), "Start", nameof(CityCameraTranspiler));
            Patch(harmony, typeof(RainParticleProperties), "GetCamera", nameof(CityCameraTranspiler));
            Patch(harmony, typeof(PublicTransportStopButton), "get_cameraController", nameof(CityCameraTranspiler));
            Patch(harmony, typeof(PublicTransportVehicleButton), "get_cameraController", nameof(CityCameraTranspiler));
            Patch(harmony, typeof(ManagersWrapper), "get_camera", nameof(CityCameraTranspiler));
            // The camera going to the rocket when it is launched
            Patch(harmony, AccessTools.Inner(typeof(RocketLaunchAI), "<BeginEvent>c__AnonStorey0"), "<>m__0", nameof(CityCameraTranspiler));
            Patch(harmony, typeof(OverlayEffect), "OnRenderImage", nameof(UndergroundTranspiler));
            Patch(harmony, typeof(SMAA), "OnRenderImage", nameof(GameAntialiasingTranspiler));
        }

        private static void Patch(Harmony harmony, Type type, string name, string transpiler)
        {
            try
            {
                MethodInfo method = type != null ? AccessTools.Method(type, name) : null;
                if (method != null) harmony.Patch(method, transpiler: new HarmonyMethod(typeof(DynamicResolutionPatches), transpiler));
                else Debug.LogWarning("[Render It! Plus] Dynamic resolution: the game's " + name + " not found");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Render It! Plus] Dynamic resolution: the game's " + name + " not patched: " + e.Message);
            }
        }

        private static IEnumerable<CodeInstruction> CityCameraTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo main = AccessTools.PropertyGetter(typeof(Camera), nameof(Camera.main));
            MethodInfo find = AccessTools.Method(typeof(GameObject), nameof(GameObject.FindGameObjectWithTag));
            foreach (CodeInstruction instruction in instructions)
            {
                if (instruction.Calls(main)) instruction.operand = AccessTools.Method(typeof(DynamicResolutionPatches), nameof(MainCamera));
                else if (instruction.Calls(find)) instruction.operand = AccessTools.Method(typeof(DynamicResolutionPatches), nameof(FindMainCamera));
                yield return instruction;
            }
        }

        public static Camera MainCamera()
        {
            Camera city = DynamicResolution.ReplacedMainCamera;
            return city != null ? city : Camera.main;
        }

        // The tag is always "MainCamera" in the methods patched
        public static GameObject FindMainCamera(string tag)
        {
            Camera city = DynamicResolution.ReplacedMainCamera;
            return city != null ? city.gameObject : GameObject.FindGameObjectWithTag(tag);
        }

        // OnRenderImage(source, destination): only the size of the source changes, not the underground image's
        private static IEnumerable<CodeInstruction> UndergroundTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo width = AccessTools.PropertyGetter(typeof(Texture), nameof(Texture.width));
            MethodInfo height = AccessTools.PropertyGetter(typeof(Texture), nameof(Texture.height));
            bool source = false;   // the previous instruction loaded the source
            foreach (CodeInstruction instruction in instructions)
            {
                if (source && instruction.Calls(width)) Replace(instruction, nameof(WidthOnScreen));
                else if (source && instruction.Calls(height)) Replace(instruction, nameof(HeightOnScreen));
                source = instruction.opcode == OpCodes.Ldarg_1;
                yield return instruction;
            }
        }

        public static int WidthOnScreen(Texture source)
        {
            return Mathf.RoundToInt(source.width / DynamicResolution.TargetOverScreen.x);
        }

        public static int HeightOnScreen(Texture source)
        {
            return Mathf.RoundToInt(source.height / DynamicResolution.TargetOverScreen.y);
        }

        private static IEnumerable<CodeInstruction> GameAntialiasingTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo width = AccessTools.PropertyGetter(typeof(Screen), nameof(Screen.width));
            MethodInfo height = AccessTools.PropertyGetter(typeof(Screen), nameof(Screen.height));
            foreach (CodeInstruction instruction in instructions)
            {
                bool isWidth = instruction.Calls(width);
                if (isWidth || instruction.Calls(height))
                {
                    // The source is passed to the replacement; it takes over the jumps to this point
                    CodeInstruction source = new CodeInstruction(OpCodes.Ldarg_1);
                    source.labels.AddRange(instruction.labels);
                    instruction.labels.Clear();
                    yield return source;
                    Replace(instruction, isWidth ? nameof(AntialiasingWidth) : nameof(AntialiasingHeight));
                }
                yield return instruction;
            }
        }

        public static int AntialiasingWidth(Texture source)
        {
            return DynamicResolution.TargetOverScreen == Vector2.one ? Screen.width : source.width;
        }

        public static int AntialiasingHeight(Texture source)
        {
            return DynamicResolution.TargetOverScreen == Vector2.one ? Screen.height : source.height;
        }

        private static void Replace(CodeInstruction instruction, string method)
        {
            instruction.opcode = OpCodes.Call;
            instruction.operand = AccessTools.Method(typeof(DynamicResolutionPatches), method);
        }
    }
}
