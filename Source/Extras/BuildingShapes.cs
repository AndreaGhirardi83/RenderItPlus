// Building shapes for the bounce light of Render It! Plus ("Real building shapes"). Written from scratch.
//
// The bounce light only sees the front of things. To know where a building ends behind its visible face, the
// buildings' low-detail models (the meshes the game itself draws far away, BuildingInfoBase.m_lodMeshData: plain
// arrays, a few dozen triangles each) are put together in world space, one mesh per 256 m block of the city, and
// BounceLight draws the blocks in view into a small texture (passes 21 and 11 of BounceLight.shader).
// Many of those models are open underneath, or stand on a plane as wide as their lot: each one gets a floor of
// its own, 1 m above its base, a copy of its roofs seen from below (so it follows the plan of the building,
// courtyards included): a line of sight that enters a building from above always finds where it ends. Its vertices
// are marked in the mesh's colours: the shader must not take it for a face that something sees.
//
// Main-thread cost. Per frame: one loop over the blocks around the camera (a sphere against the view frustum
// each, the same number whatever the size of the city) and a comparison with the blocks drawn last frame; the
// buffer that draws them is recorded again only when that set changes (two DrawMesh per mesh, one for each of the
// two passes; typically 20-80 meshes). No allocations. The work that grows with the city (reading the buildings,
// noticing changes, building the vertex lists) runs on a thread of its own, once a second.
// The main thread only hands a finished block to the GPU, at most one block per frame, when one of its buildings
// appeared, changed or went away (and once for every block after switching on).
// Buildings only, and only those the game has a low-detail model for; sub-meshes, props, trees, networks and
// procedural objects keep the depth the bounce light estimates from their width on screen, 2 m at most (pass 20).
using System;
using System.Collections.Generic;
using System.Threading;
using ColossalFramework;
using UnityEngine;
using UnityEngine.Rendering;

namespace RenderIt.Extras
{
    public class BuildingShapes
    {
        // The city is 17280 m wide. A block's mesh is sent to the GPU again whole when one of its buildings
        // changes: small blocks keep that cheap.
        const float CellSize = 256f, HalfWorld = 8640f;
        const int GridSize = 68;
        // Unity 5.6 meshes have 16-bit indices
        const int MaxVertices = 65000;
        const int ScanIntervalMs = 1000;
        // The floor added to every model: its faces that look up and lie above BodyHeight (the roofs; not the lot
        // plane on the ground), copied at FloorHeight above the model's origin, looking down
        const float FloorHeight = 1f, BodyHeight = 2f;

        // One mesh's worth of a block. The lists are reused: after the first blocks nothing is allocated.
        class Part
        {
            public readonly List<Vector3> Vertices = new List<Vector3>(8192);
            // red: 255 = the model, 0 = the floor added to it
            public readonly List<Color32> Colors = new List<Color32>(8192);
            public readonly List<int> Triangles = new List<int>(16384);
        }

        // A prefab's low-detail model with its floor: whole triangles with valid corners only
        class Shape
        {
            public Vector3[] Vertices;
            public int[] Triangles;
            public int ModelVertices;       // the floor's vertices come after these
        }

        // The thread and everything it owns. A new one for every Start: a stopped thread that has not noticed yet
        // cannot touch the next one's data.
        class Worker
        {
            public volatile bool Run = true;
            public volatile string Error;
            // The finished block waiting for the main thread: Cell >= 0 while Parts[0 .. PartCount - 1], Min and
            // Max are ready. The thread fills them only while Cell < 0, the main thread reads them only while
            // Cell >= 0.
            public volatile int Cell = -1;
            public readonly List<Part> Parts = new List<Part>();
            public int PartCount;
            public Vector3 Min, Max;
            // True once every block has been handed over at least once
            public volatile bool Complete;

            readonly Building[] buildings;
            readonly uint[] built = new uint[GridSize * GridSize];      // signature of each block as last handed over
            readonly uint[] scanned = new uint[GridSize * GridSize];
            readonly Dictionary<int, Shape> shapes = new Dictionary<int, Shape>();
            // Scratch of ShapeOf: the model being put together, and where each of its vertices has its floor copy
            readonly List<Vector3> modelVertices = new List<Vector3>(1024);
            readonly List<int> modelTriangles = new List<int>(2048);
            int[] floorCopy = new int[1024];

            public Worker(Building[] buildings)
            {
                this.buildings = buildings;
            }

