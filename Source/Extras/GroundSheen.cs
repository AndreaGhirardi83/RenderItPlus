// The sun's sheen on dry asphalt roads (GroundSheen.shader, where the reasons and the formula are). Off by default.
//
// Four command buffers, recorded when the size or, the last one, the list of meshes changes, and attached only while the option is on by day:
//  - on the sun, at LightEvent.AfterScreenspaceMask: copies the sun's shadow mask into a texture of ours;
//  - on the city camera, at BeforeLighting: a copy of the game's normals; and until the mask's copy is made it reads white
//    (no shadows drawn this frame);
//  - on the city camera, at BeforeFinalPass: a mark of the depth in the alpha of that copy, to notice where Real Glass & Water
//    later puts its water into the depth;
//  - on the city camera, at BeforeImageEffectsOpaque: the mask of the asphalt and of its wear (GroundSheenNets.cs), the
//    colour of the asphalt at half size, then the sheen added on the ground's stencil bit. There, and not right after the
//    final pass, so that the bounce light takes its copy of the picture first: the sheen depends on where the camera is, it
//    is not light that the ground sends to the walls. The haze and the image effects come later and see it.
// Per frame: a few material values and a look at some network segments. No draw calls of the scene, nothing on other threads. Off: a few comparisons.
// Rain: the game itself puts a highlight on wet ground; the dry sheen fades out as the ground gets wet, and on soaked ground nothing is attached.
// Not handled: a cookie on the sun (cloud shadows of other mods): the sheen would show through them.
using UnityEngine;
using UnityEngine.Rendering;

namespace RenderIt.Extras
{
    public class GroundSheen : MonoBehaviour
    {
        const int PassMask = 0, PassSheen = 1, PassNets = 2, PassDepth = 3, PassColour = 4, PassSlabs = 5;
        const string BloomSunBuffer = "Physical Bloom - sun mask";
        const int OrderCheckFrames = 300;
        const float LeastRoughness = 0.3f, FaintShadows = 0.05f;
        const float DryAgain = 0.98f;   // of the ground's wetness: under it the sheen comes back after a rain that took it off

        Camera cam;
        Material mat;
        Mesh quad;
        CommandBuffer cbNormals, cbDepth, cbMask, cbSheen;
        RenderTexture mask, normals;
        readonly GroundSheenNets nets = new GroundSheenNets();
        readonly GroundSheenSlabs slabs = new GroundSheenSlabs();
        readonly GroundSheenPictures pictures = new GroundSheenPictures();
        Light sunAttached;
        int sunBufferCount, contactAttachments, nextOrderCheck;
        bool attached, loadFailed, givenUp;
        bool stencil;   // the mask of the asphalt is drawn with the camera's own depth and stencil
        int failedW, failedH;

        static readonly int idMaskSrc = Shader.PropertyToID("_RIPGS_MaskSrc"), idMask = Shader.PropertyToID("_RIPGS_Mask"),
                            idColour = Shader.PropertyToID("_RIPGS_Colour"), idCity = Shader.PropertyToID("_RIPGS_City"),
                            idTexel = Shader.PropertyToID("_RIPGS_Texel"), idProj = Shader.PropertyToID("_RIPGS_Proj"),
                            idCamToWorld = Shader.PropertyToID("_RIPGS_CamToWorld"), idCamPos = Shader.PropertyToID("_RIPGS_CamPos"),
                            idToSun = Shader.PropertyToID("_RIPGS_ToSun"), idSun = Shader.PropertyToID("_RIPGS_Sun"),
                            idSheen = Shader.PropertyToID("_RIPGS_Sheen"), idNets = Shader.PropertyToID("_RIPGS_Nets"),
                            idWorldToClip = Shader.PropertyToID("_RIPGS_WorldToClip"), idAmbient = Shader.PropertyToID("_RIPGS_Ambient"),
                            idNormals = Shader.PropertyToID("_RIPGS_Normals"), idRoads = Shader.PropertyToID("_RIPGS_Roads"),
                            idVary = Shader.PropertyToID("_RIPGS_Vary"), idAsphalt = Shader.PropertyToID("_RIPGS_Asphalt"),
                            idLane = Shader.PropertyToID("_RIPGS_Lane");

        void Awake()
        {
            cam = GetComponent<Camera>();
        }

