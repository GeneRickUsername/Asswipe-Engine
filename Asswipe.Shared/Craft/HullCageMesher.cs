using System.Numerics;

namespace Asswipe.Shared.Craft;

/// <summary>Engine-neutral vertex output from <see cref="HullCageMesher"/> and <see cref="FrameGraph"/> (maps 1:1 to Vulkan <c>Vertex</c>).</summary>
public struct CraftMeshVertex
{
    public Vector3 Position;
    public Vector3 Normal;
    public Vector2 UV0;
    public Vector4 Color;
    public Vector2 UV1;
    public Vector2 UV2;
}

/// <summary>Oriented thin box collider slab representing one armor panel or frame beam in local craft space.</summary>
public readonly record struct CraftColliderSlab(
    Vector3 Center,
    Quaternion Rotation,
    Vector3 Size,
    int SourceFaceIndex,
    HullSectorKind Sector);

/// <summary>Graspable coaming/rim edge around an open or hatch hull sector, ready for ipsilateral climbing.</summary>
public readonly record struct CraftRimEdge(
    Vector3 A,
    Vector3 B,
    Vector3 OutwardNormal,
    int SourceFaceIndex,
    HullSectorKind Sector);

/// <summary>A hatch or a door that was stamped into a hull (see <see cref="PlacedStamp"/>).</summary>
/// <param name="Across">Along the hinge.</param>
/// <param name="Width">Along the hinge.</param>
/// <param name="Length">Away from the hinge.</param>
/// <param name="IntoHull">The hull isn't airtight while it is open.</param>
public readonly record struct CraftLid(int Key, Vector3 Center, Vector3 Normal, Vector3 Across, float Width, float Length, float ThicknessMm, bool IsDoor, bool IntoHull, HullStamp Stamp);

public sealed class CraftMeshData
{
    public List<CraftMeshVertex> SolidVertices { get; } = new();
    public List<uint> SolidIndices { get; } = new();
    public List<CraftMeshVertex> GlassVertices { get; } = new();
    public List<uint> GlassIndices { get; } = new();
    public List<CraftColliderSlab> Colliders { get; } = new();
    public List<CraftRimEdge> RimEdges { get; } = new();
    /// <summary>The lids of what is stamped into the hull.</summary>
    public List<CraftLid> Lids { get; } = new();
    /// <summary>Stamped holes that open into the hull and have nothing to close them.</summary>
    public int OpenHoles { get; set; }
}

/// <summary>
/// Evaluates a <see cref="HullCage"/> with adaptive semi-sharp Catmull-Clark crease subdivision, thickens every solid/glass
/// face inward to create a real hollow crew interior, caps open/hatch/glass rims, computes flat UV1 material slots, and
/// generates uniform world-scale metric UV2 procedural detail coordinates (replacing UV0 × 10 stretching).
/// </summary>
public static class HullCageMesher
{
    public sealed class EvaluatedFace
    {
        public int[] Vertices = Array.Empty<int>();
        public int SourceFaceIndex;
        public float ThicknessMm;
        public int MaterialSlot;
        public HullMaterialKind Material;
        public HullSectorKind Sector;
        public float DetailTileMetres;
    }

    public sealed class EvaluatedSurface
    {
        public List<HullVertex> Vertices = new();
        public List<EvaluatedFace> Faces = new();
        public Dictionary<(int, int), float> EdgeCreases = new();
    }

    private static (int, int) EdgeKey(int a, int b) => a < b ? (a, b) : (b, a);

