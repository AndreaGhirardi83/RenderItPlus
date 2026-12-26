using HarmonyLib;
using RenderIt.Helpers;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;
using UnityEngine.Rendering;

namespace RenderIt.Extras
{
    // Real Glass & Water makes its buffers as large as the city camera's target, so with dynamic resolution above the
    // screen's size they grow with it. Those of its reflections do not need to: its shaders read them by position on the
    // screen and expect a camera that renders larger than they are (Real Glass & Water 2.0.2). Here they stay as large as
    // the view on the screen: the finished picture the glass reflects, the glass's reflection with its history, and the city in the
    // water. Its other buffers follow the target: the frame reads the water's depth copies pixel for pixel, the scene's copy is what is
    // seen through the panes, and the reflection's rays are traced on its depth.
    public static class RealGlassScreenSize
    {
        // Every buffer above is patched
        private static bool _applied;
        private static bool _replaced;
        // Active at Real Glass's last update
        private static bool _wasActive;

        // The option can work: Real Glass is enabled, in a version whose buffers were found
        public static bool Available
        {
            get { return _applied && OtherMods.RealGlass != null; }
        }

        public static bool Active
        {
            get { return Available && ModConfig.Instance.DynamicResolutionGlassAtScreenSize; }
        }

        public static void Patch(Harmony harmony, Assembly realGlass)
        {
            _applied = false;
            try
            {
                Type screen = realGlass.GetType("RealGlass.Glass.GlassScreen", true);
                Type reflection = realGlass.GetType("RealGlass.Glass.GlassPrePass", true);
                Type water = realGlass.GetType("RealGlass.Water.WaterCityReflection", true);
                MethodInfo update = Method(screen, "Update");
                MethodInfo finished = Method(screen, "AttachFinished");
                MethodInfo reflectionTargets = Method(reflection, "Attach");
                MethodInfo waterTargets = Method(water, "Attach", typeof(Camera), typeof(bool));

                _replaced = false;
                harmony.Patch(waterTargets, transpiler: Own(nameof(WaterTranspiler)));
                harmony.Patch(reflectionTargets, prefix: Own(nameof(ReflectionPrefix)));
                harmony.Patch(finished, prefix: Own(nameof(FinishedPrefix)), postfix: Own(nameof(FinishedPostfix)));
                harmony.Patch(update, prefix: Own(nameof(UpdatePrefix)));
                _applied = _replaced;
                if (!_applied) Debug.LogWarning("[Render It! Plus] Dynamic resolution: the size of Real Glass's water reflection not found: another version of that mod?");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Render It! Plus] Dynamic resolution: Real Glass's reflections follow the rendered size, not patched: " + e.Message);
            }
        }

        public static void Unpatched()
        {
            _applied = false;
            _wasActive = false;
        }

        private static MethodInfo Method(Type type, string name, params Type[] parameters)
        {
            MethodInfo method = AccessTools.Method(type, name, parameters.Length > 0 ? parameters : null);
            if (method == null) throw new MissingMethodException(type.FullName, name);
            return method;
        }

        private static HarmonyMethod Own(string name)
        {
            return new HarmonyMethod(typeof(RealGlassScreenSize), name);
        }

        // Pixels on the screen of a length in pixels of the target; never more than the target has
        private static int OnScreen(int pixels, float targetOverScreen)
        {
            return Active && targetOverScreen > 1f ? Mathf.Max(Mathf.RoundToInt(pixels / targetOverScreen), 1) : pixels;
        }

        public static int Width(Camera camera)
        {
            return OnScreen(camera.pixelWidth, DynamicResolution.TargetOverScreen.x);
        }

        public static int Height(Camera camera)
        {
            return OnScreen(camera.pixelHeight, DynamicResolution.TargetOverScreen.y);
        }

        // GlassScreen.Update, on every frame: it makes its buffers again when the size differs from the last one, which is
        // forgotten when the option changes.
        private static void UpdatePrefix(ref int ____width)
        {
            if (_wasActive == Active) return;
            _wasActive = Active;
            ____width = 0;
        }

        // GlassScreen.AttachFinished makes the finished picture, if there is none, from the size in these fields
        private static void FinishedPrefix(CommandBuffer ____finishedBuffer, ref int ____width, ref int ____height, out int[] __state)
        {
            __state = null;
            if (____finishedBuffer != null || !Active) return;
            __state = new[] { ____width, ____height };
            Vector2 scale = DynamicResolution.TargetOverScreen;
            ____width = OnScreen(____width, scale.x);
            ____height = OnScreen(____height, scale.y);
        }

        private static void FinishedPostfix(ref int ____width, ref int ____height, int[] __state)
        {
            if (__state == null) return;
            ____width = __state[0];
            ____height = __state[1];
        }

        // GlassPrePass.Attach(camera, at, width, height)
        private static void ReflectionPrefix(ref int width, ref int height)
        {
            Vector2 scale = DynamicResolution.TargetOverScreen;
            width = OnScreen(width, scale.x);
            height = OnScreen(height, scale.y);
        }

        // WaterCityReflection.Attach(camera, reflect), on every frame: it compares its buffers with the camera's size
        private static IEnumerable<CodeInstruction> WaterTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo width = AccessTools.PropertyGetter(typeof(Camera), nameof(Camera.pixelWidth));
            MethodInfo height = AccessTools.PropertyGetter(typeof(Camera), nameof(Camera.pixelHeight));
            foreach (CodeInstruction instruction in instructions)
            {
                bool isWidth = instruction.Calls(width);
                if (isWidth || instruction.Calls(height))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = AccessTools.Method(typeof(RealGlassScreenSize), isWidth ? nameof(Width) : nameof(Height));
                    _replaced = true;
                }
                yield return instruction;
            }
        }
    }
}
