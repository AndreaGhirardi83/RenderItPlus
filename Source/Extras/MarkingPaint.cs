// Correct ambient light on the paint of Intersection Marking Tool (IMT), for Render It! Plus. Written from scratch.
//
// IMT draws its lines, crosswalks, arrows and fillers with two shaders of its own, Custom/Marking and Custom/Filler,
// built for the gamma colour space; the game works in linear. They add the light buffer as it is, but pass the
// ambient light a through the sRGB curve first: max(1.055 a^(1/2.4) - 0.055, 0) in place of a. By day a is over 1
// (most of all in blue) and the paint gets less of it than the asphalt around it: where occlusion then takes away
// the ambient light that the asphalt has, the paint has too little to give, blue (then green) goes below zero, and
// orange patches show under shoes and cars. By night a is small and the paint gets too much.
//
// What is missing is known: IMT takes the ambient light of a surface facing up (its decals only turn about the vertical
// axis), so it is one colour for the whole frame, a - curve(a). While the city camera draws, IMT's own materials read
// a copy of the light buffer with that colour added; everything else reads the buffer itself. IMT's files are not
// touched, and nothing is done per marking: about 40 material writes per frame (1.5 microseconds), one full-screen
// copy on the GPU (0.06 ms at 4K, RTX 4070 Ti) and its video memory (66 MB at 4K).
// Tried in Unity 5.6.7 on 2026-12-22: ambient harmonics written on a material are ignored; a light buffer is not, and a
// null one gives the material back the camera's own. Harmonics in the property block work, but would cost CPU time
// for every marking. Made for IMT 1.15: if a later version works in linear, this file must go.
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;

namespace RenderIt.Extras
{
    public class MarkingPaint : MonoBehaviour
    {
        const CameraEvent Event = CameraEvent.BeforeFinalPass;

        Camera cam;
        Material mat;
        Mesh quad;
        CommandBuffer cb;
        RenderTexture copy;
        Material[] paint;
        bool attached, bound, givenUp;
        int failedW, failedH;

        static readonly int idSource = Shader.PropertyToID("_RIPMP_Light"), idTexel = Shader.PropertyToID("_RIPMP_Texel"),
                            idMissing = Shader.PropertyToID("_RIPMP_Missing"), idLightBuffer = Shader.PropertyToID("_LightBuffer");

        void Start()
        {
            cam = GetComponent<Camera>();
            paint = FindPaint();
            Shader shader = paint != null && cam != null ? RenderItPlusBundle.LoadShader("Assets/RenderItPlus/MarkingPaint.shader") : null;
            if (shader == null) { enabled = false; return; }
            mat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            quad = ContactShadows.BuildQuad();
            cb = new CommandBuffer { name = "Render It! Plus - light on Intersection Marking Tool's paint" };
        }

        // IMT's materials (fixed and shared by every marking; loaded before the level)
        static Material[] FindPaint()
        {
            // Not enabled: not even asked (reading the property would run the class's static constructor, 24 textures)
            if (!Loading.StandaloneModEnabled("IntersectionMarkingTool")) return null;
            try
            {
                foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    Type helper = assembly.GetType("IMT.Utilities.RenderHelper", false);
                    PropertyInfo property = helper != null
                        ? helper.GetProperty("DecalMaterials", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic) : null;
                    Material[] all = property != null ? property.GetValue(null, null) as Material[] : null;
                    if (all == null) continue;
                    var found = new List<Material>();
                    foreach (Material m in all)
                        if (m != null && (m.shader.name == "Custom/Marking" || m.shader.name == "Custom/Filler")) found.Add(m);
                    if (found.Count == 0) continue;
                    Debug.Log("[Render It! Plus] Intersection Marking Tool " + assembly.GetName().Version + ": ambient light corrected on its paint (" +
                              found.Count + " materials).");
                    return found.ToArray();
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Render It! Plus] Intersection Marking Tool's paint: ambient light not corrected: " + e.Message);
            }
            return null;
        }