    /// <summary>Runs <see cref="HullCage.SubdivisionLevel"/> steps of creased Catmull-Clark subdivision (0 = direct cage).</summary>
    public static EvaluatedSurface EvaluateSubdividedSurface(HullCage cage)
    {
        var cur = new EvaluatedSurface();
        for (int i = 0; i < cage.Vertices.Count; i++) cur.Vertices.Add(cage.Vertices[i]);
        for (int i = 0; i < cage.Faces.Count; i++)
        {
            var f = cage.Faces[i];
            cur.Faces.Add(new EvaluatedFace
            {
                Vertices = (int[])f.Vertices.Clone(),
                SourceFaceIndex = i,
                ThicknessMm = f.ThicknessMm,
                MaterialSlot = f.MaterialSlot,
                Material = f.Material,
                Sector = f.Sector,
                DetailTileMetres = f.DetailTileMetres > 1e-4f ? f.DetailTileMetres : HullMaterials.SpecOf(f.Material).DetailTileMetres
            });
        }
        foreach (var e in cage.Edges) cur.EdgeCreases[EdgeKey(e.A, e.B)] = e.Crease;

        int levels = Math.Clamp(cage.SubdivisionLevel, 0, 3);
        if (levels == 0 || !HasAnySmoothEdge(cur)) return cur;

        for (int step = 0; step < levels; step++)
            cur = SubdivideOnce(cur);
        return cur;
    }

    private static bool HasAnySmoothEdge(EvaluatedSurface s)
    {
        foreach (var kv in s.EdgeCreases)
            if (kv.Value < 0.99f) return true;
        return false;
    }