        // Loaded the first time the option is wanted.
        bool EnsureMaterial()
        {
            if (mat != null) return true;
            if (loadFailed) return false;
            Shader shader = RenderItPlusBundle.LoadShader("Assets/RenderItPlus/GroundSheen.shader");
            if (shader == null) { loadFailed = true; return false; }   // logged by LoadShader
            mat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            mat.SetFloat(idCity, 0f);
            quad = ContactShadows.BuildQuad();
            cbNormals = new CommandBuffer { name = "Render It! Plus - ground sheen, normals" };
            cbDepth = new CommandBuffer { name = "Render It! Plus - ground sheen, depth" };
            cbMask = new CommandBuffer { name = "Render It! Plus - ground sheen, sun mask" };
            cbSheen = new CommandBuffer { name = "Render It! Plus - ground sheen" };
            return true;
        }

        void Record()
        {
            cbSheen.Clear();
            bool any = slabs.Meshes.Count > 0;
            foreach (Mesh mesh in nets.Meshes) any |= mesh != null;
            if (!any) return;   // no asphalt
            cbSheen.GetTemporaryRT(idNets, -1, -1, 0, FilterMode.Point, SmallFormat(), RenderTextureReadWrite.Linear);
            // Cleared alone, then with the camera's own stencil: vehicles and props on the road are not asphalt.
            cbSheen.SetRenderTarget(idNets);
            cbSheen.ClearRenderTarget(false, true, Color.clear);
            if (stencil) cbSheen.SetRenderTarget(idNets, BuiltinRenderTextureType.CameraTarget);
            foreach (Mesh mesh in nets.Meshes)
                if (mesh != null) cbSheen.DrawMesh(mesh, Matrix4x4.identity, mat, 0, PassNets);
            foreach (Mesh mesh in slabs.Meshes) cbSheen.DrawMesh(mesh, Matrix4x4.identity, mat, 0, PassSlabs);
            cbSheen.GetTemporaryRT(idColour, -2, -2, 0, FilterMode.Bilinear, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            cbSheen.Blit(BuiltinRenderTextureType.CameraTarget, idColour, mat, PassColour);
            cbSheen.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);   // with the camera's own depth and stencil
            cbSheen.DrawMesh(quad, Matrix4x4.identity, mat, 0, PassSheen);
            cbSheen.ReleaseTemporaryRT(idColour);
            cbSheen.ReleaseTemporaryRT(idNets);
        }

        static RenderTextureFormat SmallFormat()
        {
            return SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.R8) ? RenderTextureFormat.R8 : RenderTextureFormat.ARGB32;
        }

        static bool On(ModConfig c)
        {
            return c.GroundSheenEnabled && c.GroundSheenStrength > 0f && !MasterSwitch.Off;
        }

        // The debug views of the other effects fill the picture before the sheen is drawn.
        static bool OtherDebugView(ModConfig c)
        {
            global::GTAO.GTAOSettings ao = global::GTAO.GTAOSettings.Instance;
            return (c.PhysicalLightEnabled && c.PhysicalLightDebug >= 2) ||
                   (global::GTAO.GTAOSettings.BounceLightActive &&
                    (c.BounceLightDebug || c.BounceLightDebugLight || (c.BounceLightSunMap && c.BounceLightSunDebug))) ||
                   (ao.Enabled && ao.Debug != global::GTAO.DebugView.Off);
        }

