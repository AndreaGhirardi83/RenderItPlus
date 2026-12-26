// The asphalt of the roads, for GroundSheen.cs: where it is, and how worn it is across the road.
//
// The game marks its terrain and every network with the same stencil bit, and the shaders do not tell them apart. The type of
// the network does, by its lanes: asphalt is where its lanes for cars, planes and bicycles are, and the narrow strips
// between them. Not the sidewalks, the medians, gravel roads (gravel is measured to send light back towards the sun, not
// forward), rails, hedges or fences.
//
// Each road becomes a few boxes along its curve, in meshes that cover the whole city (one per 480 segments; empty ones do
// not exist). They only write a mask, and only where the point in the picture really is inside the box: what passes over or
// under the road is left alone. No object of the game is drawn again.
//
// Across the road, the wear: a lane's wheel tracks are polished. They are in a picture of one lane (GroundSheenPictures.cs); here
// is where each lane of each kind of road is, in a texture with two rows for each kind, and how much less the asphalt shines by
// the kerb. Measured on city asphalt 6 to 8 years old (Sustainability 15, 16784, 2023), the mean luminance coefficient by the
// kerb is up to 1.62 times lower than in the wheel tracks, and in the middle of the lane 1.32 times.
//
// On the main thread: SegmentsPerFrame segments looked at in each frame, and one mesh rebuilt when one of its segments has
// changed: a road just built or moved is taken up within a minute. Switched on, the city is done one mesh in each frame: a
// second or two, without a pause.
using System.Collections.Generic;
using UnityEngine;

namespace RenderIt.Extras
{
    public class GroundSheenNets
    {
        const int MostInCurve = 9, InBend = 3;      // pieces in a segment's curve; in its half of a bend at a node
        const int MostPieces = MostInCurve + 2 * InBend + 2, PerMesh = 480;   // 480 * 17 * 8 corners: within a 16-bit mesh
        const int SegmentsPerFrame = 32;            // a round of the whole city takes about a minute
        const float InLine = -0.9f;                 // cosine: under it a road goes on in line
        const float LeastSine = 0.35f;              // of the angle between two roads that meet
        const float Sagitta = 0.1f;                 // m, how far a piece may leave the curve on the plan
        const float HeightSagitta = 0.3f;           // m, and above or below it: the boxes reach 2 m at least
        const float Lowest = -2f, Highest = 2f;     // m from the road's level
        const float NoCrossing = 1000f;             // m
        const float CornerSlack = 2f;               // m, from where two roads' edges meet to where the game starts the crossing
        const float Near = 0.05f;                   // m, two points of a line as good as one
        const float SharpBend = 0.985f;             // cosine of the turn at a node: under it (10 degrees) the game rounds it
        const float FarLift = 1f;                   // m: the game draws networks on the ground this much higher where it has no detail

        const int Rows = 256, Across = 256;         // the texture: kinds of road, points across one
        const float Kerb = 1.32f / 1.62f;           // the sheen there, over that in the middle of the lane
        const float LaneEdge = 0.88f;               // the sheen between the lanes, over a lane's mean (LANE_EDGE in the shader)
        const float HalfLane = 1.5f;                // m, half the width of the lane in the picture
        const float KerbWidth = 0.8f;               // m along the kerb without traffic
        const float LaneFade = 0.5f;                // m, from a lane of cars to asphalt without traffic
        const float NarrowGap = 1f;                 // m between lanes, still asphalt
        const float Shoulder = 1f, ShoulderNoWalk = 2.5f;   // m of asphalt past the outer lane; the second where there is no sidewalk
        const float LeastCarLane = 2f;              // m
        const int MostSnow = 32;                    // of 255

        // half = from the middle to the outermost asphalt, 0 = none; whole = half the width of the road, sidewalks too
        struct Kind { public bool known, lopsided; public float half, whole, middle, tall; public int row; }

        Kind[] kinds;
        readonly float[] halves = new float[Rows];  // of the kinds in each row
        int rows;                                   // in use; row 0 = plain asphalt from side to side
        Texture2D wear;
        Color32[] texels;
        bool texelsChanged;
        uint[] seen;                                // what each segment looked like when its mesh was built; 0 = not in it
        Mesh[] meshes;
        bool[] stale;
        int next;