            public void Work()
            {
                try
                {
                    while (Run)
                    {
                        Scan();
                        for (int cell = 0; cell < scanned.Length && Run; cell++)
                        {
                            if (scanned[cell] == built[cell]) continue;
                            Build(cell);
                            built[cell] = scanned[cell];
                            Cell = cell;
                            while (Run && Cell >= 0) Thread.Sleep(2);
                        }
                        Complete = true;
                        for (int waited = 0; waited < ScanIntervalMs && Run; waited += 50) Thread.Sleep(50);
                    }
                }
                catch (Exception e)
                {
                    Error = e.ToString();
                }
            }

            // A building whose low-detail model stands where the game draws it: finished and not collapsed
            static bool Standing(Building.Flags flags)
            {
                const Building.Flags mask = Building.Flags.Created | Building.Flags.Deleted | Building.Flags.Completed | Building.Flags.Collapsed;
                return (flags & mask) == (Building.Flags.Created | Building.Flags.Completed);
            }

            static int CellOf(Vector3 position)
            {
                int x = Mathf.Clamp((int)((position.x + HalfWorld) / CellSize), 0, GridSize - 1);
                int z = Mathf.Clamp((int)((position.z + HalfWorld) / CellSize), 0, GridSize - 1);
                return z * GridSize + x;
            }

            // One number per block that changes when a building of the block appears, goes, moves or becomes
            // another model. The simulation thread may be writing a building while it is read: a wrong number now
            // is a different number at the next scan, and the block is built again.
            void Scan()
            {
                Array.Clear(scanned, 0, scanned.Length);
                for (int i = 1; i < buildings.Length; i++)
                {
                    if (!Standing(buildings[i].m_flags)) continue;
                    Vector3 p = buildings[i].m_position;
                    uint h = (uint)i;
                    h = h * 16777619u ^ buildings[i].m_infoIndex;
                    h = h * 16777619u ^ (uint)(int)(p.x * 16f);
                    h = h * 16777619u ^ (uint)(int)(p.y * 16f);
                    h = h * 16777619u ^ (uint)(int)(p.z * 16f);
                    h = h * 16777619u ^ (uint)(int)(buildings[i].m_angle * 4096f);
                    h = h * 16777619u ^ (uint)buildings[i].Length;
                    int cell = CellOf(p);
                    // + 1: a block with buildings never has the signature of an empty one
                    scanned[cell] = (scanned[cell] ^ h) * 16777619u + 1u;
                }
            }

            // Null while the prefab has no low-detail model (the building is left out until its block is built
            // again)
            Shape ShapeOf(int infoIndex, BuildingInfo info)
            {
                Shape shape;
                if (shapes.TryGetValue(infoIndex, out shape)) return shape;
                RenderGroup.MeshData data = info.m_lodMeshData;
                if (data == null || data.m_vertices == null || data.m_triangles == null) return null;
                Vector3[] source = data.m_vertices;
                int[] indices = data.m_triangles;
                // The model's triangles, then the floor: every roof triangle again, turned over (a, c, b), on
                // copies of its corners at FloorHeight (one copy per corner, shared between triangles)
                modelVertices.Clear();
                modelTriangles.Clear();
                modelVertices.AddRange(source);
                if (floorCopy.Length < source.Length) floorCopy = new int[source.Length];
                for (int v = 0; v < source.Length; v++) floorCopy[v] = -1;
                int count = indices.Length - indices.Length % 3;
                for (int t = 0; t < count; t += 3)
                {
                    int a = indices[t], b = indices[t + 1], c = indices[t + 2];
                    if ((uint)a >= (uint)source.Length || (uint)b >= (uint)source.Length || (uint)c >= (uint)source.Length) continue;
                    modelTriangles.Add(a);
                    modelTriangles.Add(b);
                    modelTriangles.Add(c);
                }
                int modelCount = modelTriangles.Count;
                for (int t = 0; t < modelCount; t += 3)
                {
                    int a = modelTriangles[t], b = modelTriangles[t + 1], c = modelTriangles[t + 2];
                    Vector3 pa = source[a], pb = source[b], pc = source[c];
                    if (pa.y < BodyHeight || pb.y < BodyHeight || pc.y < BodyHeight) continue;
                    // Unity's front faces are clockwise: their normal is (b - a) x (c - a)
                    Vector3 normal = Vector3.Cross(pb - pa, pc - pa);
                    if (normal.y <= 0.1f * normal.magnitude) continue;
                    modelTriangles.Add(FloorCorner(a, pa));
                    modelTriangles.Add(FloorCorner(c, pc));
                    modelTriangles.Add(FloorCorner(b, pb));
                }
                if (modelTriangles.Count == 0 || modelVertices.Count > MaxVertices) return null;
                shape = new Shape { Vertices = modelVertices.ToArray(), Triangles = modelTriangles.ToArray(), ModelVertices = source.Length };
                shapes[infoIndex] = shape;
                return shape;
            }

