using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Systems.Particles;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Mesh;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Body;

/// <summary>
/// Blood running down the skin, in the damage texture's blood channel (A).
/// <para>
/// Blood lost from a wound (<see cref="AddBlood"/>, fed by WoundBleedSystem from the circulation's real loss) pools a
/// little at the wound and leaves it as rivulets: small parcels of blood that walk across the UV layout following a
/// flow field. The flow field holds, per cell of a coarse grid over the texture, which way gravity pulls along the skin
/// there (in texels) and how steep the skin is. It is rebuilt from the current pose while blood is moving, so a body
/// that turns over sends its blood the new way. A parcel runs fast where the skin is vertical and slows to a stop where
/// it is level, where it spreads into a pool. Each texel it crosses keeps some blood until it is saturated; blood then
/// runs over it, so a used track carries later blood further. A parcel that runs off its UV island (the skin turns
/// away under it, or an edge of the mesh) drips off as a particle.
/// </para>
/// <para>
/// The skin's normal is the skinned mesh normal, perturbed by a tangent-space normal map when one is set for the mesh
/// (<see cref="SetFlowNormalMap"/>), so bumps and creases bend the rivulets.
/// </para>
/// </summary>
public sealed partial class BodyDamageSystem
{
    [Dependency] private ParticleSystem _particles = default!;

    /// <summary>Which way blood runs (world, unit). The engine is Y-up and its physics pulls along -Y.</summary>
    public Vector3 Gravity = -Vector3.UnitY;
    /// <summary>Off: <see cref="AddBlood"/> does nothing and parcels stop.</summary>
    public bool BloodFlow = true;
    /// <summary>Share of the blood lost from a wound that stays on the skin (the rest drips straight off).</summary>
    public float SkinShare = 0.35f;
    /// <summary>Litres per square metre that make the skin fully bloody (alpha 1): a film about half a millimetre thick.</summary>
    public float FilmLitresPerSquareMetre = 0.5f;
    /// <summary>Speed (m/s) of a rivulet on vertical skin. It falls with the square of the slope.</summary>
    public float RunSpeed = 0.35f;
    /// <summary>Slope (sine of the skin's tilt) under which a rivulet stops and pools.</summary>
    public float PoolSlope = 0.22f;
    /// <summary>Blood (alpha) a texel keeps from a parcel crossing it; it fills up to 1, then passes the blood on.</summary>
    public float TrailDeposit = 0.18f;
    /// <summary>Blood (in fully-bloody texels) that makes one parcel.</summary>
    public float ParcelSize = 40f;
    /// <summary>How hard a normal map's relief steers the blood against gravity along the skin (1 = as hard as vertical skin).</summary>
    public float FlowNormalMapStrength = 0.6f;
    /// <summary>Triangles of the flow field rasterised per frame while a new one is being built (spreads the cost).</summary>
    public int FlowTrianglesPerFrame = 400;
    /// <summary>Seconds a running parcel may go without getting anywhere before it is left to pool where it is.</summary>
    public float StuckSeconds = 0.75f;
    /// <summary>Seconds between rebuilds of a body's flow field while blood runs on it.</summary>
    public float FlowRebuildSeconds = 0.25f;
    /// <summary>Parcels kept per body (the oldest dry up first).</summary>
    public int MaxParcelsPerBody = 48;

    /// <summary>Cells per side of the flow field (each covers <see cref="FlowCellTexels"/> x <see cref="FlowCellTexels"/> texels).</summary>
    public const int FlowSize = 128;
    public const int FlowCellTexels = BodyDamageTextures.Size / FlowSize;

    private struct FlowCell
    {
        public Vector2 Dir;          // unit, texels
        public float TexelsPerMetre; // along Dir
        public float Slope;          // 0 level .. 1 vertical
        public Vector3 Local;        // mesh-space point
        public Vector3 Normal;       // mesh space
        public Vector3 Down;         // mesh space, unit: the way blood runs along the skin here
        public Vector3 DuDp, DvDp;   // texels per mesh unit along the surface (for sub-cell positions)
        public bool Valid;
    }

    private struct Parcel
    {
        public Vector2 Pos;   // texels
        public float Volume;  // fully-bloody texels
        public float Age;
        public bool Pooled;
        public float PoolRadius;
        public Vector3 LastLocal; // mesh-space point of the last cell it crossed
        public bool HasLast;
        public float Depth;       // furthest it has got along gravity (mesh units)
        public float Stuck;       // seconds without progress
    }

    private struct Source
    {
        public Vector2 Texel;
        public float Pending; // fully-bloody texels not yet sent off
    }