        readonly List<Vector3> corners = new List<Vector3>();
        readonly List<Vector4> from = new List<Vector4>(), to = new List<Vector4>(), road = new List<Vector4>(), cuts = new List<Vector4>(), run = new List<Vector4>();   // for each corner, its piece
        readonly List<int> triangles = new List<int>();
        readonly Vector3[] line = new Vector3[MostPieces + 1], work = new Vector3[MostPieces + 1];
        readonly float[] at = new float[MostPieces + 1], before = new float[MostPieces + 1];   // m along the segment, on the plan
        int points;
        // Corner i: bit 0 = side, bit 1 = far end, bit 2 = top. The triangles face outwards.
        static readonly int[] Box =
        {
            0, 3, 1, 0, 2, 3, 4, 7, 6, 4, 5, 7, 0, 5, 4, 0, 1, 5, 2, 7, 3, 2, 6, 7, 0, 6, 2, 0, 4, 6, 1, 7, 5, 1, 3, 7
        };

        /// <summary>The meshes to draw; empty entries are null.</summary>
        public Mesh[] Meshes { get { return meshes; } }

        /// <summary>Two rows for each kind of road, across it. In the lower half of the texture: r = half the wear without the
        /// lanes' own, g = asphalt, b = between its two kerbs, medians included. In the upper half, the nearest lane of cars:
        /// r, g = where its middle is (16 bits, 0..1 across the road), b = a number of its own, a = 1 or, if it runs the other
        /// way, half; 0 = no such lane.</summary>
        public Texture2D Wear { get { return wear; } }

        /// <summary>Once a frame. True: a mesh has been made or removed, so what draws them must be recorded again.</summary>
        public bool Update()
        {
            NetManager manager = NetManager.instance;
            NetSegment[] segments = manager.m_segments.m_buffer;
            bool start = seen == null || seen.Length != segments.Length;
            if (start) Start(segments.Length);
            for (int i = start ? 0 : SegmentsPerFrame; i > 0; i--)
            {
                if (Look(manager, segments, next) != seen[next]) stale[next / PerMesh] = true;
                if (++next == segments.Length) next = 0;
            }
            bool changed = start;
            for (int m = 0; m < meshes.Length; m++)
            {
                if (!stale[m]) continue;
                bool had = meshes[m] != null;
                Build(manager, segments, m);
                stale[m] = false;
                if (had || meshes[m] != null) changed = true;
                break;
            }
            if (texelsChanged)
            {
                wear.SetPixels32(texels);
                wear.Apply(false);
                texelsChanged = false;
            }
            return changed;
        }

