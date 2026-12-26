// The asphalt laid by hand, for GroundSheen.cs: the props of Ploppable Asphalt, placed as they are or turned into objects of
// Procedural Objects. The game draws them with the shader of the roads, so they carry the same stencil mark, but no network
// tells where they are. Those inside buildings are not looked for, nor the asphalt decals.
//
// Their faces are gathered, each where it stands in the city, in a few meshes that only write a mask, where the picture's point
// is really on the face. No object of the game is drawn again. There are no lanes on them: plain asphalt.
//
// On the main thread, as for the roads: a few objects looked at in each frame, and one mesh made anew when something in it has
// changed. The first round looks at FirstRound times as many in each frame: a few seconds, without a pause.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using ColossalFramework.Math;
using UnityEngine;

namespace RenderIt.Extras
{
    public class GroundSheenSlabs
    {
        // One kind of thing that may be asphalt, in a numbered list of the game or of a mod.
        abstract class Source
        {
            const int PerChunk = 1024, MostCorners = 65000;   // corners of a mesh with 16-bit triangles
            const int MostRead = 500;          // points of models looked at in a frame, more or less
            const int FirstRound = 8;

            uint[] seen = new uint[0];         // what each one looked like when its mesh was built; 0 = not in it
            readonly List<bool> stale = new List<bool>();
            readonly List<List<Mesh>> chunks = new List<List<Mesh>>();
            readonly List<Vector3> corners = new List<Vector3>(), faces = new List<Vector3>();
            readonly List<Vector4> seenFrom = new List<Vector4>();
            readonly List<int> triangles = new List<int>(), order = new List<int>();
            int next, looked;                  // looked = how many in the first round

            /// <summary>How long the list is now; what is past its end is gone.</summary>
            protected abstract int Count { get; }
            protected abstract int PerFrame { get; }

            /// <summary>Points of models that Look has read in this frame.</summary>
            protected int read;

            /// <summary>0 = no asphalt, or not there; else a number that changes when it moves or becomes another.</summary>
            protected abstract uint Look(int i);

            /// <summary>Calls Add with it.</summary>
            protected abstract void Put(int i);

            public void Collect(List<Mesh> all)
            {
                foreach (List<Mesh> chunk in chunks) all.AddRange(chunk);
            }

            /// <summary>Once a frame. True: a mesh has been made or removed.</summary>
            public bool Update()
            {
                int count = Count, end = Mathf.Max(count, chunks.Count * PerChunk);
                bool changed = false;
                int more = looked < end ? FirstRound : 1;
                while (chunks.Count * PerChunk < count)
                {
                    chunks.Add(new List<Mesh>());
                    stale.Add(false);
                }
                if (seen.Length < chunks.Count * PerChunk) Array.Resize(ref seen, chunks.Count * PerChunk);
                read = 0;
                for (int k = Mathf.Min(PerFrame * more, end); k > 0 && read < MostRead * more; k--)
                {
                    if (more > 1) looked++;
                    if (next >= end) next = 0;
                    if ((next < count ? Look(next) : 0u) != seen[next]) stale[next / PerChunk] = true;
                    next++;
                }
                for (int c = 0; c < chunks.Count; c++)
                {
                    if (!stale[c]) continue;
                    stale[c] = false;
                    int had = chunks[c].Count;
                    Build(c, count);
                    changed |= had + chunks[c].Count > 0;
                    break;
                }
                return changed;
            }

            public void Release()
            {
                foreach (List<Mesh> chunk in chunks) Drop(chunk);
                chunks.Clear();
                stale.Clear();
                seen = new uint[0];
                next = looked = 0;
            }

            static void Drop(List<Mesh> chunk)
            {
                foreach (Mesh mesh in chunk) UnityEngine.Object.Destroy(mesh);
                chunk.Clear();
            }