    private sealed class BloodBody
    {
        public FlowCell[] Flow = new FlowCell[FlowSize * FlowSize];
        // The next flow field, rasterised a slice per frame from a pose snapshot, then swapped in.
        public FlowCell[] Back = new FlowCell[FlowSize * FlowSize];
        public bool HasFlow, Rebuilding;
        public int Cursor;
        public Vector3[] Positions = Array.Empty<Vector3>(), Normals = Array.Empty<Vector3>();
        public VulkanMeshAsset? Mesh;
        public Vector3 PendingGravity = -Vector3.UnitY;
        public float PendingScale = 1f;
        public (byte[] rgba, int w, int h) NormalMap;
        public float NormalMapStrength;
        public float FlowAge = float.MaxValue;
        /// <summary>Has painted into a damage texture: once that texture is gone (cleared, or its layer given to another
        /// body) the blood on it is gone too, and the running blood stops with it.</summary>
        public bool Painted;
        public float TexelArea; // m² per texel (skin area / covered texels)
        public float Scale = 1f;           // metres per mesh unit
        public Vector3 GravityLocal = -Vector3.UnitY;
        public readonly List<Parcel> Parcels = new();
        public readonly List<Source> Sources = new();
        public int DirtyX0 = int.MaxValue, DirtyY0 = int.MaxValue, DirtyX1, DirtyY1;
    }

    private readonly Dictionary<Entity, BloodBody> _blood = new();
    private readonly Dictionary<uint, (byte[] rgba, int w, int h)> _flowNormalMaps = new();
    private readonly List<Entity> _bloodScratch = new();
    private readonly Random _bloodRng = new(1234);

    /// <summary>Parcels running or pooling on a body (tests, debug).</summary>
    public int ParcelCount(Entity entity) => _blood.TryGetValue(entity, out var b) ? b.Parcels.Count : 0;
    public (int running, int pooled, float volume, float maxAge) ParcelStats(Entity entity)
    {
        if (!_blood.TryGetValue(entity, out var b)) return default;
        int r = 0, pl = 0; float v = 0, age = 0;
        foreach (var p in b.Parcels) { if (p.Pooled) pl++; else r++; v += p.Volume; age = MathF.Max(age, p.Age); }
        return (r, pl, v, age);
    }
    /// <summary>Parcels that ran off the skin and dripped (tests, debug).</summary>
    public int DrippedOff { get; private set; }
    /// <summary>Flow at a texel of a body's last flow field: UV direction and slope (tests, debug).</summary>
    public (Vector2 dir, float slope, bool valid) FlowAt(Entity entity, int x, int y)
    {
        if (!_blood.TryGetValue(entity, out var b)) return default;
        ref var c = ref b.Flow[(y / FlowCellTexels) * FlowSize + x / FlowCellTexels];
        return (c.Dir, c.Slope, c.Valid);
    }

    /// <summary>
    /// A tangent-space normal map (RGBA8, on UV0) that bends the blood's flow on every body with this mesh. Optional:
    /// without one the flow follows the mesh normals.
    /// </summary>
    public void SetFlowNormalMap(uint meshId, byte[] rgba, int width, int height)
    {
        if (rgba.Length < width * height * 4) return;
        _flowNormalMaps[meshId] = (rgba, width, height);
        foreach (var b in _blood.Values) b.FlowAge = float.MaxValue; // rebuild with it
    }

    public void ClearFlowNormalMap(uint meshId)
    {
        _flowNormalMaps.Remove(meshId);
        foreach (var b in _blood.Values) b.FlowAge = float.MaxValue;
    }

    /// <summary>World position of a texel's flow cell in the body's last flow field (tests, debug).</summary>
    public bool TryTexelToWorld(Entity entity, Vector2 texel, out Vector3 world)
    {
        world = default;
        if (!_blood.TryGetValue(entity, out var body) || !entity.IsAlive()) return false;
        ref FlowCell c = ref CellAt(body, texel);
        if (!c.Valid) return false;
        ref readonly var transform = ref entity.Get<TransformComponent>();
        world = Vector3.Transform(c.Local, transform.WorldMatrix.ToFloat() with { M41 = 0, M42 = 0, M43 = 0 })
                + transform.WorldMatrix.GetTranslation().ToFloat();
        return true;
    }

    /// <summary>Share of a body's skin cells (last flow field) level enough to pool on (tests, debug).</summary>
    public float PoolingShare(Entity entity)
    {
        if (!_blood.TryGetValue(entity, out var body)) return 0f;
        int valid = 0, level = 0;
        foreach (var c in body.Flow) { if (!c.Valid) continue; valid++; if (c.Slope < PoolSlope) level++; }
        return valid == 0 ? 0f : level / (float)valid;
    }