    private static EvaluatedSurface SubdivideOnce(EvaluatedSurface src)
    {
        int origV = src.Vertices.Count;
        int origF = src.Faces.Count;

        // Build edge -> adjacent faces map and boundary detection (open/hatch boundaries stay crisp!)
        var edgeFaces = new Dictionary<(int, int), List<int>>();
        var vertEdges = new List<(int, int)>[origV];
        var vertFaces = new List<int>[origV];
        for (int i = 0; i < origV; i++) { vertEdges[i] = new(); vertFaces[i] = new(); }

        for (int fi = 0; fi < origF; fi++)
        {
            var f = src.Faces[fi];
            int n = f.Vertices.Length;
            for (int i = 0; i < n; i++)
            {
                int a = f.Vertices[i], b = f.Vertices[(i + 1) % n];
                vertFaces[a].Add(fi);
                var key = EdgeKey(a, b);
                if (!edgeFaces.TryGetValue(key, out var list))
                {
                    edgeFaces[key] = list = new List<int>(2);
                    vertEdges[a].Add(key);
                    vertEdges[b].Add(key);
                }
                list.Add(fi);
            }
        }

        // 1. Face points (average of each face's vertices)
        var next = new EvaluatedSurface();
        var facePointIdx = new int[origF];
        for (int fi = 0; fi < origF; fi++)
        {
            var f = src.Faces[fi];
            Vector3 p = Vector3.Zero;
            Vector4 c = Vector4.Zero;
            for (int i = 0; i < f.Vertices.Length; i++)
            {
                p += src.Vertices[f.Vertices[i]].Position;
                c += src.Vertices[f.Vertices[i]].Color;
            }
            float inv = 1f / Math.Max(1, f.Vertices.Length);
            facePointIdx[fi] = next.Vertices.Count;
            next.Vertices.Add(new HullVertex(p * inv, c * inv));
        }

        // 2. Edge points (semi-sharp crease blend between midpoint and Catmull-Clark average)
        var edgePointIdx = new Dictionary<(int, int), int>(edgeFaces.Count);
        foreach (var (key, adj) in edgeFaces)
        {
            var va = src.Vertices[key.Item1];
            var vb = src.Vertices[key.Item2];
            Vector3 midP = (va.Position + vb.Position) * 0.5f;
            Vector4 midC = (va.Color + vb.Color) * 0.5f;

            float crease = src.EdgeCreases.TryGetValue(key, out float cr) ? cr : 1f;
            bool isBoundary = adj.Count < 2 || adj.Any(fi => src.Faces[fi].Sector != HullSectorKind.Solid);
            if (isBoundary) crease = 1f;

            Vector3 ep;
            Vector4 ec;
            if (crease >= 0.99f || adj.Count != 2)
            {
                ep = midP;
                ec = midC;
            }
            else
            {
                var fp0 = next.Vertices[facePointIdx[adj[0]]];
                var fp1 = next.Vertices[facePointIdx[adj[1]]];
                Vector3 smoothP = (va.Position + vb.Position + fp0.Position + fp1.Position) * 0.25f;
                Vector4 smoothC = (va.Color + vb.Color + fp0.Color + fp1.Color) * 0.25f;
                ep = Vector3.Lerp(smoothP, midP, crease);
                ec = Vector4.Lerp(smoothC, midC, crease);
            }
            edgePointIdx[key] = next.Vertices.Count;
            next.Vertices.Add(new HullVertex(ep, ec));
        }

        // 3. Updated original vertices (respecting boundary & semi-sharp crease chains)
        var movedOrigIdx = new int[origV];
        for (int vi = 0; vi < origV; vi++)
        {
            var orig = src.Vertices[vi];
            var edges = vertEdges[vi];
            var faces = vertFaces[vi];
            if (edges.Count == 0 || faces.Count == 0)
            {
                movedOrigIdx[vi] = next.Vertices.Count;
                next.Vertices.Add(orig);
                continue;
            }

            int sharpCount = 0;
            float maxCrease = 0f;
            Vector3 sharpNeighborSum = Vector3.Zero;
            for (int i = 0; i < edges.Count; i++)
            {
                var ek = edges[i];
                var adj = edgeFaces[ek];
                float cr = src.EdgeCreases.TryGetValue(ek, out float cVal) ? cVal : 1f;
                if (adj.Count < 2 || adj.Any(fi => src.Faces[fi].Sector != HullSectorKind.Solid)) cr = 1f;
                if (cr > 0.01f)
                {
                    sharpCount++;
                    maxCrease = MathF.Max(maxCrease, cr);
                    int other = ek.Item1 == vi ? ek.Item2 : ek.Item1;
                    sharpNeighborSum += src.Vertices[other].Position;
                }
            }

            Vector3 newPos;
            if (sharpCount >= 3)
            {
                // Corner vertex (3+ sharp/boundary edges): stay locked if crease==1, else blend toward smooth
                Vector3 smoothP = CatmullClarkSmoothVertex(vi, orig.Position, edges, faces, src, next, facePointIdx);
                newPos = Vector3.Lerp(smoothP, orig.Position, maxCrease);
            }
            else if (sharpCount == 2)
            {
                // Crease/boundary chain: 1/8 * (prev + next) + 3/4 * v, blended by crease
                Vector3 creaseP = orig.Position * 0.75f + sharpNeighborSum * 0.125f;
                if (maxCrease >= 0.99f) newPos = creaseP;
                else
                {
                    Vector3 smoothP = CatmullClarkSmoothVertex(vi, orig.Position, edges, faces, src, next, facePointIdx);
                    newPos = Vector3.Lerp(smoothP, creaseP, maxCrease);
                }
            }
            else
            {
                newPos = CatmullClarkSmoothVertex(vi, orig.Position, edges, faces, src, next, facePointIdx);
            }

            movedOrigIdx[vi] = next.Vertices.Count;
            next.Vertices.Add(new HullVertex(newPos, orig.Color));
        }

        // 4. Emit subdivided quads & propagate edge creases
        for (int fi = 0; fi < origF; fi++)
        {
            var f = src.Faces[fi];
            int n = f.Vertices.Length;
            int fp = facePointIdx[fi];
            for (int i = 0; i < n; i++)
            {
                int vPrev = f.Vertices[(i + n - 1) % n];
                int vCurr = f.Vertices[i];
                int vNext = f.Vertices[(i + 1) % n];
                int epPrev = edgePointIdx[EdgeKey(vPrev, vCurr)];
                int epNext = edgePointIdx[EdgeKey(vCurr, vNext)];
                int vMoved = movedOrigIdx[vCurr];

                next.Faces.Add(new EvaluatedFace
                {
                    Vertices = [vMoved, epNext, fp, epPrev],
                    SourceFaceIndex = f.SourceFaceIndex,
                    ThicknessMm = f.ThicknessMm,
                    MaterialSlot = f.MaterialSlot,
                    Material = f.Material,
                    Sector = f.Sector,
                    DetailTileMetres = f.DetailTileMetres
                });

                float cNext = src.EdgeCreases.TryGetValue(EdgeKey(vCurr, vNext), out float cn) ? cn : 1f;
                float cPrev = src.EdgeCreases.TryGetValue(EdgeKey(vPrev, vCurr), out float cp) ? cp : 1f;
                next.EdgeCreases[EdgeKey(vMoved, epNext)] = cNext;
                next.EdgeCreases[EdgeKey(vMoved, epPrev)] = cPrev;
                next.EdgeCreases[EdgeKey(epNext, fp)] = 0f;
                next.EdgeCreases[EdgeKey(epPrev, fp)] = 0f;
            }
        }
        return next;
    }