            void Build(int c, int count)
            {
                Drop(chunks[c]);
                for (int i = c * PerChunk; i < (c + 1) * PerChunk; i++)
                {
                    seen[i] = i < count ? Look(i) : 0u;
                    if (seen[i] == 0u) continue;
                    faces.Clear();
                    order.Clear();
                    Put(i);
                    if (faces.Count > MostCorners) continue;
                    if (corners.Count + faces.Count > MostCorners) Close(chunks[c]);
                    int first = corners.Count;
                    corners.AddRange(faces);
                    for (int k = 0; k < faces.Count; k++) seenFrom.Add(from);
                    for (int k = 0; k < order.Count; k++) triangles.Add(first + order[k]);
                }
                Close(chunks[c]);
            }

            void Close(List<Mesh> chunk)
            {
                if (triangles.Count > 0)
                {
                    Mesh mesh = new Mesh { name = "RIP_GroundSheenSlabs", hideFlags = HideFlags.HideAndDontSave };
                    mesh.SetVertices(corners);
                    mesh.SetTangents(seenFrom);
                    mesh.SetTriangles(triangles, 0);
                    mesh.UploadMeshData(true);
                    chunk.Add(mesh);
                }
                corners.Clear();
                seenFrom.Clear();
                triangles.Clear();
            }

            Vector4 from;

            // The road shader, made for the segments of a road, bends these models along a segment of its own that lies from
            // z = 20 to z = -20 (NetProperties.InitializeShaderProperties); Ploppable Asphalt's models are made for it. A square of
            // 16 m, z = 3.608, comes to 8.00 m: the -2.2173 that Procedural Objects uses for its outlines. Larger ones bend.
            static float ShaderZ(float z) { return (0.0025f * z * z - 2.25f) * z; }

            /// <summary>far = the distance from which it is not drawn, 0 = always drawn.</summary>
            protected void Add(Mesh mesh, Vector3 position, Quaternion rotation, float scale, float far)
            {
                if (!mesh.isReadable || mesh.subMeshCount == 0) return;
                mesh.GetVertices(faces);
                mesh.GetTriangles(order, 0);
                for (int k = 0; k < faces.Count; k++)
                {
                    Vector3 v = faces[k];
                    faces[k] = position + rotation * new Vector3(v.x * scale, v.y * scale, ShaderZ(v.z) * scale);
                }
                from = new Vector4(position.x, position.y, position.z, far);
            }
        }

        static uint Mix(uint h, int v) { unchecked { return (h ^ (uint)v) * 16777619u ^ (h >> 15); } }

        static uint Mix(uint h, Vector3 v)
        {
            return Mix(Mix(Mix(h, v.x.GetHashCode()), v.y.GetHashCode()), v.z.GetHashCode());
        }

        enum Kind : byte { Unknown, Other, Model, Asphalt }   // Model = that of asphalt, but not drawn as such (yet)

        // Asphalt by the name of the model, as Ploppable Asphalt itself tells its props apart. Its pavement and the kerbs, cobbles
        // and steps that others have made have the same model as its asphalt, and only their own name to tell them. That mod
        // gives them the road's shader some time after the city has been loaded.
        static Kind KindOf(PropInfo info, Kind known, Shader road)
        {
            if (known == Kind.Unknown)
                known = info != null && info.m_mesh != null && info.m_mesh.name == "ploppableasphalt-prop" &&
                        info.name.IndexOf("asphalt", StringComparison.OrdinalIgnoreCase) >= 0 &&
                        info.name.IndexOf("pavement", StringComparison.OrdinalIgnoreCase) < 0 ? Kind.Model : Kind.Other;
            if (known == Kind.Model && info != null && info.m_material != null && info.m_material.shader == road) known = Kind.Asphalt;
            return known;
        }

        static Shader Road()
        {
            return Shader.Find("Custom/Net/RoadBridge");
        }

        // ---------------- The game's props

        sealed class Props : Source
        {
            readonly PropInstance[] props = PropManager.instance.m_props.m_buffer;
            readonly Kind[] kinds = new Kind[PrefabCollection<PropInfo>.PrefabCount()];
            readonly Shader road = Road();
            readonly float[] scales = PropControlScales();

            protected override int Count { get { return props.Length; } }
            protected override int PerFrame { get { return 256; } }