    /// <summary>The damage-texture texel (UV0 * size) of the skin nearest <paramref name="worldPoint"/>, in the current pose.</summary>
    public bool TryFindTexel(Entity entity, Vector3D<double> worldPoint, out Vector2 texel)
    {
        texel = default;
        if (!TryPrepare(entity, out var mesh, out var toLocal, out float scale)) return false;
        int nearest = NearestVertex(Vector3.Transform(Relative(entity, worldPoint), toLocal), mesh.SkinSourceVertices!.Length, out float distance);
        if (nearest < 0 || distance * scale > MaxSnapDistance) return false;
        texel = mesh.SkinSourceVertices![nearest].UV0 * BodyDamageTextures.Size;
        return true;
    }

    /// <summary>
    /// <paramref name="litres"/> of blood leave the skin at <paramref name="texel"/> (from <see cref="TryFindTexel"/>).
    /// <see cref="SkinShare"/> of it stays on the skin: it pools around the wound and runs down from there.
    /// </summary>
    public void AddBlood(Entity entity, Vector2 texel, float litres)
    {
        if (!BloodFlow || !(litres > 0f) || !entity.IsAlive()) return;
        var body = BodyFor(entity);
        if (body == null) return;
        float units = litres * SkinShare / (FilmLitresPerSquareMetre * body.TexelArea);
        for (int i = 0; i < body.Sources.Count; i++)
        {
            if (Vector2.DistanceSquared(body.Sources[i].Texel, texel) > 4f) continue;
            var s = body.Sources[i];
            s.Pending += units;
            body.Sources[i] = s;
            return;
        }
        body.Sources.Add(new Source { Texel = texel, Pending = units });
    }

    private BloodBody? BodyFor(Entity entity)
    {
        if (_blood.TryGetValue(entity, out var body)) return body;
        if (!TryPrepare(entity, out var mesh, out _, out float scale)) return null;
        body = new BloodBody { TexelArea = SkinTexelArea(mesh, scale) };
        _blood[entity] = body;
        return body;
    }

    /// <summary>Skin area (m²) per damage texel: the mesh's area over the texels its UVs cover (bind pose).</summary>
    private static float SkinTexelArea(VulkanMeshAsset mesh, float scale)
    {
        Vertex[] v = mesh.SkinSourceVertices!;
        uint[] idx = mesh.SkinSourceIndices!;
        double area = 0, uvArea = 0;
        for (int t = 0; t + 2 < idx.Length; t += 3)
        {
            uint a = idx[t], b = idx[t + 1], c = idx[t + 2];
            if (a >= v.Length || b >= v.Length || c >= v.Length) continue;
            area += Vector3.Cross(v[b].Position - v[a].Position, v[c].Position - v[a].Position).Length() * 0.5;
            uvArea += MathF.Abs(Cross(v[b].UV0 - v[a].UV0, v[c].UV0 - v[a].UV0)) * 0.5;
        }
        double texels = Math.Max(uvArea * BodyDamageTextures.Size * BodyDamageTextures.Size, 1.0);
        return (float)Math.Max(area * scale * scale / texels, 1e-9);
    }

    /// <summary>Milliseconds the last blood step took, and the slowest flow-field rebuild so far (profiling).</summary>
    public double LastBloodMs { get; private set; }
    public double MaxRebuildMs { get; private set; }
    public double MaxBloodMs { get; private set; }