    private static Vector3 CatmullClarkSmoothVertex(
        int vi, Vector3 origPos, List<(int, int)> edges, List<int> faces,
        EvaluatedSurface src, EvaluatedSurface next, int[] facePointIdx)
    {
        float n = faces.Count;
        Vector3 avgF = Vector3.Zero;
        for (int i = 0; i < faces.Count; i++) avgF += next.Vertices[facePointIdx[faces[i]]].Position;
        avgF /= n;

        Vector3 avgR = Vector3.Zero;
        for (int i = 0; i < edges.Count; i++)
        {
            var ek = edges[i];
            avgR += (src.Vertices[ek.Item1].Position + src.Vertices[ek.Item2].Position) * 0.5f;
        }
        avgR /= Math.Max(1, edges.Count);

        return (avgF + 2f * avgR + (n - 3f) * origPos) / n;
    }

    /// <summary>
    /// Computes uniform world-scale metric UV2 coordinates in a face's own tangent plane (metres / tileSize).
    /// Eliminates all stretching across sloped armor, tapered fuselages, and curved domes.
    /// </summary>
    public static Vector2 ComputeMetricUV2(Vector3 pos, Vector3 faceNormal, Vector3 primaryEdge, float tileMetres)
    {
        float scale = 1f / MathF.Max(0.05f, tileMetres);
        Vector3 n = faceNormal.LengthSquared() > 1e-8f ? Vector3.Normalize(faceNormal) : Vector3.UnitY;
        Vector3 t = primaryEdge - n * Vector3.Dot(primaryEdge, n);
        if (t.LengthSquared() < 1e-6f)
        {
            Vector3 refAxis = MathF.Abs(n.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
            t = Vector3.Cross(refAxis, n);
        }
        t = Vector3.Normalize(t);
        Vector3 b = Vector3.Normalize(Vector3.Cross(n, t));
        return new Vector2(Vector3.Dot(pos, t) * scale, Vector3.Dot(pos, b) * scale);
    }

    private sealed class Made
    {
        public int Revision = -1, Level;
        public HullShell? Shell;
        public readonly Dictionary<int, CraftMeshData> Meshes = [];
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<HullCage, Made> Kept = new();

    private static Made Keep(HullCage cage)
    {
        var made = Kept.GetOrCreateValue(cage);
        lock (made)
        {
            if (made.Revision == cage.Revision && made.Level == cage.SubdivisionLevel) return made;
            (made.Revision, made.Level, made.Shell) = (cage.Revision, cage.SubdivisionLevel, null);
            made.Meshes.Clear();
        }
        return made;
    }

    /// <summary>The same as <see cref="BuildMesh"/>, but made only once for each <see cref="HullCage.Revision"/>. It is shared, so nobody may change it.</summary>
    public static CraftMeshData SharedMesh(HullCage cage, int totalMaterialSlots = 1)
    {
        var made = Keep(cage);
        lock (made)
        {
            if (!made.Meshes.TryGetValue(totalMaterialSlots, out var mesh)) made.Meshes[totalMaterialSlots] = mesh = BuildMesh(cage, totalMaterialSlots);
            return mesh;
        }
    }

    /// <summary>The plating with everything that is stamped into it, made once for each <see cref="HullCage.Revision"/>.</summary>
    public static HullShell SharedShell(HullCage cage)
    {
        var made = Keep(cage);
        lock (made) return made.Shell ??= BuildShell(cage, Plate(EvaluateSubdividedSurface(cage)));
    }

    /// <summary>The surface with the inside of its plating.</summary>
    private sealed record Plating(EvaluatedSurface Eval, Vector3[] FaceNormals, Vector3[] Inner, Vector3[] Smooth, Dictionary<(int, int), int> SolidEdgeUsage);

    private static Plating Plate(EvaluatedSurface eval)
    {
        int vCount = eval.Vertices.Count;
        // Compute average vertex outward normal & inward shell thickness per vertex so inner walls stay watertight!
        var vertNormalSum = new Vector3[vCount];
        var vertThickSum = new float[vCount];
        var vertThickCount = new int[vCount];
        var faceNormals = new Vector3[eval.Faces.Count];
        var solidEdgeUsage = new Dictionary<(int, int), int>();

        for (int fi = 0; fi < eval.Faces.Count; fi++)
        {
            var f = eval.Faces[fi];
            Vector3 fn = ComputeFaceNormal(eval.Vertices, f.Vertices);
            faceNormals[fi] = fn;
            int n = f.Vertices.Length;
            float thickM = MathF.Max(0.004f, f.ThicknessMm * 0.001f);

            for (int i = 0; i < n; i++)
            {
                int a = f.Vertices[i], b = f.Vertices[(i + 1) % n];
                var ek = EdgeKey(a, b);
                if (f.Sector == HullSectorKind.Solid)
                {
                    solidEdgeUsage[ek] = solidEdgeUsage.TryGetValue(ek, out int cnt) ? cnt + 1 : 1;
                    vertNormalSum[a] += fn;
                    vertThickSum[a] += thickM;
                    vertThickCount[a]++;
                }
            }
        }

        // Fallback normal/thickness for vertices touched only by glass/open faces
        for (int fi = 0; fi < eval.Faces.Count; fi++)
        {
            var f = eval.Faces[fi];
            float thickM = MathF.Max(0.004f, f.ThicknessMm * 0.001f);
            for (int i = 0; i < f.Vertices.Length; i++)
            {
                int vi = f.Vertices[i];
                if (vertThickCount[vi] == 0)
                {
                    vertNormalSum[vi] += faceNormals[fi];
                    vertThickSum[vi] += thickM;
                    vertThickCount[vi]++;
                }
            }
        }

        var innerPositions = new Vector3[vCount];
        var smoothNormals = new Vector3[vCount];
        for (int vi = 0; vi < vCount; vi++)
        {
            Vector3 n = vertNormalSum[vi].LengthSquared() > 1e-8f ? Vector3.Normalize(vertNormalSum[vi]) : Vector3.UnitY;
            smoothNormals[vi] = n;
            float tM = vertThickCount[vi] > 0 ? vertThickSum[vi] / vertThickCount[vi] : 0.035f;
            innerPositions[vi] = eval.Vertices[vi].Position - n * tM;
        }
        return new Plating(eval, faceNormals, innerPositions, smoothNormals, solidEdgeUsage);
    }

    private static HullShell BuildShell(HullCage cage, Plating plating)
    {
        var shell = new HullShell();
        var eval = plating.Eval;
        for (int fi = 0; fi < eval.Faces.Count; fi++)
        {
            var f = eval.Faces[fi];
            int n = f.Vertices.Length;
            if (n < 3) continue;
            bool glass = f.Sector == HullSectorKind.Glass;
            var panel = new HullPanel
            {
                Normal = plating.FaceNormals[fi], Face = f.SourceFaceIndex, Whole = fi, Sector = f.Sector, Material = glass ? HullMaterialKind.ArmoredGlass : f.Material,
                Paint = f.MaterialSlot, ThicknessMm = f.ThicknessMm, Tile = f.DetailTileMetres, Smooth = !glass && cage.SubdivisionLevel > 0 && IsFaceSmooth(f, eval.EdgeCreases)
            };
            for (int i = 0; i < n; i++)
            {
                int vi = f.Vertices[i];
                var at = eval.Vertices[vi];
                bool bare = glass || !plating.SolidEdgeUsage.TryGetValue(EdgeKey(vi, f.Vertices[(i + 1) % n]), out int use) || use < 2;
                panel.Corners.Add(new HullCorner
                {
                    Outer = at.Position, Inner = glass ? at.Position - panel.Normal * MathF.Max(0.012f, f.ThicknessMm * 0.001f) : plating.Inner[vi],
                    Normal = panel.Smooth ? plating.Smooth[vi] : panel.Normal, Color = at.Color, Edge = bare ? HullEdgeKind.Bare : HullEdgeKind.Joined
                });
            }
            shell.Panels.Add(panel);
        }
        shell.Apply(cage.Stamps);
        return shell;
    }

    /// <summary>
    /// Builds solid thickened hull geometry (outer armor + inner cabin walls + capped rim seams), refractive glass panels,
    /// BepuPhysics/Server oriented slab colliders, and climbable coaming rim edges.
    /// </summary>
    public static CraftMeshData BuildMesh(HullCage cage, int totalMaterialSlots = 1)
    {
        var data = new CraftMeshData();
        if (cage.Vertices.Count == 0 || cage.Faces.Count == 0) return data;

        int slots = Math.Max(1, totalMaterialSlots);
        var eval = EvaluateSubdividedSurface(cage);
        var plating = Plate(eval);
        var (faceNormals, innerPositions, smoothNormals, solidEdgeUsage) = (plating.FaceNormals, plating.Inner, plating.Smooth, plating.SolidEdgeUsage);
        // What nothing is stamped into stays as it is. The rest comes from the shell.
        HashSet<int>? whole = null;
        if (cage.Stamps.Count > 0)
        {
            var shell = BuildShell(cage, plating);
            whole = [.. shell.Panels.Where(p => p.Whole >= 0).Select(p => p.Whole)];
            HullShellMesh.Emit(shell, data, slots);
        }


        // Emit outer & inner faces + colliders + rim caps!
        for (int fi = 0; fi < eval.Faces.Count; fi++)
        {
            var f = eval.Faces[fi];
            int n = f.Vertices.Length;
            if (n < 3 || whole != null && !whole.Contains(fi)) continue;

            if (f.Sector is HullSectorKind.Open or HullSectorKind.Hatch or HullSectorKind.TurretRing or HullSectorKind.MantletOpening)
            {
                // Expose every edge of an open/hatch sector as a graspable climbing rim!
                for (int i = 0; i < n; i++)
                {
                    int a = f.Vertices[i], b = f.Vertices[(i + 1) % n];
                    data.RimEdges.Add(new CraftRimEdge(eval.Vertices[a].Position, eval.Vertices[b].Position, faceNormals[fi], f.SourceFaceIndex, f.Sector));
                }
                continue;
            }

            bool isGlass = f.Sector == HullSectorKind.Glass;
            var verts = isGlass ? data.GlassVertices : data.SolidVertices;
            var indices = isGlass ? data.GlassIndices : data.SolidIndices;
            Vector2 uv1 = new Vector2((Math.Clamp(f.MaterialSlot, 0, slots - 1) + 0.5f) / slots, 0f);
            Vector3 fn = faceNormals[fi];
            Vector3 primaryEdge = eval.Vertices[f.Vertices[1]].Position - eval.Vertices[f.Vertices[0]].Position;

            // Check whether this face's vertices should use smooth shading (if incident edges are soft) or crisp flat normals
            bool useSmooth = !isGlass && cage.SubdivisionLevel > 0 && IsFaceSmooth(f, eval.EdgeCreases);

            // Outer face (CCW outward)
            uint outerStart = (uint)verts.Count;
            for (int i = 0; i < n; i++)
            {
                int vi = f.Vertices[i];
                var hv = eval.Vertices[vi];
                Vector3 nrm = useSmooth ? smoothNormals[vi] : fn;
                Vector2 uv2 = ComputeMetricUV2(hv.Position, fn, primaryEdge, f.DetailTileMetres);
                Vector2 uv0 = new Vector2(i is 1 or 2 ? 1f : 0f, i is 2 or 3 ? 1f : 0f);
                verts.Add(new CraftMeshVertex
                {
                    Position = hv.Position,
                    Normal = nrm,
                    UV0 = uv0,
                    Color = hv.Color,
                    UV1 = uv1,
                    UV2 = uv2
                });
            }
            for (int i = 1; i < n - 1; i++)
            {
                indices.Add(outerStart);
                indices.Add(outerStart + (uint)i);
                indices.Add(outerStart + (uint)(i + 1));
            }

            // Inner cabin face (reversed winding, facing inward so every hull has a real interior!)
            uint innerStart = (uint)verts.Count;
            for (int i = 0; i < n; i++)
            {
                int vi = f.Vertices[i];
                Vector3 ip = isGlass ? eval.Vertices[vi].Position - fn * MathF.Max(0.012f, f.ThicknessMm * 0.001f) : innerPositions[vi];
                Vector3 nrm = useSmooth ? -smoothNormals[vi] : -fn;
                Vector2 uv2 = ComputeMetricUV2(ip, -fn, primaryEdge, f.DetailTileMetres);
                Vector2 uv0 = new Vector2(i is 1 or 2 ? 1f : 0f, i is 2 or 3 ? 1f : 0f);
                verts.Add(new CraftMeshVertex
                {
                    Position = ip,
                    Normal = nrm,
                    UV0 = uv0,
                    Color = eval.Vertices[vi].Color,
                    UV1 = uv1,
                    UV2 = uv2
                });
            }
            for (int i = 1; i < n - 1; i++)
            {
                indices.Add(innerStart);
                indices.Add(innerStart + (uint)(i + 1));
                indices.Add(innerStart + (uint)i);
            }

            // Cap exposed boundary edges (thickness rim around open cutouts, hatches, glass edges, and standalone plates!)
            for (int i = 0; i < n; i++)
            {
                int a = f.Vertices[i], b = f.Vertices[(i + 1) % n];
                var ek = EdgeKey(a, b);
                bool exposed = isGlass || !solidEdgeUsage.TryGetValue(ek, out int use) || use < 2;
                if (!exposed) continue;

                Vector3 oa = eval.Vertices[a].Position;
                Vector3 ob = eval.Vertices[b].Position;
                Vector3 ia = isGlass ? oa - fn * MathF.Max(0.012f, f.ThicknessMm * 0.001f) : innerPositions[a];
                Vector3 ib = isGlass ? ob - fn * MathF.Max(0.012f, f.ThicknessMm * 0.001f) : innerPositions[b];
                Vector3 capN = Vector3.Cross(ob - oa, ia - oa);
                capN = capN.LengthSquared() > 1e-8f ? Vector3.Normalize(capN) : fn;
                Vector3 edgeDir = ob - oa;

                uint capStart = (uint)verts.Count;
                Vector3[] quadPts = [oa, ia, ib, ob];
                Vector4[] quadCol = [eval.Vertices[a].Color, eval.Vertices[a].Color, eval.Vertices[b].Color, eval.Vertices[b].Color];
                for (int k = 0; k < 4; k++)
                {
                    verts.Add(new CraftMeshVertex
                    {
                        Position = quadPts[k],
                        Normal = capN,
                        UV0 = new Vector2(k is 2 or 3 ? 1f : 0f, k is 1 or 2 ? 1f : 0f),
                        Color = quadCol[k],
                        UV1 = uv1,
                        UV2 = ComputeMetricUV2(quadPts[k], capN, edgeDir, f.DetailTileMetres)
                    });
                }
                indices.Add(capStart); indices.Add(capStart + 1); indices.Add(capStart + 2);
                indices.Add(capStart); indices.Add(capStart + 2); indices.Add(capStart + 3);
            }

            // Build an oriented thin collider slab for BepuPhysics & server raycasts (preserves hollow interior & cutouts!)
            if (TryBuildSlabCollider(eval.Vertices, f, fn, out var slab))
                data.Colliders.Add(slab);
        }

        return data;
    }

    private static bool IsFaceSmooth(EvaluatedFace f, Dictionary<(int, int), float> creases)
    {
        int n = f.Vertices.Length;
        for (int i = 0; i < n; i++)
        {
            var ek = EdgeKey(f.Vertices[i], f.Vertices[(i + 1) % n]);
            if (creases.TryGetValue(ek, out float c) && c < 0.5f) return true;
        }
        return false;
    }

    private static Vector3 ComputeFaceNormal(List<HullVertex> verts, int[] faceVerts)
    {
        Vector3 n = Vector3.Zero;
        int count = faceVerts.Length;
        for (int i = 0; i < count; i++)
        {
            Vector3 a = verts[faceVerts[i]].Position;
            Vector3 b = verts[faceVerts[(i + 1) % count]].Position;
            n.X += (a.Y - b.Y) * (a.Z + b.Z);
            n.Y += (a.Z - b.Z) * (a.X + b.X);
            n.Z += (a.X - b.X) * (a.Y + b.Y);
        }
        return n.LengthSquared() > 1e-10f ? Vector3.Normalize(n) : Vector3.UnitY;
    }

    private static bool TryBuildSlabCollider(List<HullVertex> verts, EvaluatedFace f, Vector3 fn, out CraftColliderSlab slab)
    {
        slab = default;
        int n = f.Vertices.Length;
        if (n < 3 || fn.LengthSquared() < 0.5f) return false;

        Vector3 e0 = verts[f.Vertices[1]].Position - verts[f.Vertices[0]].Position;
        Vector3 tangent = e0 - fn * Vector3.Dot(e0, fn);
        if (tangent.LengthSquared() < 1e-6f)
        {
            Vector3 refAxis = MathF.Abs(fn.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
            tangent = Vector3.Cross(refAxis, fn);
        }
        tangent = Vector3.Normalize(tangent);
        Vector3 bitangent = Vector3.Normalize(Vector3.Cross(fn, tangent));

        float minU = float.MaxValue, maxU = float.MinValue;
        float minV = float.MaxValue, maxV = float.MinValue;
        float avgW = 0f;
        for (int i = 0; i < n; i++)
        {
            Vector3 p = verts[f.Vertices[i]].Position;
            float u = Vector3.Dot(p, tangent);
            float v = Vector3.Dot(p, bitangent);
            float w = Vector3.Dot(p, fn);
            if (u < minU) minU = u;
            if (u > maxU) maxU = u;
            if (v < minV) minV = v;
            if (v > maxV) maxV = v;
            avgW += w;
        }
        avgW /= n;

        float thickM = MathF.Max(0.02f, f.ThicknessMm * 0.001f);
        float sizeU = MathF.Max(0.04f, maxU - minU);
        float sizeV = MathF.Max(0.04f, maxV - minV);
        Vector3 center = tangent * ((minU + maxU) * 0.5f) + bitangent * ((minV + maxV) * 0.5f) + fn * (avgW - thickM * 0.5f);

        var rotMat = new Matrix4x4(
            tangent.X, tangent.Y, tangent.Z, 0f,
            bitangent.X, bitangent.Y, bitangent.Z, 0f,
            fn.X, fn.Y, fn.Z, 0f,
            0f, 0f, 0f, 1f);
        Quaternion rot = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(rotMat));
        slab = new CraftColliderSlab(center, rot, new Vector3(sizeU, sizeV, thickM), f.SourceFaceIndex, f.Sector);
        return true;
    }
}