            int FloorCorner(int corner, Vector3 position)
            {
                if (floorCopy[corner] < 0)
                {
                    floorCopy[corner] = modelVertices.Count;
                    modelVertices.Add(new Vector3(position.x, FloorHeight, position.z));
                }
                return floorCopy[corner];
            }

            Part NextPart()
            {
                if (PartCount == Parts.Count) Parts.Add(new Part());
                Part part = Parts[PartCount++];
                part.Vertices.Clear();
                part.Colors.Clear();
                part.Triangles.Clear();
                return part;
            }

            // The models of the block's buildings, placed as the game draws them (BuildingAI.RenderInstance: the
            // mesh position of Building.CalculateMeshPosition, turned by the building's angle around the vertical)
            void Build(int cell)
            {
                PartCount = 0;
                Part part = null;
                Vector3 min = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue), max = -min;
                for (int i = 1; i < buildings.Length; i++)
                {
                    if (!Standing(buildings[i].m_flags)) continue;
                    Vector3 position = buildings[i].m_position;
                    if (CellOf(position) != cell) continue;
                    Shape shape;
                    float angle = buildings[i].m_angle;
                    Vector3 origin;
                    try
                    {
                        BuildingInfo info = buildings[i].Info;
                        if ((object)info == null) continue;
                        shape = ShapeOf(buildings[i].m_infoIndex, info);
                        if (shape == null) continue;
                        origin = Building.CalculateMeshPosition(info, position, angle, buildings[i].Length);
                    }
                    catch (Exception)
                    {
                        // A building caught half-written by the simulation, or a broken prefab: left out (the
                        // next scan sees a half-written one changed and builds the block again)
                        continue;
                    }
                    float cos = Mathf.Cos(angle), sin = Mathf.Sin(angle);
                    Vector3[] vertices = shape.Vertices;
                    int[] triangles = shape.Triangles;
                    if (part == null || part.Vertices.Count + vertices.Length > MaxVertices) part = NextPart();
                    int first = part.Vertices.Count;
                    for (int v = 0; v < vertices.Length; v++)
                    {
                        // origin + Quaternion.AngleAxis(angle, Vector3.down) * local, written out (no Unity call
                        // on this thread)
                        Vector3 local = vertices[v];
                        Vector3 world = new Vector3(origin.x + local.x * cos - local.z * sin, origin.y + local.y,
                                                    origin.z + local.z * cos + local.x * sin);
                        part.Vertices.Add(world);
                        part.Colors.Add(v < shape.ModelVertices ? new Color32(255, 255, 255, 255) : new Color32(0, 0, 0, 0));
                        min = Vector3.Min(min, world);
                        max = Vector3.Max(max, world);
                    }
                    for (int t = 0; t < triangles.Length; t++) part.Triangles.Add(first + triangles[t]);
                }
                Min = min;
                Max = max;
            }
        }

        // A block on the GPU
        class Block
        {
            public readonly List<Mesh> Meshes = new List<Mesh>();
            public Vector3 Centre;
            public float Radius;
        }

        Worker worker;
        Block[] blocks;
        readonly List<int> filled = new List<int>();     // the blocks that hold at least one mesh
        // The blocks in view at the last Cull, and those of the last Record with the state of their meshes then
        // (version counts the hand-overs of blocks that were drawn)
        readonly List<int> visible = new List<int>(), recorded = new List<int>();
        int version, recordedVersion = -1;
        bool loggedReady, failed;

        // False when the game's buildings cannot be reached (no city loaded), or after the thread has failed once
        public bool Start()
        {
            if (worker != null) return true;
            if (failed || !Singleton<BuildingManager>.exists) return false;
            Building[] buildings = Singleton<BuildingManager>.instance.m_buildings.m_buffer;
            if (buildings == null) return false;
            blocks = new Block[GridSize * GridSize];
            worker = new Worker(buildings);
            loggedReady = false;
            recordedVersion = -1;
            Thread thread = new Thread(worker.Work)
            {
                IsBackground = true,
                Priority = System.Threading.ThreadPriority.BelowNormal,
                Name = "Render It! Plus - building shapes"
            };
            thread.Start();
            return true;
        }

        public void Stop()
        {
            if (worker == null) return;
            worker.Run = false;
            worker = null;
            for (int i = 0; i < filled.Count; i++) Clear(blocks[filled[i]]);
            filled.Clear();
            blocks = null;
        }

        static void Clear(Block block)
        {
            for (int i = 0; i < block.Meshes.Count; i++) UnityEngine.Object.Destroy(block.Meshes[i]);
            block.Meshes.Clear();
        }