        void OnPreCull()
        {
            if (cb == null) return;
            Unbind();   // (only if the camera's last frame was cut short)
            // Only there does IMT's shader read a linear light buffer and add the ambient light by itself
            if (MasterSwitch.Off || !cam.allowHDR || cam.actualRenderingPath != RenderingPath.DeferredLighting ||
                QualitySettings.activeColorSpace != ColorSpace.Linear)
            {
                Detach();
                Release();
                return;
            }
            // The materials can be loaded again during play (the game restarts its extensions when a mod is added or updated)
            if (paint[0] == null)
            {
                paint = FindPaint();
                if (paint == null) { enabled = false; return; }
            }
            if (!EnsureTexture(cam.pixelWidth, cam.pixelHeight)) { Detach(); return; }
            // Back to the end of the event every frame: the ambient occlusion and the bounce light change the light buffer
            // there too, and add their buffers again whenever they are switched
            Detach();
            cam.AddCommandBuffer(Event, cb);
            attached = true;
            global::GTAO.GTAOBehaviour.UpdateAmbientSH();
        }

        // After every OnPreCull: the ambient light this frame is known (see GTAOBehaviour.OnPreRender)
        void OnPreRender()
        {
            if (!attached) return;
            Color a = global::GTAO.GTAOBehaviour.FlatAmbient ? RenderSettings.ambientSkyColor.linear : global::GTAO.GTAOBehaviour.AmbientUp;
            mat.SetVector(idMissing, new Vector4(Missing(a.r), Missing(a.g), Missing(a.b), 0f));
            Bind(copy);
            bound = true;
        }

        void OnPostRender()
        {
            Unbind();
        }

        static float Missing(float a)
        {
            return a - Mathf.Max(1.055f * Mathf.Pow(Mathf.Max(a, 0f), 0.416666667f) - 0.055f, 0f);
        }

        // For this camera's render only: another camera has its own light buffer
        void Bind(Texture texture)
        {
            for (int i = 0; i < paint.Length; i++)
                if (paint[i] != null) paint[i].SetTexture(idLightBuffer, texture);
        }

        void Unbind()
        {
            if (!bound) return;
            bound = false;
            Bind(null);
        }

        bool EnsureTexture(int w, int h)
        {
            if (copy != null && copy.width == w && copy.height == h && copy.IsCreated()) return true;
            if (w < 8 || h < 8 || (givenUp && w == failedW && h == failedH)) return false;
            Release();
            copy = new RenderTexture(w, h, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
            {
                name = "RIP_MarkingPaintLight",
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            givenUp = !copy.Create();
            if (givenUp)
            {
                failedW = w; failedH = h;
                Release();
                Debug.LogWarning("[Render It! Plus] Intersection Marking Tool's paint: no video memory for the light buffer's copy (" + w + "x" + h + ").");
                return false;
            }
            mat.SetVector(idTexel, new Vector4(1f / w, 1f / h, 0f, 0f));
            cb.Clear();
            cb.SetGlobalTexture(idSource, BuiltinRenderTextureType.PrepassLight);
            cb.SetRenderTarget(copy);
            cb.DrawMesh(quad, Matrix4x4.identity, mat, 0, 0);
            cb.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);   // leave the final pass its own target
            return true;
        }

        void Release()
        {
            if (copy == null) return;
            copy.Release();
            Destroy(copy);
            copy = null;
        }

        void Detach()
        {
            if (attached && cam != null) cam.RemoveCommandBuffer(Event, cb);
            attached = false;
        }

        void OnDisable()
        {
            Unbind();
            Detach();
            Release();
        }

        void OnDestroy()
        {
            if (cb != null) { cb.Release(); cb = null; }
            if (mat != null) Destroy(mat);
            if (quad != null) Destroy(quad);
        }
    }
}