            // Prop Control lets one change the size of each prop.
            static float[] PropControlScales()
            {
                foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (a.GetName().Name != "PropControl") continue;
                    Type type = a.GetType("PropControl.Patches.PropInstancePatches");
                    FieldInfo field = type != null ? type.GetField("ScalingData", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static) : null;
                    float[] found = field != null ? field.GetValue(null) as float[] : null;
                    if (found != null) return found;
                }
                return new float[0];
            }

            protected override uint Look(int i)
            {
                const PropInstance.Flags There = PropInstance.Flags.Created, Gone = PropInstance.Flags.Deleted | PropInstance.Flags.Hidden | PropInstance.Flags.Blocked;
                if (((PropInstance.Flags)props[i].m_flags & (There | Gone)) != There) return 0u;
                int index = props[i].m_infoIndex;
                if (index >= kinds.Length || kinds[index] == Kind.Other) return 0u;
                if (kinds[index] != Kind.Asphalt) kinds[index] = KindOf(PrefabCollection<PropInfo>.GetPrefab((uint)index), kinds[index], road);
                if (kinds[index] != Kind.Asphalt) return 0u;
                uint h = Mix(Mix(2166136261u, index), props[i].Position);
                h = Mix(h, props[i].m_angle);
                h = Mix(h, (i < scales.Length ? scales[i] : 1f).GetHashCode());
                return h | 1u;
            }

            protected override void Put(int i)
            {
                PropInfo info = PrefabCollection<PropInfo>.GetPrefab((uint)props[i].m_infoIndex);
                // As PropInstance.RenderInstance does
                Randomizer random = new Randomizer(i);
                float scale = info.m_minScale + random.Int32(10000u) * (info.m_maxScale - info.m_minScale) * 0.0001f;
                if (i < scales.Length) scale *= scales[i];
                Add(info.m_mesh, props[i].Position, Quaternion.AngleAxis(props[i].Angle * Mathf.Rad2Deg, Vector3.down), scale, 0f);
            }
        }

        // ---------------- Procedural Objects. Not a reference of this mod: its fields are found by name.

        sealed class Objects : Source
        {
            const float Always = 16001f;     // the distance from which its objects are drawn at any distance
            const int NightOnly = 1;

            readonly FieldInfo logic, options;
            readonly Func<object, IList> list;
            readonly Func<object, float> multiplier;
            readonly Func<object, Vector3> position;
            readonly Func<object, Quaternion> rotation;
            readonly Func<object, Mesh> mesh;
            readonly Func<object, PropInfo> prop;
            readonly Func<object, float> distance;
            readonly Func<object, int> visibility;
            readonly Func<object, object> layer;
            readonly Func<object, bool> hidden;
            readonly List<Vector3> points = new List<Vector3>();
            readonly Dictionary<PropInfo, Kind> kinds = new Dictionary<PropInfo, Kind>();
            readonly Shader road = Road();
            IList objects;
            float times = 1f;                // its slider for all the distances

            Objects(Assembly mod)
            {
                Type one = mod.GetType("ProceduralObjects.Classes.ProceduralObject", true), all = mod.GetType("ProceduralObjects.ProceduralObjectsLogic", true);
                logic = Field(all, "instance");
                list = Getter<IList>(all, "proceduralObjects");
                position = Getter<Vector3>(one, "m_position");
                rotation = Getter<Quaternion>(one, "m_rotation");
                mesh = Getter<Mesh>(one, "m_mesh");
                prop = Getter<PropInfo>(one, "_baseProp");
                distance = Getter<float>(one, "renderDistance");
                visibility = Getter<int>(one, "m_visibility");
                layer = Getter<object>(one, "layer");
                hidden = Getter<bool>(Field(one, "layer").FieldType, "m_isHidden");
                Type render = mod.GetType("ProceduralObjects.Classes.RenderOptions", true);
                options = Field(render, "instance");
                multiplier = Getter<float>(render, "globalMultiplier");
            }