    private void StepBlood(float deltaTime)
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        StepBloodInner(deltaTime);
        LastBloodMs = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        if (LastBloodMs > MaxBloodMs) MaxBloodMs = LastBloodMs;
    }

    private void StepBloodInner(float deltaTime)
    {
        if (_blood.Count == 0 || !(deltaTime > 0f)) return;
        float dt = MathF.Min(deltaTime, 0.1f);
        _bloodScratch.Clear();
        _bloodScratch.AddRange(_blood.Keys);
        foreach (var entity in _bloodScratch)
        {
            var body = _blood[entity];
            if (!entity.IsAlive() || !_textures.Has(entity) && (body.Painted || body.Sources.Count == 0 && body.Parcels.Count == 0))
            {
                _blood.Remove(entity);
                continue;
            }
            if (body.Sources.Count == 0 && body.Parcels.Count == 0) continue;
            if (!BloodFlow) continue;

            body.FlowAge += dt;
            if (!UpdateFlow(entity, body)) continue;

            Span<byte> pixels = _textures.Acquire(entity);
            body.Painted = true;
            EmitParcels(body, pixels);
            MoveParcels(entity, body, pixels, dt);

            if (body.DirtyX1 > body.DirtyX0 && body.DirtyY1 > body.DirtyY0)
                _textures.MarkDirty(entity, body.DirtyX0, body.DirtyY0, body.DirtyX1, body.DirtyY1);
            body.DirtyX0 = body.DirtyY0 = int.MaxValue;
            body.DirtyX1 = body.DirtyY1 = 0;
        }
    }

    /// <summary>
    /// Keeps the body's flow field current. The first one is built whole; after that a new one is rasterised from a
    /// pose snapshot a slice per frame (<see cref="FlowTrianglesPerFrame"/>) into a back buffer and swapped in when
    /// done, so no single frame pays for the whole mesh. Only while blood is running (pools need no flow).
    /// </summary>
    private bool UpdateFlow(Entity entity, BloodBody body)
    {
        long r0 = System.Diagnostics.Stopwatch.GetTimestamp();
        bool running = body.Sources.Count > 0;
        foreach (var p in body.Parcels) if (!p.Pooled) { running = true; break; }

        if (!body.HasFlow && !body.Rebuilding)
        {
            // First one: sliced like the rest; the wound's blood waits at the wound until it is ready (a few frames).
            if (!BeginRebuild(entity, body)) return false;
            body.NormalMapStrength = FlowNormalMapStrength;
        }
        if (body.Rebuilding)
        {
            int triangles = body.Mesh!.SkinSourceIndices!.Length / 3;
            int to = Math.Min(triangles, body.Cursor + Math.Max(64, FlowTrianglesPerFrame));
            RasterizeSlice(body, body.Cursor, to);
            body.Cursor = to;
            if (to >= triangles) FinishRebuild(body);
        }
        else if (running && body.HasFlow && body.FlowAge >= FlowRebuildSeconds)
        {
            if (BeginRebuild(entity, body)) body.NormalMapStrength = FlowNormalMapStrength;
        }

        double ms = System.Diagnostics.Stopwatch.GetElapsedTime(r0).TotalMilliseconds;
        if (ms > MaxRebuildMs) MaxRebuildMs = ms;
        return body.HasFlow;
    }

    private static void FinishRebuild(BloodBody body)
    {
        (body.Flow, body.Back) = (body.Back, body.Flow);
        body.GravityLocal = body.PendingGravity;
        body.Scale = body.PendingScale;
        body.HasFlow = true;
        body.Rebuilding = false;
        body.FlowAge = 0f;
    }

    /// <summary>Wounds: pool a little where the blood comes out, send the rest off as parcels.</summary>
    private void EmitParcels(BloodBody body, Span<byte> pixels)
    {
        for (int i = body.Sources.Count - 1; i >= 0; i--)
        {
            var s = body.Sources[i];
            if (s.Pending < ParcelSize * 0.25f) continue;
            // The wound itself fills first (up to fully bloody), the overflow leaves as a parcel.
            // At the parcel cap, the blood waits at the wound (running parcels are never cut short), but only a few
            // parcels' worth: the rest has dripped off by then (WoundBleedSystem's drips), so no backlog builds up.
            if (body.Parcels.Count >= MaxParcelsPerBody)
            {
                s.Pending = MathF.Min(s.Pending, ParcelSize * 4f);
                body.Sources[i] = s;
                continue;
            }
            float left = Deposit(body, pixels, s.Texel, s.Pending * 0.3f, 1.5f, 1f);
            float volume = s.Pending * 0.7f + left;
            s.Pending = 0f;
            while (volume > 0.5f && body.Parcels.Count < MaxParcelsPerBody)
            {
                float v = MathF.Min(volume, ParcelSize);
                volume -= v;
                // Leave from a ring around the wound so rivulets don't all share one line.
                var jitter = new Vector2(_bloodRng.NextSingle() - 0.5f, _bloodRng.NextSingle() - 0.5f) * 4f;
                body.Parcels.Add(new Parcel { Pos = s.Texel + jitter, Volume = v });
            }
            s.Pending += volume;
            body.Sources[i] = s;
        }
    }

    private void MoveParcels(Entity entity, BloodBody body, Span<byte> pixels, float dt)
    {
        for (int i = body.Parcels.Count - 1; i >= 0; i--)
        {
            var p = body.Parcels[i];
            p.Age += dt;

            int index = CellIndex(p.Pos);
            if (!body.Flow[index].Valid)
            {
                // Started off the skin (a wound on a UV edge): snap onto the nearest skin cell, or drip.
                if (!p.HasLast || !Snap(body, p.LastLocal, index, 0.03f, out index)) { DripOff(entity, body, p); body.Parcels.RemoveAt(i); continue; }
                p.Pos = CellCentre(index);
            }
            ref FlowCell cell = ref body.Flow[index];
            if (!p.HasLast) { p.LastLocal = cell.Local; p.Depth = Vector3.Dot(cell.Local, body.GravityLocal); p.HasLast = true; }

            if (p.Pooled || cell.Slope < PoolSlope)
            {
                // Level skin: spread into a pool, growing outward as the middle fills.
                p.Pooled = true;
                p.PoolRadius = MathF.Max(p.PoolRadius, 1.5f);
                p.Volume = Deposit(body, pixels, p.Pos, p.Volume, p.PoolRadius, 1f);
                p.PoolRadius += 0.5f;
                // A pool that overflows the flat spot it sits on starts running again.
                if (p.Volume > 0.5f && p.PoolRadius > 3f && cell.Slope >= PoolSlope * 0.5f) { p.Pooled = false; p.PoolRadius = 0f; }
                if (p.Volume <= 0.5f || p.PoolRadius > 24f) { body.Parcels.RemoveAt(i); continue; }
                body.Parcels[i] = p;
                continue;
            }

            // Running: walk down the skin in the mesh's own space (so a rivulet keeps its line across UV seams and
            // islands), a fraction of a cell at a time, and find the skin cell under each new point. Faster on steep skin.
            float remaining = RunSpeed * cell.Slope * cell.Slope * dt / body.Scale; // mesh units
            bool gone = false;
            int guard = 0;
            while (remaining > 0f && guard++ < 64)
            {
                ref FlowCell c = ref body.Flow[index];
                if (c.Slope < PoolSlope) { p.Pooled = true; break; }
                float cellSize = FlowCellTexels / MathF.Max(c.TexelsPerMetre, 1e-3f) / body.Scale; // mesh units
                float step = MathF.Min(remaining, cellSize * 0.5f);
                remaining -= step;
                Vector3 target = p.LastLocal + c.Down * step;
                if (!Snap(body, target, index, cellSize * 1.6f, out int next))
                {
                    if (!Snap(body, target, -1, 0.02f / body.Scale, out next)) { gone = true; break; } // nothing there: runs off the body
                }
                // Keep the exact point on the surface as the cell's plane allows (no drift off the skin).
                ref FlowCell n = ref body.Flow[next];
                Vector3 onSkin = n.Local + (target - n.Local) - n.Normal * Vector3.Dot(target - n.Local, n.Normal);
                Vector2 from = p.Pos;
                Vector2 to = CellCentre(next) + SubCell(n, onSkin);
                p.LastLocal = onSkin;
                p.Pos = to;
                index = next;
                // Trail: along the texels between (same island) or just the new point (across a seam).
                float gap = Vector2.Distance(from, to);
                int dots = gap < FlowCellTexels * 3f ? Math.Max(1, (int)MathF.Ceiling(gap)) : 1;
                for (int k = 1; k <= dots && p.Volume > 0.05f; k++)
                    p.Volume = Deposit(body, pixels, Vector2.Lerp(from, to, k / (float)dots), p.Volume, 0.9f, TrailDeposit);
                if (p.Volume <= 0.05f) { gone = true; break; }
            }
            if (gone && p.Volume > 0.05f) DripOff(entity, body, p);
            // A rivulet that stops getting anywhere (a crease, a seam it can't cross) pools where it is.
            if (!gone && !p.Pooled)
            {
                // Progress is getting further down, not just moving (it may rock between two cells on a crease).
                float depth = Vector3.Dot(p.LastLocal, body.GravityLocal);
                if ((depth - p.Depth) * body.Scale > 0.005f) { p.Depth = depth; p.Stuck = 0f; }
                else if ((p.Stuck += dt) > StuckSeconds) p.Pooled = true;
            }
            if (gone || p.Age > 8f) { body.Parcels.RemoveAt(i); continue; }
            body.Parcels[i] = p;
        }
    }

    private static int CellIndex(Vector2 texel)
    {
        int cx = Math.Clamp((int)(texel.X / FlowCellTexels), 0, FlowSize - 1);
        int cy = Math.Clamp((int)(texel.Y / FlowCellTexels), 0, FlowSize - 1);
        return cy * FlowSize + cx;
    }

    private static Vector2 CellCentre(int index) => new((index % FlowSize + 0.5f) * FlowCellTexels, (index / FlowSize + 0.5f) * FlowCellTexels);

    /// <summary>Texel offset of a point on the skin from its cell's centre (through the cell's UV tangents).</summary>
    private static Vector2 SubCell(in FlowCell c, Vector3 local)
    {
        Vector3 d = local - c.Local;
        Vector2 o = new(Vector3.Dot(d, c.DuDp), Vector3.Dot(d, c.DvDp));
        float half = FlowCellTexels * 0.5f;
        return Vector2.Clamp(o, new Vector2(-half), new Vector2(half));
    }

    /// <summary>
    /// The skin cell nearest to <paramref name="local"/>: among the 7x7 cells around <paramref name="near"/> (the same UV
    /// island), or over the whole body when <paramref name="near"/> is -1 (across a seam). False past <paramref name="maxDistance"/>.
    /// </summary>
    private static bool Snap(BloodBody body, Vector3 local, int near, float maxDistance, out int index)
    {
        index = -1;
        float best = maxDistance * maxDistance;
        if (near >= 0)
        {
            int cx = near % FlowSize, cy = near / FlowSize;
            for (int y = Math.Max(0, cy - 3); y <= Math.Min(FlowSize - 1, cy + 3); y++)
                for (int x = Math.Max(0, cx - 3); x <= Math.Min(FlowSize - 1, cx + 3); x++)
                {
                    ref FlowCell c = ref body.Flow[y * FlowSize + x];
                    if (!c.Valid) continue;
                    float d = Vector3.DistanceSquared(c.Local, local);
                    if (d < best) { best = d; index = y * FlowSize + x; }
                }
            return index >= 0;
        }
        for (int i = 0; i < body.Flow.Length; i++)
        {
            ref FlowCell c = ref body.Flow[i];
            if (!c.Valid) continue;
            float d = Vector3.DistanceSquared(c.Local, local);
            if (d < best) { best = d; index = i; }
        }
        return index >= 0;
    }

    /// <summary>
    /// Puts up to <paramref name="volume"/> (fully-bloody texels) of blood in a disc of <paramref name="radius"/> texels,
    /// each texel taking at most <paramref name="perTexel"/> and none past 1. Returns what is left.
    /// </summary>
    private float Deposit(BloodBody body, Span<byte> pixels, Vector2 center, float volume, float radius, float perTexel)
    {
        const int size = BodyDamageTextures.Size;
        int x0 = Math.Max(0, (int)MathF.Floor(center.X - radius)), x1 = Math.Min(size - 1, (int)MathF.Ceiling(center.X + radius));
        int y0 = Math.Max(0, (int)MathF.Floor(center.Y - radius)), y1 = Math.Min(size - 1, (int)MathF.Ceiling(center.Y + radius));
        float r2 = radius * radius;
        for (int y = y0; y <= y1 && volume > 0f; y++)
        {
            for (int x = x0; x <= x1 && volume > 0f; x++)
            {
                float dx = x + 0.5f - center.X, dy = y + 0.5f - center.Y;
                float d2 = dx * dx + dy * dy;
                if (d2 > r2) continue;
                // Only on skin (the flow field marks the texels the UV layout covers).
                if (!body.Flow[(y / FlowCellTexels) * FlowSize + x / FlowCellTexels].Valid) continue;
                float falloff = 1f - 0.5f * d2 / MathF.Max(r2, 1e-4f);
                int p = (y * size + x) * 4 + BodyDamageTextures.ChannelBlood;
                float have = pixels[p] / 255f;
                float take = MathF.Min(MathF.Min(perTexel * falloff, 1f - have), volume);
                if (take <= 0.002f) continue;
                pixels[p] = (byte)Math.Min(255f, (have + take) * 255f + 0.5f);
                volume -= take;
                if (x < body.DirtyX0) body.DirtyX0 = x;
                if (y < body.DirtyY0) body.DirtyY0 = y;
                if (x + 1 > body.DirtyX1) body.DirtyX1 = x + 1;
                if (y + 1 > body.DirtyY1) body.DirtyY1 = y + 1;
            }
        }
        return volume;
    }

    private static ref FlowCell CellAt(BloodBody body, Vector2 texel)
    {
        int cx = Math.Clamp((int)(texel.X / FlowCellTexels), 0, FlowSize - 1);
        int cy = Math.Clamp((int)(texel.Y / FlowCellTexels), 0, FlowSize - 1);
        return ref body.Flow[cy * FlowSize + cx];
    }

    private void DripOff(Entity entity, BloodBody body, Parcel p)
    {
        DrippedOff++;
        // The last valid cell on the way gives the point in the mesh; the drip leaves from there.
        Vector2 back = p.Pos;
        for (int k = 0; k < 6; k++)
        {
            ref FlowCell c = ref CellAt(body, back);
            if (c.Valid)
            {
                ref readonly var transform = ref entity.Get<TransformComponent>();
                Vector3 world = Vector3.Transform(c.Local, transform.WorldMatrix.ToFloat() with { M41 = 0, M42 = 0, M43 = 0 })
                                + transform.WorldMatrix.GetTranslation().ToFloat();
                _particles.EmitBlood(world, Gravity, 0f, 0.2f);
                return;
            }
            back -= Vector2.Normalize(p.Pos - back + new Vector2(1e-3f)) * FlowCellTexels;
        }
    }

    // =========================================================================================================
    // Flow field
    // =========================================================================================================

    /// <summary>Skins the body and rasterises every triangle into the flow grid: which way gravity runs there, in texels.</summary>
    private bool BeginRebuild(Entity entity, BloodBody body)
    {
        if (!TryPrepare(entity, out var mesh, out var toLocal, out float scale)) return false;
        Vertex[] vertices = mesh.SkinSourceVertices!;
        uint[] indices = mesh.SkinSourceIndices!;
        int count = vertices.Length;

        // Smooth normals of the current pose (by vertex; UV seams split vertices, so seams get their faces' normals).
        if (body.Positions.Length < count) { body.Positions = new Vector3[count]; body.Normals = new Vector3[count]; }
        _skinned.AsSpan(0, count).CopyTo(body.Positions);
        Span<Vector3> normals = body.Normals.AsSpan(0, count);
        normals.Clear();
        for (int t = 0; t + 2 < indices.Length; t += 3)
        {
            uint a = indices[t], b = indices[t + 1], c = indices[t + 2];
            if (a >= count || b >= count || c >= count) continue;
            Vector3 n = Vector3.Cross(_skinned[b] - _skinned[a], _skinned[c] - _skinned[a]);
            normals[(int)a] += n; normals[(int)b] += n; normals[(int)c] += n;
        }
        // Keep the mesh's own winding: if the computed normals point opposite its authored ones, flip them.
        float agree = 0f;
        for (int i = 0; i < count; i += Math.Max(1, count / 64)) agree += Vector3.Dot(normals[i], vertices[i].Normal);
        float flip = agree < 0f ? -1f : 1f;
        for (int i = 0; i < count; i++)
        {
            float len = normals[i].Length();
            normals[i] = len > 1e-12f ? normals[i] * (flip / len) : vertices[i].Normal;
        }

        Vector3 g = Vector3.TransformNormal(Gravity, toLocal);
        g = g.LengthSquared() > 1e-12f ? Vector3.Normalize(g) : -Vector3.UnitY;
        body.PendingGravity = g;
        body.PendingScale = scale;
        body.Mesh = mesh;
        body.NormalMap = _flowNormalMaps.TryGetValue(entity.Get<RenderMeshComponent>().MeshId, out var normalMap) ? normalMap : default;
        Array.Clear(body.Back);
        body.Cursor = 0;
        body.Rebuilding = true;
        return true;
    }

    /// <summary>Rasterises triangles [from, to) of the snapshot into the back flow field.</summary>
    private static void RasterizeSlice(BloodBody body, int fromTriangle, int toTriangle)
    {
        Vertex[] vertices = body.Mesh!.SkinSourceVertices!;
        uint[] indices = body.Mesh.SkinSourceIndices!;
        int count = vertices.Length;
        Vector3[] skinned = body.Positions, normals = body.Normals;
        Vector3 g = body.PendingGravity;
        float scale = body.PendingScale;
        var normalMap = body.NormalMap;
        float strength = body.NormalMapStrength;

        const float cellScale = 1f / FlowCellTexels;
        for (int t = fromTriangle * 3; t + 2 < indices.Length && t < toTriangle * 3; t += 3)
        {
            uint ia = indices[t], ib = indices[t + 1], ic = indices[t + 2];
            if (ia >= count || ib >= count || ic >= count) continue;
            Vector2 ua = vertices[ia].UV0 * BodyDamageTextures.Size, ub = vertices[ib].UV0 * BodyDamageTextures.Size, uc = vertices[ic].UV0 * BodyDamageTextures.Size;
            Vector3 pa = skinned[ia], pb = skinned[ib], pc = skinned[ic];

            // Tangent frame: dP = T du + B dv (texels).
            Vector2 d1 = ub - ua, d2 = uc - ua;
            float det = d1.X * d2.Y - d1.Y * d2.X;
            if (MathF.Abs(det) < 1e-8f) continue;
            Vector3 e1 = pb - pa, e2 = pc - pa;
            Vector3 T = (e1 * d2.Y - e2 * d1.Y) / det;
            Vector3 B = (e2 * d1.X - e1 * d2.X) / det;

            // Rasterise the triangle at flow-cell centres (dilated half a cell so thin islands keep their cells).
            Vector2 a = ua * cellScale, b = ub * cellScale, c = uc * cellScale;
            float area = Cross(b - a, c - a);
            if (MathF.Abs(area) < 1e-9f) continue;
            float sign = MathF.Sign(area);
            int x0 = Math.Max(0, (int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X)) - 0.5f));
            int y0 = Math.Max(0, (int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) - 0.5f));
            int x1 = Math.Min(FlowSize, (int)MathF.Ceiling(MathF.Max(a.X, MathF.Max(b.X, c.X)) + 0.5f));
            int y1 = Math.Min(FlowSize, (int)MathF.Ceiling(MathF.Max(a.Y, MathF.Max(b.Y, c.Y)) + 0.5f));
            float lenBC = MathF.Max((c - b).Length(), 1e-6f), lenCA = MathF.Max((a - c).Length(), 1e-6f), lenAB = MathF.Max((b - a).Length(), 1e-6f);

            for (int y = y0; y < y1; y++)
            {
                for (int x = x0; x < x1; x++)
                {
                    Vector2 q = new(x + 0.5f, y + 0.5f);
                    float wa = Cross(c - b, q - b) * sign, wb = Cross(a - c, q - c) * sign, wc = Cross(b - a, q - a) * sign;
                    bool inside = wa >= 0 && wb >= 0 && wc >= 0;
                    ref FlowCell cell = ref body.Back[y * FlowSize + x];
                    if (!inside && (cell.Valid || wa < -0.5f * lenBC || wb < -0.5f * lenCA || wc < -0.5f * lenAB)) continue;
                    wa = MathF.Max(wa, 0f); wb = MathF.Max(wb, 0f); wc = MathF.Max(wc, 0f);
                    float sum = wa + wb + wc;
                    if (sum <= 0f) continue;
                    wa /= sum; wb /= sum; wc /= sum;

                    Vector3 n = Vector3.Normalize(normals[(int)ia] * wa + normals[(int)ib] * wb + normals[(int)ic] * wc);
                    Vector2 uvHere = (ua * wa + ub * wb + uc * wc);
                    Vector2 relief = Vector2.Zero;
                    if (normalMap.rgba != null) n = PerturbNormal(n, T, B, normalMap, uvHere, out relief);

                    // Gravity along the skin, then the texel direction that moves the surface that way.
                    Vector3 gt = g - n * Vector3.Dot(n, g);
                    float slope = gt.Length();
                    float tt = Vector3.Dot(T, T), tb = Vector3.Dot(T, B), bb = Vector3.Dot(B, B);
                    float m = tt * bb - tb * tb;
                    if (MathF.Abs(m) < 1e-18f) continue;
                    float rt = Vector3.Dot(T, gt), rb = Vector3.Dot(B, gt);
                    Vector2 dir = new((bb * rt - tb * rb) / m, (tt * rb - tb * rt) / m);
                    // The relief the normal map describes steers the rivulet downhill of its bumps (water runs off a
                    // bump toward the way its normal leans), on top of gravity along the skin.
                    if (relief != Vector2.Zero && dir.LengthSquared() > 1e-18f)
                        dir = Vector2.Normalize(dir) * slope + relief * strength;
                    float dirLen = dir.Length();
                    Vector2 unit = dirLen > 1e-12f ? dir / dirLen : Vector2.Zero;
                    float metresPerTexel = (T * unit.X + B * unit.Y).Length() * scale;

                    cell.Dir = unit;
                    cell.Slope = unit == Vector2.Zero ? 0f : slope;
                    cell.TexelsPerMetre = metresPerTexel > 1e-9f ? 1f / metresPerTexel : 0f;
                    cell.Local = pa * wa + pb * wb + pc * wc;
                    cell.Normal = n;
                    Vector3 down = T * unit.X + B * unit.Y;
                    down -= n * Vector3.Dot(down, n);
                    cell.Down = down.LengthSquared() > 1e-18f ? Vector3.Normalize(down) : Vector3.Zero;
                    // Inverse of [T B] on the tangent plane: texels per mesh unit along the surface.
                    cell.DuDp = (T * bb - B * tb) / m;
                    cell.DvDp = (B * tt - T * tb) / m;
                    cell.Valid = true;
                }
            }
        }
    }

    /// <summary>Bends <paramref name="n"/> by a tangent-space normal map sample at <paramref name="texel"/> (damage-texture texels).</summary>
    private static Vector3 PerturbNormal(Vector3 n, Vector3 T, Vector3 B, (byte[] rgba, int w, int h) map, Vector2 texel, out Vector2 relief)
    {
        int x = Math.Clamp((int)(texel.X / BodyDamageTextures.Size * map.w), 0, map.w - 1);
        int y = Math.Clamp((int)(texel.Y / BodyDamageTextures.Size * map.h), 0, map.h - 1);
        int i = (y * map.w + x) * 4;
        Vector3 ts = new(map.rgba[i] / 127.5f - 1f, map.rgba[i + 1] / 127.5f - 1f, map.rgba[i + 2] / 127.5f - 1f);
        relief = new Vector2(ts.X, ts.Y);
        // Gram-Schmidt the UV tangents against the normal.
        Vector3 t = T - n * Vector3.Dot(n, T);
        t = t.LengthSquared() > 1e-18f ? Vector3.Normalize(t) : Vector3.Normalize(Vector3.Cross(n, MathF.Abs(n.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
        Vector3 b = Vector3.Cross(n, t);
        if (Vector3.Dot(b, B) < 0f) b = -b;
        Vector3 bent = t * ts.X + b * ts.Y + n * MathF.Max(ts.Z, 0.05f);
        return bent.LengthSquared() > 1e-12f ? Vector3.Normalize(bent) : n;
    }
}