        // The sun, while the sheen has something to do; null = nothing attached, no textures.
        Light Wanted(ModConfig c)
        {
            if (!On(c) || cam == null || OtherDebugView(c)) return null;
            DayNightProperties dnp = DayNightProperties.instance;
            Light sun = dnp != null ? dnp.sunLightSource : null;
            if (sun == null || !sun.isActiveAndEnabled || sun.intensity <= 0f || sun.transform.forward.y >= 0f) return null;
            if (!c.GroundSheenDebug && WeatherManager.instance.m_groundWetness >= (attached ? 1f : DryAgain)) return null;
            // The game's stencil mark and the buffers read here belong to the legacy deferred path
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11 || !cam.allowHDR ||
                cam.actualRenderingPath != RenderingPath.DeferredLighting) return null;
            return EnsureMaterial() ? sun : null;
        }

        // Attached, detached and allocated only here, outside rendering (OnPreCull only moves a buffer to the end of its event).
        void LateUpdate()
        {
            Light sun = Wanted(ModConfig.Instance);
            if (sun == null || !EnsureMask(cam.pixelWidth, cam.pixelHeight))
            {
                Detach();
                // Kept for the morning, and for a comparison with everything off
                if (!ModConfig.Instance.GroundSheenEnabled)
                {
                    nets.Release();
                    slabs.Release();
                    pictures.Release();
                }
                return;
            }
            pictures.Update();
            // A camera that draws only a part (the game's toolbar) of a target of its own (dynamic resolution): its depth may
            // have the whole target's size, and Unity would complain in the log at every frame. The colour around vehicles is then a little off.
            bool pair = cam.targetTexture == null || cam.rect == new Rect(0f, 0f, 1f, 1f);
            bool changed = nets.Update();
            changed |= slabs.Update();
            if (changed || pair != stencil)
            {
                stencil = pair;
                Record();
            }
            AttachSun(sun);
            if (!attached)
            {
                cam.depthTextureMode |= DepthTextureMode.Depth;
                cam.AddCommandBuffer(CameraEvent.BeforeLighting, cbNormals);
                cam.AddCommandBuffer(CameraEvent.BeforeFinalPass, cbDepth);
                cam.AddCommandBuffer(CameraEvent.BeforeImageEffectsOpaque, cbSheen);
                attached = true;
            }
        }

        static RenderTexture NewTexture(int w, int h, RenderTextureFormat format, string name)
        {
            return new RenderTexture(w, h, 0, format, RenderTextureReadWrite.Linear)
            {
                name = name,
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
        }

        bool EnsureMask(int w, int h)
        {
            if (mask != null && mask.width == w && mask.height == h && mask.IsCreated() && normals.IsCreated()) return true;
            if (w < 8 || h < 8 || (givenUp && w == failedW && h == failedH)) return false;
            ReleaseMask();
            mask = NewTexture(w, h, SmallFormat(), "RIP_GroundSheenMask");
            normals = NewTexture(w, h, RenderTextureFormat.ARGB32, "RIP_GroundSheenNormals");
            givenUp = !mask.Create() || !normals.Create();
            if (givenUp)
            {
                failedW = w; failedH = h;
                ReleaseMask();
                Debug.LogWarning("[Render It! Plus] Ground sheen: no video memory for its copies of the shadow mask and of the normals (" + w + "x" + h + ").");
                return false;
            }
            cbNormals.Clear();
            cbNormals.Blit(BuiltinRenderTextureType.PrepassNormalsSpec, normals);
            cbNormals.SetGlobalTexture(idNormals, normals);
            cbNormals.SetGlobalTexture(idMask, Texture2D.whiteTexture);
            cbDepth.Clear();
            cbDepth.SetRenderTarget(normals);
            cbDepth.DrawMesh(quad, Matrix4x4.identity, mat, 0, PassDepth);
            cbDepth.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);   // leave the final pass its own target
            // When the game has drawn the mask it is the active target: bound by name, then copied
            cbMask.Clear();
            cbMask.SetGlobalTexture(idMaskSrc, BuiltinRenderTextureType.CurrentActive);
            cbMask.SetRenderTarget(mask);
            cbMask.DrawMesh(quad, Matrix4x4.identity, mat, 0, PassMask);
            cbMask.SetGlobalTexture(idMask, mask);
            return true;
        }

        // The copy changes the active target, which the buffers after it at the same event follow. So: after everything that
        // draws into the game's mask (contact shadows), and before the bloom's own copy, which may as well read ours (it keeps
        // itself last). Looked at when the number of buffers changes or the contact shadows attach theirs again, and
        // every OrderCheckFrames frames.
        void AttachSun(Light sun)
        {
            if (sun == sunAttached)
            {
                bool check = Time.frameCount >= nextOrderCheck;
                if (sun.commandBufferCount == sunBufferCount && ContactShadows.Attachments == contactAttachments && !check) return;
                if (InOrder(sun))
                {
                    sunBufferCount = sun.commandBufferCount;
                    return;
                }
            }
            DetachSun();
            sun.AddCommandBuffer(LightEvent.AfterScreenspaceMask, cbMask);
            sunAttached = sun;
            sunBufferCount = sun.commandBufferCount;
            contactAttachments = ContactShadows.Attachments;
            nextOrderCheck = Time.frameCount + OrderCheckFrames;
        }

        bool InOrder(Light sun)
        {
            nextOrderCheck = Time.frameCount + OrderCheckFrames;
            contactAttachments = ContactShadows.Attachments;
            CommandBuffer[] list = sun.GetCommandBuffers(LightEvent.AfterScreenspaceMask);
            bool found = false;
            foreach (CommandBuffer b in list)
            {
                if (b == cbMask || b.name == cbMask.name) found = true;
                else if (found && b.name != BloomSunBuffer) return false;
            }
            return found;
        }

        void OnPreCull()
        {
            if (!attached) return;
            ModConfig c = ModConfig.Instance;
            Light sun = sunAttached;
            if (sun == null) return;
            // Back to the end of the event every frame: after the bounce light's copy of the picture, whenever that was added
            float dry = 1f - Mathf.Clamp01(WeatherManager.instance.m_groundWetness);
            cam.RemoveCommandBuffer(CameraEvent.BeforeImageEffectsOpaque, cbSheen);
            cam.AddCommandBuffer(CameraEvent.BeforeImageEffectsOpaque, cbSheen);

            // As Unity gives it to the lighting pass: colour and intensity multiplied before the conversion
            Color light = sun.color * sun.intensity;
            if (QualitySettings.activeColorSpace == ColorSpace.Linear) light = light.linear;
            Vector3 toSun = -sun.transform.forward, position = cam.transform.position;
            Matrix4x4 p = cam.projectionMatrix;
            float roughness = Mathf.Clamp(c.GroundSheenRoughness, LeastRoughness, 1f);
            mat.SetVector(idTexel, new Vector4(1f / cam.pixelWidth, 1f / cam.pixelHeight, 1f / mask.width, 1f / mask.height));
            mat.SetVector(idProj, new Vector4(1f / p.m00, 1f / p.m11, p.m02, p.m12));
            mat.SetMatrix(idCamToWorld, cam.cameraToWorldMatrix);
            mat.SetMatrix(idWorldToClip, GL.GetGPUProjectionMatrix(p, true) * cam.worldToCameraMatrix);
            mat.SetVector(idCamPos, new Vector4(position.x, position.y, position.z, 0f));
            // (shadows too faint to tell from full sun count as none)
            bool shadows = sun.shadows != LightShadows.None && sun.shadowStrength > FaintShadows;
            mat.SetVector(idToSun, new Vector4(toSun.x, toSun.y, toSun.z, shadows ? 1f - Mathf.Clamp01(sun.shadowStrength) : 0f));
            mat.SetVector(idSun, new Vector4(light.r, light.g, light.b, c.GroundSheenDebug ? 1f : 0f));
            mat.SetVector(idSheen, new Vector4(Mathf.Clamp(c.GroundSheenStrength, 0f, 4f) * dry, roughness * roughness,
                                               Mathf.Max(c.GroundSheenSoften, 0f), Mathf.Clamp(c.GroundSheenDetail, 0f, 2f)));
            mat.SetTexture(idRoads, nets.Wear);
            mat.SetTexture(idAsphalt, pictures.Asphalt);
            mat.SetTexture(idLane, pictures.Lane);
            mat.SetFloat(idVary, Mathf.Clamp(c.GroundSheenVariation, 0f, 2f));
            mat.SetFloat(idCity, 1f);
            global::GTAO.GTAOBehaviour.UpdateAmbientSH();
        }

        // After every OnPreCull: the ambient light this frame is known (see GTAOBehaviour.OnPreRender)
        void OnPreRender()
        {
            if (!attached) return;
            // (AmbientUp also while the ambient occlusion makes it flat: it has put the real one back into the light by then)
            Color a = global::GTAO.GTAOBehaviour.AmbientUp;
            mat.SetVector(idAmbient, new Vector4(a.r, a.g, a.b, 0f));
        }

        void OnPostRender()
        {
            if (attached) mat.SetFloat(idCity, 0f);
        }

        void DetachSun()
        {
            // (a destroyed light took its buffer with it)
            if (sunAttached != null) sunAttached.RemoveCommandBuffer(LightEvent.AfterScreenspaceMask, cbMask);
            sunAttached = null;
        }

        void Detach()
        {
            if (!attached && mask == null) return;
            DetachSun();
            if (attached && cam != null)
            {
                cam.RemoveCommandBuffer(CameraEvent.BeforeLighting, cbNormals);
                cam.RemoveCommandBuffer(CameraEvent.BeforeFinalPass, cbDepth);
                cam.RemoveCommandBuffer(CameraEvent.BeforeImageEffectsOpaque, cbSheen);
            }
            attached = false;
            ReleaseMask();
        }

        void ReleaseMask()
        {
            if (mask != null) { mask.Release(); Destroy(mask); }
            if (normals != null) { normals.Release(); Destroy(normals); }
            mask = null;
            normals = null;
        }

        void OnDisable()
        {
            Detach();
            nets.Release();
            slabs.Release();
            pictures.Release();
        }

        void OnDestroy()
        {
            Detach();
            nets.Release();
            slabs.Release();
            pictures.Release();
            if (cbNormals != null) cbNormals.Release();
            if (cbDepth != null) cbDepth.Release();
            if (cbMask != null) cbMask.Release();
            if (cbSheen != null) cbSheen.Release();
            if (mat != null) Destroy(mat);
            if (quad != null) Destroy(quad);
        }
    }
}