            /// <summary>null = the mod is not there, or not as we know it.</summary>
            public static Objects Find()
            {
                foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (a.GetName().Name != "ProceduralObjects") continue;
                    try
                    {
                        return new Objects(a);
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning("[Render It! Plus] Ground sheen: Procedural Objects not as expected, its asphalt is left out: " + e.Message);
                    }
                }
                return null;
            }

            static FieldInfo Field(Type type, string name)
            {
                FieldInfo field = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);
                if (field == null) throw new MissingFieldException(type.Name, name);
                return field;
            }

            // A compiled one: FieldInfo.GetValue is slow and makes garbage.
            static Func<object, T> Getter<T>(Type type, string name)
            {
                ParameterExpression o = Expression.Parameter(typeof(object), "o");
                return Expression.Lambda<Func<object, T>>(Expression.Convert(Expression.Field(Expression.Convert(o, type), Field(type, name)), typeof(T)), o).Compile();
            }

            protected override int PerFrame { get { return 32; } }

            // Called first in each round.
            protected override int Count
            {
                get
                {
                    object now = logic.GetValue(null), render = options.GetValue(null);
                    objects = now != null ? list(now) : null;
                    if (render != null) times = multiplier(render);
                    return objects != null ? objects.Count : 0;
                }
            }

            protected override uint Look(int i)
            {
                object o = objects[i];
                if (o == null) return 0u;
                PropInfo info = prop(o);
                if ((object)info == null || !Asphalt(info)) return 0u;
                object on = layer(o);
                Mesh model = mesh(o);
                if (model == null || visibility(o) == NightOnly || (on != null && hidden(on))) return 0u;
                Quaternion q = rotation(o);
                uint h = Mix(Mix(2166136261u, model.GetInstanceID()), position(o));
                h = Mix(Mix(h, new Vector3(q.x, q.y, q.z)), q.w.GetHashCode());
                // Its points can be moved one by one, in the same mesh, which is then no longer the prop's
                if ((object)model != (object)info.m_mesh && model.isReadable)
                {
                    model.GetVertices(points);
                    foreach (Vector3 v in points) h = Mix(h, v);
                    read += points.Count;
                }
                return Mix(h, Far(o).GetHashCode()) | 1u;
            }

            protected override void Put(int i)
            {
                object o = objects[i];
                Add(mesh(o), position(o), rotation(o), 1f, Far(o));
            }

            float Far(object o)
            {
                float far = distance(o);
                return far >= Always ? 0f : Mathf.Max(far * times, 0.01f);
            }

            bool Asphalt(PropInfo info)
            {
                Kind kind;
                kinds.TryGetValue(info, out kind);
                if (kind == Kind.Unknown || kind == Kind.Model) kinds[info] = kind = KindOf(info, kind, road);
                return kind == Kind.Asphalt;
            }
        }

        Source[] sources;
        readonly List<Mesh> meshes = new List<Mesh>();

        /// <summary>The meshes to draw.</summary>
        public List<Mesh> Meshes { get { return meshes; } }

        /// <summary>Once a frame. True: the list of meshes has changed, so what draws them must be recorded again.</summary>
        public bool Update()
        {
            if (sources == null)
            {
                Objects objects = Objects.Find();
                sources = objects != null ? new Source[] { new Props(), objects } : new Source[] { new Props() };
            }
            bool changed = false;
            for (int s = 0; s < sources.Length; s++)
            {
                if (sources[s] == null) continue;
                try
                {
                    changed |= sources[s].Update();
                }
                catch (Exception e)
                {
                    // Another version of Procedural Objects, say. Until the option is switched on again
                    Debug.LogWarning("[Render It! Plus] Ground sheen: asphalt laid by hand is left out: " + e);
                    sources[s].Release();
                    sources[s] = null;
                    changed = true;
                }
            }
            if (!changed) return false;
            meshes.Clear();
            foreach (Source source in sources)
                if (source != null) source.Collect(meshes);
            return true;
        }

        public void Release()
        {
            if (sources != null)
                foreach (Source source in sources)
                    if (source != null) source.Release();
            sources = null;
            meshes.Clear();
        }
    }
}