        void Start(int count)
        {
            Release();
            kinds = new Kind[PrefabCollection<NetInfo>.PrefabCount()];
            seen = new uint[count];
            meshes = new Mesh[(count + PerMesh - 1) / PerMesh];
            stale = new bool[meshes.Length];
            for (int m = 0; m < stale.Length; m++) stale[m] = true;
            next = 0;
            wear = new Texture2D(Across, 2 * Rows, TextureFormat.RGBA32, false, true)
            {
                name = "RIP_GroundSheenWear",
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            texels = new Color32[Across * 2 * Rows];
            for (int i = 0; i < Across * Rows; i++) texels[i] = new Color32(128, 255, 255, 0);
            texelsChanged = true;
            rows = 1;
        }

        public void Release()
        {
            if (meshes != null)
                foreach (Mesh mesh in meshes)
                    if (mesh != null) Object.Destroy(mesh);
            if (wear != null) Object.Destroy(wear);
            meshes = null;
            wear = null;
            texels = null;
            seen = null;
        }

        // 0 = no asphalt, or not there; else a number that changes when the segment moves or becomes another.
        uint Look(NetManager manager, NetSegment[] segments, int id)
        {
            NetSegment.Flags flags = segments[id].m_flags;
            if ((flags & (NetSegment.Flags.Created | NetSegment.Flags.Deleted)) != NetSegment.Flags.Created) return 0u;
            int index = segments[id].m_infoIndex;
            Kind kind = KindOf(index);
            if (kind.half <= 0f) return 0u;
            // Winter maps: the wetness of a road is the snow on it, until it is cleared
            if (manager.m_treatWetAsSnow && segments[id].m_wetness > MostSnow) return 0u;
            NetNode[] nodes = manager.m_nodes.m_buffer;
            int a = segments[id].m_startNode, b = segments[id].m_endNode;
            Vector3 goesOnA, goesOnB;
            float crossingA = Crossing(nodes, a, id, segments, kind.whole, out goesOnA), crossingB = Crossing(nodes, b, id, segments, kind.whole, out goesOnB);
            unchecked
            {
                uint h = 2166136261u;
                h = Mix(h, index);
                h = Mix(h, (int)segments[id].m_lanes);   // (a road just built has none for a moment: see Side)
                h = Mix(h, ((nodes[a].m_flags & NetNode.Flags.Middle) != 0 ? 1 : 0) | ((nodes[b].m_flags & NetNode.Flags.Middle) != 0 ? 2 : 0) |
                           ((flags & NetSegment.Flags.Invert) != 0 ? 4 : 0));
                h = Mix(h, nodes[a].m_position);
                h = Mix(h, nodes[b].m_position);
                h = Mix(h, segments[id].m_startDirection);
                h = Mix(h, segments[id].m_endDirection);
                h = Mix(h, goesOnA);
                h = Mix(h, goesOnB);
                h = Mix(h, crossingA.GetHashCode());
                h = Mix(h, crossingB.GetHashCode() + 1);
                return h | 1u;
            }
        }

        // How far from this node a crossing reaches along the segment: to where the edges of the two roads meet, 0 = no
        // crossing. whole = half the width of this one. The game takes roads to the middle of the node, but the crossing has a shape of its own, without lanes.
        // goesOn: the direction from the node of the road that goes on from this one, 0 = it ends there.
        float Crossing(NetNode[] nodes, int node, int segment, NetSegment[] segments, float whole, out Vector3 goesOn)
        {
            goesOn = new Vector3(0f, 0f, 0f);
            bool bend = (nodes[node].m_flags & (NetNode.Flags.Middle | NetNode.Flags.Bend)) != 0;
            float straightest = bend ? 0.5f : InLine;
            Vector3 direction = segments[segment].m_startNode == node ? segments[segment].m_startDirection : segments[segment].m_endDirection;
            float reach = 0f;
            for (int i = 0; i < 8; i++)
            {
                int id = nodes[node].GetSegment(i);
                if (id == 0 || id == segment) continue;
                Kind kind = KindOf(segments[id].m_infoIndex);
                if (kind.half <= 0f) continue;
                Vector3 other = segments[id].m_startNode == node ? segments[id].m_startDirection : segments[id].m_endDirection;
                // (the directions are of length 1 on the plan, but nothing here depends on it)
                float lengths = Mathf.Sqrt((direction.x * direction.x + direction.z * direction.z) * (other.x * other.x + other.z * other.z));
                float cosine = (direction.x * other.x + direction.z * other.z) / Mathf.Max(lengths, 1e-6f);
                if (cosine <= straightest)
                {
                    straightest = cosine;
                    goesOn = other;
                }
                if (cosine > InLine && !bend)
                    reach = Mathf.Max(reach, (kind.whole + whole * Mathf.Max(cosine, 0f)) / Mathf.Max(Mathf.Sqrt(Mathf.Max(1f - cosine * cosine, 0f)), LeastSine));
            }
            return reach;
        }

        static uint Mix(uint h, int v) { unchecked { return (h ^ (uint)v) * 16777619u ^ (h >> 15); } }

        static uint Mix(uint h, Vector3 v)
        {
            return Mix(Mix(Mix(h, v.x.GetHashCode()), v.y.GetHashCode()), v.z.GetHashCode());
        }

        Kind KindOf(int index)
        {
            if (index >= kinds.Length) return default(Kind);
            if (!kinds[index].known) kinds[index] = Measure(PrefabCollection<NetInfo>.GetPrefab((uint)index));
            return kinds[index];
        }

        static bool Asphalt(NetInfo.Lane lane)
        {
            return (lane.m_vehicleType & (VehicleInfo.VehicleType.Car | VehicleInfo.VehicleType.Plane | VehicleInfo.VehicleType.Bicycle)) != 0 &&
                   lane.m_laneType != NetInfo.LaneType.Pedestrian && lane.m_width > 0f;
        }

        // Moving cars: they leave tracks. (Parked ones have the car's type too.)
        static bool Driven(NetInfo.Lane lane)
        {
            return (lane.m_laneType & (NetInfo.LaneType.Vehicle | NetInfo.LaneType.TransportVehicle)) != 0 &&
                   (lane.m_vehicleType & VehicleInfo.VehicleType.Car) != 0 && lane.m_width >= LeastCarLane;
        }

        Kind Measure(NetInfo info)
        {
            Kind kind = new Kind { known = true };
            if (info == null || info.m_segments == null || info.m_lanes == null) return kind;
            // Tunnels, routes of ships and planes are not in the ordinary view
            if (info.m_class == null || (info.m_class.m_layer & ItemClass.Layer.Default) == 0) return kind;
            // Gravel roads raise dust. (Not m_createGravel: that is the ground beside the road, and asphalt highways have it too)
            if ((info.m_setVehicleFlags & Vehicle.Flags.OnGravel) != 0) return kind;
            // Nothing to see: connections inside stations and parks, networks made of props alone
            bool drawn = false;
            foreach (NetInfo.Segment segment in info.m_segments) drawn |= segment.m_mesh != null || segment.m_segmentMesh != null;
            if (!drawn) return kind;

            // The outermost asphalt, left (0) and right
            float left = float.MaxValue, right = float.MinValue;
            bool walk = false;
            foreach (NetInfo.Lane lane in info.m_lanes)
            {
                walk |= lane.m_laneType == NetInfo.LaneType.Pedestrian;
                if (!Asphalt(lane)) continue;
                left = Mathf.Min(left, lane.m_position - lane.m_width * 0.5f);
                right = Mathf.Max(right, lane.m_position + lane.m_width * 0.5f);
            }
            if (left > right) return kind;
            float shoulder = walk ? Shoulder : ShoulderNoWalk;
            float outerLeft = Mathf.Max(left - shoulder, -Mathf.Max(info.m_halfWidth, -left)), outerRight = Mathf.Min(right + shoulder, Mathf.Max(info.m_halfWidth, right));
            foreach (NetInfo.Lane lane in info.m_lanes)
            {
                if (lane.m_laneType != NetInfo.LaneType.Pedestrian) continue;
                float a = lane.m_position - lane.m_width * 0.5f, b = lane.m_position + lane.m_width * 0.5f;
                if (lane.m_position < left) outerLeft = Mathf.Min(Mathf.Max(outerLeft, b), left);
                if (lane.m_position > right) outerRight = Mathf.Max(Mathf.Min(outerRight, a), right);
            }
            kind.half = Mathf.Max(-outerLeft, outerRight);
            if (kind.half <= 0f) { kind.half = 0f; return kind; }
            kind.whole = Mathf.Max(info.m_halfWidth, kind.half);
            float high = Highest + (info.m_requireSurfaceMaps ? FarLift : 0f);
            kind.middle = (Lowest + high) * 0.5f;
            kind.tall = (high - Lowest) * 0.5f;
            if (rows < Rows)
            {
                kind.lopsided = Paint(info, rows, kind.half, outerLeft, outerRight);
                kind.row = SameRow(rows);
                if (kind.row == rows) rows++;
            }
            return kind;
        }

        // A row painted before that is the same as this one (the elevated kind of a road, its bridge...), or this one.
        int SameRow(int row)
        {
            for (int other = 1; other < row; other++)
            {
                if (halves[other] != halves[row]) continue;
                int i = 0;
                while (i < Across && Same(texels[other * Across + i], texels[row * Across + i]) &&
                       Same(texels[(Rows + other) * Across + i], texels[(Rows + row) * Across + i])) i++;
                if (i == Across) return other;
            }
            return row;
        }

        static bool Same(Color32 a, Color32 b)
        {
            return a.r == b.r && a.g == b.g && a.b == b.b && a.a == b.a;
        }

        // Fills the two rows of a kind of road. True: its two sides are not the same, or it has lanes, which are not either.
        bool Paint(NetInfo info, int row, float half, float outerLeft, float outerRight)
        {
            float[] sheen = new float[Across];
            float sum = 0f;
            int count = 0;
            bool lopsided = false;
            for (int i = 0; i < Across; i++)
            {
                float x = ((i + 0.5f) / Across * 2f - 1f) * half;
                sheen[i] = -1f;
                texels[(Rows + row) * Across + i] = default(Color32);
                if (x < outerLeft || x > outerRight) continue;
                // How far the lanes are on each side; 0 = in one
                float toLeft = float.MaxValue, toRight = float.MaxValue, toCars = float.MaxValue, toMiddle = float.MaxValue;
                int number = 0, nearest = -1;
                bool planes = false;
                for (; number < info.m_lanes.Length; number++)
                {
                    NetInfo.Lane lane = info.m_lanes[number];
                    if (!Asphalt(lane)) continue;
                    float at = x - lane.m_position, beside = Mathf.Max(Mathf.Abs(at) - lane.m_width * 0.5f, 0f);
                    if (at >= 0f || beside <= 0f) toLeft = Mathf.Min(toLeft, beside);
                    if (at <= 0f || beside <= 0f) toRight = Mathf.Min(toRight, beside);
                    planes |= beside <= 0f && (lane.m_vehicleType & VehicleInfo.VehicleType.Plane) != 0;
                    if (!Driven(lane)) continue;
                    if (beside > toCars || (beside == toCars && Mathf.Abs(at) >= toMiddle)) continue;
                    toCars = beside;
                    toMiddle = Mathf.Abs(at);
                    nearest = number;
                }
                bool between = toLeft < float.MaxValue && toRight < float.MaxValue;
                if (between && toLeft + toRight > NarrowGap) continue;   // a median
                float kerb = Mathf.Clamp01(1f - Mathf.Min(x - outerLeft, outerRight - x) / KerbWidth);
                float level = planes ? 1f : Mathf.Lerp(1f, Kerb, Mathf.Max(toCars / LaneFade, kerb));
                sheen[i] = level;
                sum += level * (nearest >= 0 && !planes && toMiddle > HalfLane ? LaneEdge : 1f);
                count++;
                if (nearest < 0 || planes) continue;
                NetInfo.Lane near = info.m_lanes[nearest];
                int middle = Mathf.Clamp(Mathf.RoundToInt((near.m_position / half * 0.5f + 0.5f) * 65535f), 0, 65535);
                texels[(Rows + row) * Across + i] = new Color32((byte)(middle >> 8), (byte)(middle & 255), Number(near),
                    (near.m_finalDirection & NetInfo.Direction.Forward) != 0 ? (byte)255 : (byte)128);
                lopsided = true;
            }
            float mean = count > 0 ? sum / count : 1f;
            for (int i = 0; i < Across; i++)
            {
                float x = ((i + 0.5f) / Across * 2f - 1f) * half;
                byte value = (byte)Mathf.Clamp(Mathf.RoundToInt((sheen[i] < 0f ? 1f : sheen[i] / mean) * 127.5f), 1, 255);
                texels[row * Across + i] = new Color32(value, sheen[i] < 0f ? (byte)0 : (byte)255, x < outerLeft || x > outerRight ? (byte)0 : (byte)255, 0);
                lopsided |= Mathf.Abs(sheen[i] - sheen[Across - 1 - i]) > 0.02f;
            }
            halves[row] = half;
            texelsChanged = true;
            return lopsided;
        }

        // The same for a lane and for the one that goes on from it, also where the next segment was built the other way round (there
        // the lane is another one of the list, on the other side, in the other direction).
        static byte Number(NetInfo.Lane lane)
        {
            bool ownSide = ((lane.m_finalDirection & NetInfo.Direction.Forward) != 0) == (lane.m_position >= 0f);
            return (byte)((Mathf.RoundToInt(Mathf.Abs(lane.m_position) * 10f) * 97 + (ownSide ? 0 : 53)) & 255);
        }

        // 1 if the lanes' positions grow towards the side that the shader counts as positive (along x off, seen from above), else -1.
        // Asked of the lanes themselves: it depends on the way the road was built and on the side of driving.
        static float Side(NetManager manager, ref NetSegment s, Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            NetInfo.Lane[] lanes = PrefabCollection<NetInfo>.GetPrefab(s.m_infoIndex).m_lanes;
            Vector3 middle = (a + 3f * (b + c) + d) * 0.125f, along = d + c - b - a;
            float sum = 0f;
            uint id = s.m_lanes;
            for (int i = 0; i < lanes.Length && id != 0u; i++)
            {
                ColossalFramework.Math.Bezier3 lane = manager.m_lanes.m_buffer[id].m_bezier;
                Vector3 at = (lane.a + 3f * (lane.b + lane.c) + lane.d) * 0.125f - middle;
                sum += lanes[i].m_position * (along.x * at.z - along.z * at.x);
                id = manager.m_lanes.m_buffer[id].m_nextLane;
            }
            return sum < 0f ? -1f : 1f;
        }

        void Build(NetManager manager, NetSegment[] segments, int m)
        {
            corners.Clear();
            from.Clear();
            to.Clear();
            road.Clear();
            cuts.Clear();
            run.Clear();
            triangles.Clear();
            NetNode[] nodes = manager.m_nodes.m_buffer;
            int first = m * PerMesh, end = Mathf.Min(first + PerMesh, segments.Length);
            for (int i = first; i < end; i++)
            {
                seen[i] = Look(manager, segments, i);
                if (seen[i] == 0u) continue;
                NetSegment s = segments[i];
                Kind kind = KindOf(s.m_infoIndex);
                Vector3 a = nodes[s.m_startNode].m_position, d = nodes[s.m_endNode].m_position, b, c;
                NetSegment.CalculateMiddlePoints(a, s.m_startDirection, d, s.m_endDirection,
                    (nodes[s.m_startNode].m_flags & NetNode.Flags.Middle) != 0, (nodes[s.m_endNode].m_flags & NetNode.Flags.Middle) != 0, out b, out c);
                float side = kind.lopsided ? Side(manager, ref s, a, b, c, d) : 1f;
                Vector3 goesOnA, goesOnB;
                float crossingA = Crossing(nodes, s.m_startNode, i, segments, kind.whole, out goesOnA), crossingB = Crossing(nodes, s.m_endNode, i, segments, kind.whole, out goesOnB);
                a.y += kind.middle; b.y += kind.middle; c.y += kind.middle; d.y += kind.middle;
                float total = Shape(a, b, c, d, s.m_startDirection, s.m_endDirection, goesOnA, goesOnB, crossingA, crossingB, kind.whole);
                float before = crossingA > 0f ? -crossingA : NoCrossing, after = total + (crossingB > 0f ? -crossingB : NoCrossing);
                float row = (kind.row + 0.5f) / (2 * Rows), past = 0f;
                // Each piece is cut where it meets the next, along the line that halves their angle
                Vector3 cut = CutBetween(s.m_startDirection, goesOnA);
                for (int k = 1; k < points; k++)
                {
                    Vector3 nextCut = k < points - 1 ? Unit(Unit(line[k] - line[k - 1]) + Unit(line[k + 1] - line[k])) : -CutBetween(s.m_endDirection, goesOnB);
                    AddBox(line[k - 1], line[k], kind, new Vector4(row, side, before + past, after - past), new Vector4(cut.x, cut.z, nextCut.x, nextCut.z),
                        new Vector4(past, total, Start(s.m_startNode), Start(s.m_endNode)));
                    past += Plan(line[k - 1], line[k]);
                    cut = nextCut;
                }
            }
            if (meshes[m] != null) Object.Destroy(meshes[m]);
            meshes[m] = null;
            if (corners.Count == 0) return;
            Mesh mesh = meshes[m] = new Mesh { name = "RIP_GroundSheenNets", hideFlags = HideFlags.HideAndDontSave };
            mesh.SetVertices(corners);
            mesh.SetUVs(0, from);
            mesh.SetUVs(1, to);
            mesh.SetUVs(2, road);
            mesh.SetUVs(3, cuts);
            mesh.SetTangents(run);
            mesh.SetTriangles(triangles, 0);
            mesh.UploadMeshData(true);   // no second copy in the computer's memory: it is made anew when a road changes
        }

        // Where in the picture of the lane the roads that meet at this node begin, 0..1.
        static float Start(ushort node)
        {
            return node * 0.618034f % 1f;
        }

        // The middle of the road as the game draws it, into line[0 .. points - 1]; returns its length on the plan.
        // The segment's own curve, but: at a crossing or a bend the road stays at the height of the node up to where the
        // crossing or the bend begins, and climbs between the two; and the game rounds a bend, inside of the node.
        float Shape(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 startDirection, Vector3 endDirection, Vector3 goesOnA, Vector3 goesOnB,
                    float crossingA, float crossingB, float whole)
        {
            int pieces = 1;
            while (pieces < MostInCurve && !Follows(a, b, c, d, pieces)) pieces++;
            line[0] = a;
            at[0] = 0f;
            for (int k = 1; k <= pieces; k++)
            {
                line[k] = On(a, b, c, d, (float)k / pieces);
                at[k] = at[k - 1] + Plan(line[k - 1], line[k]);
            }
            points = pieces + 1;
            float total = at[pieces];

            float bendA = Bend(startDirection, goesOnA, crossingA, whole), bendB = Bend(endDirection, goesOnB, crossingB, whole);
            float flatA = bendA > 0f ? bendA : crossingA > 0f ? crossingA + CornerSlack : 0f, flatB = bendB > 0f ? bendB : crossingB > 0f ? crossingB + CornerSlack : 0f;
            if (flatA + flatB <= 0f || total < 1f) return total;
            float lowest = Mathf.Min(Mathf.Min(a.y, b.y), Mathf.Min(c.y, d.y)), highest = Mathf.Max(Mathf.Max(a.y, b.y), Mathf.Max(c.y, d.y));
            if (bendA + bendB <= 0f && highest - lowest < 0.3f) return total;   // level ground
            float fit = Mathf.Min(1f, 0.8f * total / (flatA + flatB));
            flatA *= fit;
            flatB *= fit;

            // The heights, from the whole curve squeezed between the two flat ends
            int curve = points;
            for (int k = 0; k < curve; k++) work[k] = line[k];
            for (int k = 0; k < curve; k++) before[k] = at[k];
            Insert(flatA);
            Insert(total - flatB);
            // (and points where the squeezed curve bends, as far as there is room)
            for (int k = 1; k < curve - 1 && points <= MostPieces - 2 * InBend; k++) Insert(flatA + before[k] * (total - flatA - flatB) / total);
            for (int k = 0; k < points; k++)
            {
                float x = Mathf.Clamp01((at[k] - flatA) / (total - flatA - flatB)) * total;
                int j = 1;
                while (j < curve - 1 && before[j] < x) j++;
                line[k].y = Mathf.Lerp(work[j - 1].y, work[j].y, (x - before[j - 1]) / Mathf.Max(before[j] - before[j - 1], 1e-3f));
            }

            // The rounded bends: this segment's half of the curve between the two roads
            int skip = 0, keep = points;
            if (bendA > 0f) while (skip < points - 2 && at[skip] < flatA - Near - 0.01f) skip++;
            if (bendB > 0f) while (keep > skip + 2 && at[keep - 1] > total - flatB + Near + 0.01f) keep--;
            int count = 0;
            for (int k = 0; bendA > 0f && k < InBend; k++) work[count++] = InTurn(a, line[skip], goesOnA, flatA, 0.5f - 0.5f * k / InBend);
            for (int k = skip; k < keep; k++) work[count++] = line[k];
            for (int k = InBend - 1; bendB > 0f && k >= 0; k--) work[count++] = InTurn(d, line[keep - 1], goesOnB, flatB, 0.5f - 0.5f * k / InBend);
            if (bendA > 0f) work[0] = OnCut(work[0], a, CutBetween(startDirection, goesOnA));
            if (bendB > 0f) work[count - 1] = OnCut(work[count - 1], d, CutBetween(endDirection, goesOnB));
            points = count;
            total = 0f;
            for (int k = 0; k < points; k++)
            {
                line[k] = work[k];
                if (k > 0) total += Plan(line[k - 1], line[k]);
            }
            return total;
        }

        // How far from the node the game begins to round the turn into the road that goes on; 0 = it does not turn there.
        static float Bend(Vector3 direction, Vector3 goesOn, float crossing, float whole)
        {
            if (crossing > 0f || (goesOn.x == 0f && goesOn.z == 0f)) return 0f;
            Vector3 e = Unit(direction), f = Unit(goesOn);
            float cosine = -(e.x * f.x + e.z * f.z);   // of the turn
            if (cosine > SharpBend) return 0f;
            // tan(turn / 2)
            return whole * Mathf.Sqrt(Mathf.Max(1f - cosine, 0f) / Mathf.Max(1f + cosine, 0.05f)) + CornerSlack;
        }

        // The curve from "from" (t = 0), far away from the node along this road, to the same distance along the other one (t = 1).
        static Vector3 InTurn(Vector3 node, Vector3 from, Vector3 goesOn, float far, float t)
        {
            Vector3 p = from - node, q = Unit(goesOn) * far;
            float u = 1f - t;
            Vector3 v = node + p * (u * u * u + 1.2f * u * u * t) + q * (t * t * t + 1.2f * u * t * t);
            v.y = node.y;
            return v;
        }

        // The direction, on the plan, that the cut between two roads at their node faces: it halves their angle.
        static Vector3 CutBetween(Vector3 direction, Vector3 goesOn)
        {
            return Unit(Unit(direction) - Unit(goesOn));
        }

        // The point of the cut through the node nearest to v. Where the road curves on its way to the bend, the two halves of
        // the turn, each worked out from its own segment, would else end on either side of it.
        static Vector3 OnCut(Vector3 v, Vector3 node, Vector3 cut)
        {
            return v - cut * ((v.x - node.x) * cut.x + (v.z - node.z) * cut.z);
        }

        // A point more on the line, x metres along it, unless there is one as good as there.
        void Insert(float x)
        {
            int j = 1;
            while (j < points - 1 && at[j] < x) j++;
            if (x - at[j - 1] < Near || at[j] - x < Near) return;
            for (int k = points; k > j; k--)
            {
                line[k] = line[k - 1];
                at[k] = at[k - 1];
            }
            line[j] = line[j - 1] + (line[j + 1] - line[j - 1]) * ((x - at[j - 1]) / (at[j + 1] - at[j - 1]));
            at[j] = x;
            points++;
        }

        static float Plan(Vector3 p, Vector3 q)
        {
            float x = q.x - p.x, z = q.z - p.z;
            return Mathf.Sqrt(x * x + z * z);
        }

        // True: cut into n chords, the curve is as good as drawn. Two points of each part are looked at: a part that turns both
        // ways may meet its chord in the middle.
        static bool Follows(Vector3 a, Vector3 b, Vector3 c, Vector3 d, int n)
        {
            Vector3 p = a;
            for (int k = 1; k <= n; k++)
            {
                Vector3 q = On(a, b, c, d, (float)k / n), run = q - p, u = Unit(run);
                float slope = run.y / Mathf.Max(Plan(p, q), 0.1f);
                for (int third = 1; third < 3; third++)
                {
                    Vector3 v = On(a, b, c, d, (k - 1f + third / 3f) / n) - p;
                    if (Mathf.Abs(v.x * u.z - v.z * u.x) > Sagitta || Mathf.Abs(v.y - slope * (v.x * u.x + v.z * u.z)) > HeightSagitta) return false;
                }
                p = q;
            }
            return true;
        }

        static Vector3 On(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float t)
        {
            float u = 1f - t;
            return a * (u * u * u) + b * (3f * u * u * t) + c * (3f * u * t * t) + d * (t * t * t);
        }

        // The direction of v on the plan, of length 1.
        static Vector3 Unit(Vector3 v)
        {
            float length = Mathf.Sqrt(v.x * v.x + v.z * v.z);
            return length > 1e-4f ? new Vector3(v.x / length, 0f, v.z / length) : new Vector3(0f, 0f, 0f);
        }

        // Around everything within kind.half of the line from p to q on the plan, and kind.tall above and below it, as far past
        // the ends as the slanting cuts there need (up to 63 degrees). The shader cuts it.
        void AddBox(Vector3 p, Vector3 q, Kind kind, Vector4 more, Vector4 cut, Vector4 where)
        {
            float x = q.x - p.x, z = q.z - p.z, length = Mathf.Sqrt(x * x + z * z);
            if (length < 0.01f) return;
            x /= length;
            z /= length;
            float pastP = Past(x, z, cut.x, cut.y, kind.half), pastQ = Past(x, z, cut.z, cut.w, kind.half);
            // The line's height stops at the ends of the piece: the box, sloping past them, is made taller for it
            float tall = kind.tall + Mathf.Abs(q.y - p.y) * Mathf.Min(Mathf.Max(pastP, pastQ) / length, 1f);
            int n = corners.Count;
            for (int i = 0; i < 8; i++)
            {
                bool far = (i & 2) != 0;
                Vector3 end = far ? q : p;
                float along = far ? pastQ : -pastP, side = (i & 1) != 0 ? kind.half : -kind.half;
                corners.Add(new Vector3(end.x + x * along - z * side, end.y + ((i & 4) != 0 ? tall : -tall), end.z + z * along + x * side));
                from.Add(new Vector4(p.x, p.y, p.z, kind.half));
                to.Add(new Vector4(q.x, q.y, q.z, kind.tall));
                road.Add(more);
                cuts.Add(cut);
                run.Add(where);
            }
            foreach (int i in Box) triangles.Add(n + i);
        }

        // How far past its end a piece that runs along (x, z) reaches, on its longer side, if the cut there faces (cutX, cutZ).
        static float Past(float x, float z, float cutX, float cutZ, float half)
        {
            float straight = Mathf.Abs(x * cutX + z * cutZ), slant = Mathf.Abs(x * cutZ - z * cutX);
            return half * Mathf.Min(slant / Mathf.Max(straight, 0.01f), 2f) + 0.05f;
        }
    }
}