        // Once per frame: takes the block the thread has finished, if any. False when the thread has failed (the
        // shapes are stopped; the reason is in the log).
        public bool Update()
        {
            Worker w = worker;
            if (w == null) return false;
            if (w.Error != null)
            {
                Debug.LogError("[Render It! Plus] Bounce light: the building shapes stopped (" + w.Error + ")");
                failed = true;
                Stop();
                return false;
            }
            int cell = w.Cell;
            if (cell >= 0)
            {
                Block block = blocks[cell];
                if (block == null) block = blocks[cell] = new Block();
                bool had = block.Meshes.Count > 0;
                Clear(block);
                for (int p = 0; p < w.PartCount; p++)
                {
                    Part part = w.Parts[p];
                    if (part.Triangles.Count == 0) continue;
                    Mesh mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave, name = "RIP_BuildingShapes" };
                    mesh.SetVertices(part.Vertices);
                    mesh.SetColors(part.Colors);
                    mesh.SetTriangles(part.Triangles, 0);
                    mesh.UploadMeshData(true);      // the GPU's copy is the only one kept
                    block.Meshes.Add(mesh);
                }
                block.Centre = 0.5f * (w.Min + w.Max);
                block.Radius = 0.5f * (w.Max - w.Min).magnitude;
                bool has = block.Meshes.Count > 0;
                if (has && !had) filled.Add(cell);
                else if (!has && had) filled.Remove(cell);
                // The meshes just destroyed may be among those the buffer draws
                if (recorded.Contains(cell)) version++;
                w.Cell = -1;      // the thread may fill the lists again
            }
            else if (!loggedReady && w.Complete)
            {
                loggedReady = true;
                int meshes = 0;
                for (int i = 0; i < filled.Count; i++) meshes += blocks[filled[i]].Meshes.Count;
                Debug.Log("[Render It! Plus] Bounce light: building shapes ready (" + filled.Count + " blocks, " + meshes + " meshes)");
            }
            return true;
        }

        // Finds the blocks the camera (at cameraPosition) can see within maxDistance. p00, p11 = the projection's
        // scale factors (the frustum's slopes are 1 / p00 and 1 / p11). True when they, or their meshes, are not
        // those of the last Record: the draws must be recorded again.
        public bool Cull(Matrix4x4 worldToCamera, Vector3 cameraPosition, float p00, float p11, float maxDistance)
        {
            visible.Clear();
            float sideX = 1f / Mathf.Sqrt(p00 * p00 + 1f), sideY = 1f / Mathf.Sqrt(p11 * p11 + 1f);
            // Only the cells within reach: the far corners of the view at the depth maxDistance are further than
            // that from the camera; a building belongs to the cell of its position and can stick out of it, one
            // more cell covers that
            float reach = maxDistance * Mathf.Sqrt(1f + 1f / (p00 * p00) + 1f / (p11 * p11)) + CellSize;
            int x0 = Mathf.Clamp((int)((cameraPosition.x - reach + HalfWorld) / CellSize), 0, GridSize - 1);
            int x1 = Mathf.Clamp((int)((cameraPosition.x + reach + HalfWorld) / CellSize), 0, GridSize - 1);
            int z0 = Mathf.Clamp((int)((cameraPosition.z - reach + HalfWorld) / CellSize), 0, GridSize - 1);
            int z1 = Mathf.Clamp((int)((cameraPosition.z + reach + HalfWorld) / CellSize), 0, GridSize - 1);
            for (int z = z0; z <= z1; z++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    int cell = z * GridSize + x;
                    Block block = blocks[cell];
                    if (block == null || block.Meshes.Count == 0) continue;
                    Vector3 c = worldToCamera.MultiplyPoint3x4(block.Centre);
                    float depth = -c.z, r = block.Radius;
                    // Behind the camera, too far, or wholly outside one of the four side planes
                    if (depth + r < 0f || depth - r > maxDistance) continue;
                    if ((Mathf.Abs(c.x) * p00 - depth) * sideX > r || (Mathf.Abs(c.y) * p11 - depth) * sideY > r) continue;
                    visible.Add(cell);
                }
            }
            if (version != recordedVersion || visible.Count != recorded.Count) return true;
            for (int i = 0; i < visible.Count; i++)
                if (visible[i] != recorded[i]) return true;
            return false;
        }

        // One DrawMesh per mesh of the blocks found by the last Cull (the meshes are in world space)
        public void Record(CommandBuffer buffer, Material material, int pass)
        {
            for (int i = 0; i < visible.Count; i++)
            {
                List<Mesh> meshes = blocks[visible[i]].Meshes;
                for (int m = 0; m < meshes.Count; m++) buffer.DrawMesh(meshes[m], Matrix4x4.identity, material, 0, pass);
            }
            recorded.Clear();
            recorded.AddRange(visible);
            recordedVersion = version;
        }
    }
}
