using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Systems.Particles;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Systems.Gravity;
using Silk.NET.Maths;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Client.Graphics.Vulkan;

namespace Asswipe.Client.Systems.Body;

/// <summary>
/// Blood running down the skin. The running itself is on the GPU (<see cref="BloodFlowPass"/>): this side turns blood
/// lost at a wound (<see cref="AddBlood"/>, fed by WoundBleedSystem from the circulation's real loss) into parcels on
/// the body's surface, keeps each bleeding body declared to the pass, and turns the drips the pass reads back into drip
/// particles. Parcels follow gravity along the skinned surface and cross UV seams; see BloodFlowPass. Any other fluid runs in
/// the same way (<see cref="AddFluid"/>, fed by <see cref="SkinFluidSystem"/>).
/// </summary>
public sealed partial class BodyDamageSystem
{
    [Dependency] private ParticleSystem _particles = default!;
    [Dependency] private GravitySystem _gravity = default!;
    [Dependency] private BloodFlowPass _bloodPass = default!;

    /// <summary>Off: <see cref="AddBlood"/> does nothing and the running blood stops.</summary>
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
    /// <summary>How hard a normal map's relief steers the blood (0 = not at all, 1 = follows the bent normal).</summary>
    public float FlowNormalMapStrength = 0.6f;
    /// <summary>Seconds a running parcel may go without getting anywhere before it is left to pool where it is.</summary>
    public float StuckSeconds = 0.75f;
    /// <summary>Seconds a parcel lives (running, then pooling).</summary>
    public float ParcelLife = 8f;
    /// <summary>Most parcels sent off one wound in a frame (a backlog waits).</summary>
    public int MaxParcelsPerSourcePerFrame = 2;

    private struct Source
    {
        public SkinPoint At;
        public float Pending; // fully-bloody texels not yet sent off
        public float Quiet;   // seconds since blood last came out here
        public byte Fluid;
        public bool Came;     // it landed or came over: all of it runs on
        public bool Arrived;  // over from a body that touches here
    }

    private sealed class BloodBody
    {
        public BloodFlowPass.MeshRecord? Mesh;
        public readonly List<Source> Sources = new();
        /// <summary>Seconds since blood was last sent off: the body stays declared to the pass while its parcels live.</summary>
        public float Idle;
        /// <summary>What <see cref="BodyDamageTextures.FluidOther"/> on it is.</summary>
        public string Other = "Water";
    }

    private readonly Dictionary<Entity, BloodBody> _blood = new();
    private readonly List<Entity> _bloodScratch = new();

    /// <summary>What went over from one body to another that touches it, in litres so far (tests, debug).</summary>
    public float CrossedLitres { get; private set; }
    /// <summary>Bodies that a fluid runs on.</summary>
    public IReadOnlyCollection<Entity> WetBodies => _blood.Keys;
    /// <summary>Fluid that did not fit on the skin and was thrown off as drops, in litres so far (tests, debug).</summary>
    public float SpilledLitres { get; private set; }
    /// <summary>Times fluid that did not fit was thrown off (tests, debug).</summary>
    public int Spills { get; private set; }

    // Where fluid was last painted on each body (mesh space): the GPU's overflow comes back without a place.
    private readonly Dictionary<Entity, Vector3> _fluidPaintedAt = new();
    /// <summary>Parcels that ran off the skin and dripped (tests, debug).</summary>
    public int DrippedOff { get; private set; }
    public float DrippedLitres { get; private set; }
    /// <summary>Parcels sent off so far (tests, debug).</summary>
    public long ParcelsSent => _bloodPass.ParcelsEmitted;
    /// <summary>Milliseconds the last blood step took on the CPU, and the slowest so far (profiling).</summary>
    public double LastBloodMs { get; private set; }
    public double MaxBloodMs { get; private set; }

    /// <summary>
    /// A tangent-space normal map (RGBA8, on UV0) that bends the blood's flow on every body with this mesh. Optional:
    /// without one the flow follows the mesh's own surface.
    /// </summary>
    public void SetFlowNormalMap(uint meshId, byte[] rgba, int width, int height)
    {
        var mesh = _mesh.GetMesh(meshId);
        if (mesh != null) _bloodPass.SetNormalMap(mesh, rgba, width, height, FlowNormalMapStrength);
    }

    public void ClearFlowNormalMap(uint meshId)
    {
        var mesh = _mesh.GetMesh(meshId);
        if (mesh != null) _bloodPass.SetNormalMap(mesh, null, 0, 0, 0f);
    }

    /// <summary>The damage-texture texel (UV0 * size) of the skin nearest <paramref name="worldPoint"/>, in the current pose.</summary>
    public bool TryFindTexel(Entity entity, Vector3D<double> worldPoint, out Vector2 texel)
    {
        texel = default;
        if (!TryFindSkin(entity, worldPoint, out var at)) return false;
        var mesh = _mesh.GetMesh(entity.Get<RenderMeshComponent>().MeshId)!;
        texel = UvAt(mesh, at) * BodyDamageTextures.Size;
        return true;
    }

    /// <summary>The point of the skin nearest <paramref name="worldPoint"/> in the current pose (no further than <see cref="MaxSnapDistance"/>).</summary>
    public bool TryFindSkin(Entity entity, Vector3D<double> worldPoint, out SkinPoint at)
    {
        at = default;
        if (!TryPrepare(entity, out var mesh, out var toLocal, out float scale)) return false;
        Vector3 p = Vector3.Transform(Relative(entity, worldPoint), toLocal);
        uint[] idx = mesh.SkinSourceIndices!;
        int count = mesh.SkinSourceVertices!.Length;
        float best = float.MaxValue;
        for (int t = 0; t + 2 < idx.Length; t += 3)
        {
            if (t % BlockIndices == 0)
            {
                var (min, max) = _bounds[t / BlockIndices];
                float limit = MaxSnapDistance / scale;
                if (Vector3.DistanceSquared(p, Vector3.Clamp(p, min, max)) > MathF.Min(best, limit * limit))
                {
                    t += BlockIndices - 3;
                    continue;
                }
            }
            uint ia = idx[t], ib = idx[t + 1], ic = idx[t + 2];
            if (ia >= count || ib >= count || ic >= count) continue;
            Vector3 a = _skinned[ia], b = _skinned[ib], c = _skinned[ic];
            // Cheap reject on the nearest corner and the longest edge.
            float corner = MathF.Min(Vector3.DistanceSquared(p, a), MathF.Min(Vector3.DistanceSquared(p, b), Vector3.DistanceSquared(p, c)));
            float edge = MathF.Max(Vector3.DistanceSquared(a, b), MathF.Max(Vector3.DistanceSquared(b, c), Vector3.DistanceSquared(c, a)));
            if (MathF.Sqrt(corner) - MathF.Sqrt(edge) > MathF.Sqrt(best)) continue;
            Vector3 q = ClosestOnTriangle(p, a, b, c, out float b1, out float b2);
            float d = Vector3.DistanceSquared(p, q);
            if (d < best) { best = d; at = new SkinPoint((uint)(t / 3), b1, b2); }
        }
        return best < float.MaxValue && MathF.Sqrt(best) * scale <= MaxSnapDistance;
    }

    /// <summary>World position of a skin point in the body's current pose (tests, debug).</summary>
    public bool SkinPointToWorld(Entity entity, SkinPoint at, out Vector3D<double> world)
    {
        world = default;
        if (!TryPrepare(entity, out var mesh, out _, out _)) return false;
        uint[] idx = mesh.SkinSourceIndices!;
        int t = (int)at.Triangle * 3;
        if (t + 2 >= idx.Length) return false;
        Vector3 local = _skinned[idx[t]] * (1f - at.B1 - at.B2) + _skinned[idx[t + 1]] * at.B1 + _skinned[idx[t + 2]] * at.B2;
        ref readonly var transform = ref entity.Get<TransformComponent>();
        world = Vector3.Transform(local, transform.WorldMatrix.ToFloat() with { M41 = 0, M42 = 0, M43 = 0 }).ToDouble() + transform.WorldMatrix.GetTranslation();
        return true;
    }

    /// <summary>UV0 of a skin point (tests, debug).</summary>
    public Vector2 SkinPointUv(Entity entity, SkinPoint at)
    {
        var mesh = _mesh.GetMesh(entity.Get<RenderMeshComponent>().MeshId);
        return mesh == null ? default : UvAt(mesh, at);
    }

    private static Vector2 UvAt(VulkanMeshAsset mesh, SkinPoint at)
    {
        uint[] idx = mesh.SkinSourceIndices!;
        Vertex[] v = mesh.SkinSourceVertices!;
        int t = (int)at.Triangle * 3;
        return v[idx[t]].UV0 * (1f - at.B1 - at.B2) + v[idx[t + 1]].UV0 * at.B1 + v[idx[t + 2]].UV0 * at.B2;
    }

    /// <summary>Closest point of triangle abc to p, with its barycentrics of b and c (Ericson, Real-Time Collision Detection).</summary>
    private static Vector3 ClosestOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c, out float v, out float w)
    {
        Vector3 ab = b - a, ac = c - a, ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0f && d2 <= 0f) { v = 0; w = 0; return a; }
        Vector3 bp = p - b;
        float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0f && d4 <= d3) { v = 1; w = 0; return b; }
        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0f && d1 >= 0f && d3 <= 0f) { v = d1 / (d1 - d3); w = 0; return a + v * ab; }
        Vector3 cp = p - c;
        float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0f && d5 <= d6) { v = 0; w = 1; return c; }
        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0f && d2 >= 0f && d6 <= 0f) { w = d2 / (d2 - d6); v = 0; return a + w * ac; }
        float va = d3 * d6 - d5 * d4;
        if (va <= 0f && d4 - d3 >= 0f && d5 - d6 >= 0f)
        {
            w = (d4 - d3) / ((d4 - d3) + (d5 - d6));
            v = 1f - w;
            return b + w * (c - b);
        }
        float denom = 1f / (va + vb + vc);
        v = vb * denom;
        w = vc * denom;
        return a + ab * v + ac * w;
    }

    /// <summary>
    /// <paramref name="litres"/> of blood leave the skin at <paramref name="at"/> (from <see cref="TryFindSkin"/>).
    /// <see cref="SkinShare"/> of it stays on the skin: it pools around the wound and runs down from there.
    /// </summary>
    public void AddBlood(Entity entity, SkinPoint at, float litres)
    {
        if (!BloodFlow || !(litres > 0f) || !entity.IsAlive()) return;
        var body = BodyFor(entity);
        if (body?.Mesh == null) return;
        float units = litres * SkinShare / (FilmLitresPerSquareMetre * body.Mesh.TexelArea);
        for (int i = 0; i < body.Sources.Count; i++)
        {
            if (body.Sources[i].At != at || body.Sources[i].Came) continue;
            var s = body.Sources[i];
            s.Pending = MathF.Min(s.Pending + units, ParcelSize * 4f); // a backlog past this dries where it is
            s.Quiet = 0f;
            body.Sources[i] = s;
            return;
        }
        body.Sources.Add(new Source { At = at, Pending = units, Fluid = BodyDamageTextures.FluidBlood });
    }

    /// <summary>
    /// <paramref name="litres"/> of a fluid (a <see cref="FluidPrototype"/>) come onto the skin at <paramref name="at"/> and run on
    /// from there, all of it. False when this body can't take it.
    /// </summary>
    /// <param name="arrived">It came over from a body that touches this one there.</param>
    public bool AddFluid(Entity entity, SkinPoint at, string fluid, float litres, bool arrived = false)
    {
        if (!BloodFlow || !(litres > 0f) || !entity.IsAlive() || BodyFor(entity) is not { Mesh: { } mesh } body) return false;
        if (!_textures.Has(entity)) _textures.Acquire(entity);
        byte type = TypeOf(fluid);
        if (type == BodyDamageTextures.FluidOther) body.Other = fluid;
        float units = litres / (FilmLitresPerSquareMetre * mesh.TexelArea);
        int i = body.Sources.FindIndex(s => s.Came && s.Arrived == arrived && s.Fluid == type && s.At.Triangle == at.Triangle);
        if (i < 0) body.Sources.Add(new Source { At = at, Pending = units, Fluid = type, Came = true, Arrived = arrived });
        else body.Sources[i] = body.Sources[i] with { Pending = body.Sources[i].Pending + units, Quiet = 0f };
        body.Idle = 0f;
        return true;
    }

    /// <summary>What a fluid is on the skin (<see cref="BodyDamageTextures"/>).</summary>
    public byte TypeOf(string fluid) => fluid == Water ? BodyDamageTextures.FluidWater
        : fluid == Mud ? BodyDamageTextures.FluidMud
        : fluid == Oil ? BodyDamageTextures.FluidOil
        : fluid is ParticleSystem.VenousBlood or ParticleSystem.ArterialBlood || Proto.TryIndex<FluidPrototype>(fluid)?.Tags.Contains("Blood") == true ? BodyDamageTextures.FluidBlood
        : BodyDamageTextures.FluidOther;

    private string NameOf(Entity entity, byte type) => type switch
    {
        BodyDamageTextures.FluidWater => Water,
        BodyDamageTextures.FluidMud or BodyDamageTextures.FluidDirt => Mud,
        BodyDamageTextures.FluidOil => Oil,
        BodyDamageTextures.FluidOther when _blood.TryGetValue(entity, out var body) => body.Other,
        _ => ParticleSystem.VenousBlood,
    };

    public const string Water = "Water";
    public const string Mud = "Mud";
    public const string Oil = "Oil";

    /// <summary>It has a skin that can be painted and that fluids can run on.</summary>
    public bool IsPaintable(Entity entity) => entity.IsAlive() && entity.Has<RenderMeshComponent>() && entity.Has<TransformComponent>()
        && _mesh.GetMesh(entity.Get<RenderMeshComponent>().MeshId) is { SkinSourceVertices.Length: > 0, SkinSourceIndices.Length: >= 3 };

    /// <summary>Where the body touches others in this frame, the closest first: what runs there goes over to them.</summary>
    public void SetContacts(Entity entity, IEnumerable<BloodFlowPass.Contact> contacts) => _bloodPass.SetContacts(_textures.IndexOf(entity), contacts);

    /// <summary>What ran off a body goes onto the one it touches there, or falls.</summary>
    private void Leave(Entity entity, in BloodFlowPass.Drip drip, byte type, float volume)
    {
        if (!(volume > 0f) || !_blood.TryGetValue(entity, out var body) || body.Mesh == null) return;
        float litres = volume * FilmLitresPerSquareMetre * body.Mesh.TexelArea;
        string fluid = NameOf(entity, type);
        var at = MeshToWorld(entity, drip.MeshPoint);
        if (drip.With != Entity.Null && TryFindSkin(drip.With, at, out var on) && AddFluid(drip.With, on, fluid, litres, arrived: true))
        {
            CrossedLitres += litres;
            return;
        }
        _particles.Drip(at, fluid, litres, entity);
        DrippedOff++;
        DrippedLitres += litres;
    }

    private uint _bloodFrame;

    /// <summary>
    /// Throws <paramref name="units"/> of fluid (of <see cref="BodyDamageTextures.FluidFull"/> a texel) off the skin at a
    /// mesh-space point as drops: the skin there could not hold it. They fall and pool on the ground.
    /// </summary>
    private void Spill(Entity entity, Vector3 meshPoint, byte fluid, float units)
    {
        if (!(units > 0f) || !entity.IsAlive() || !entity.Has<TransformComponent>()) return;
        if (!entity.Has<RenderMeshComponent>()) return;
        var mesh = _mesh.GetMesh(entity.Get<RenderMeshComponent>().MeshId);
        if (mesh == null) return;
        Matrix4x4 world = entity.Get<TransformComponent>().WorldMatrix.ToFloat();
        float scale = MathF.Max(new Vector3(world.M11, world.M12, world.M13).Length(), 1e-4f);
        var record = _bloodPass.MeshFor(mesh, scale);
        if (record == null) return;
        float litres = units / BodyDamageTextures.FluidFull * FilmLitresPerSquareMetre * record.TexelArea;
        if (!(litres > 1e-6f)) return;
        string pooled = NameOf(entity, fluid);
        // A few drops per millilitre, slow, off the skin and down.
        float amount = Math.Clamp(litres * 2000f, 0f, 60f);
        _particles.EmitBlood(MeshToWorld(entity, meshPoint), DownAt(entity), amount, 0.6f, litres, pooled, entity);
        SpilledLitres += litres;
        Spills++;
    }

    private Vector3 DownAt(Entity entity) => -_gravity.UpAt(entity.Get<TransformComponent>().WorldMatrix.GetTranslation());

    private static Vector3D<double> MeshToWorld(Entity entity, Vector3 meshPoint)
    {
        ref readonly var transform = ref entity.Get<TransformComponent>();
        Matrix4x4 rotScale = transform.WorldMatrix.ToFloat() with { M41 = 0, M42 = 0, M43 = 0 };
        return Vector3.Transform(meshPoint, rotScale).ToDouble() + transform.WorldMatrix.GetTranslation();
    }

    private BloodBody? BodyFor(Entity entity)
    {
        if (_blood.TryGetValue(entity, out var body)) return body;
        if (!TryPrepare(entity, out var mesh, out _, out float scale)) return null;
        body = new BloodBody { Mesh = _bloodPass.MeshFor(mesh, scale) };
        _blood[entity] = body;
        return body;
    }

    private void StepBlood(float deltaTime)
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        StepBloodInner(deltaTime);
        LastBloodMs = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        if (LastBloodMs > MaxBloodMs) MaxBloodMs = LastBloodMs;
    }

    private readonly Dictionary<(Entity Body, Entity With, byte Fluid, int X, int Y, int Z), BloodFlowPass.Drip> _runoff = new();
    private readonly List<(Entity Body, BloodFlowPass.Drip Drop)> _transfers = new();
    private readonly List<int> _residentLayersScratch = new();

    private void StepBloodInner(float deltaTime)
    {
        _bloodPass.RunSpeed = RunSpeed;
        _bloodPass.PoolSlope = PoolSlope;
        _bloodPass.TrailDeposit = TrailDeposit;
        _bloodPass.StuckSeconds = StuckSeconds;
        _bloodPass.ParcelLife = ParcelLife;
        _bloodPass.GravityOf = DownAt;
        _bloodPass.Enabled = BloodFlow;
        _textures.CopyResidentLayers(_residentLayersScratch);
        _bloodPass.QueueDryLayers(_residentLayersScratch);

        // Drips the GPU saw run off the skin, a few frames ago, with the blood they still carried.
        // Combine nearby runoff before transforming points or searching a recipient mesh.
        _runoff.Clear();
        _transfers.Clear();
        foreach (var sample in _bloodPass.TakeDrips())
        {
            var owner = _textures.OwnerOf(sample.Layer);
            if (!owner.IsAlive() || !(sample.Volume > 0f)) continue;
            var p = sample.MeshPoint * 16f;
            var key = (owner, sample.With, sample.Fluid, (int)MathF.Floor(p.X), (int)MathF.Floor(p.Y), (int)MathF.Floor(p.Z));
            if (!_runoff.TryGetValue(key, out var prior)) { _runoff.Add(key, sample); continue; }
            float total = prior.Volume + sample.Volume;
            _runoff[key] = prior with { Volume = total, Blood = prior.Blood + sample.Blood,
                MeshPoint = Vector3.Lerp(prior.MeshPoint, sample.MeshPoint, sample.Volume / total) };
        }
        foreach (var (key, sample) in _runoff) _transfers.Add((key.Body, sample));
        _transfers.Sort(static (a, b) => a.Drop.With.Id.CompareTo(b.Drop.With.Id));
        foreach (var (entity, drip) in _transfers)
        {
            Leave(entity, drip, drip.Fluid, drip.Volume - drip.Blood);
            Leave(entity, drip, BodyDamageTextures.FluidBlood, drip.Blood);
        }

        // Fluid painted onto skin that was already full: it runs off as drops from where it was painted.
        foreach (var (layer, fluid, units) in _textures.TakeFluidOverflow())
        {
            Entity entity = _textures.OwnerOf(layer);
            if (!entity.IsAlive() || !_fluidPaintedAt.TryGetValue(entity, out var at)) continue;
            Spill(entity, at, fluid, units);
        }
        if (_fluidPaintedAt.Count > 0 && (_bloodFrame++ & 255) == 0)
            foreach (var gone in _fluidPaintedAt.Keys.Where(e => !e.IsAlive() || !_textures.Has(e)).ToList()) _fluidPaintedAt.Remove(gone);

        if (_blood.Count == 0 || !(deltaTime > 0f)) return;
        float dt = MathF.Min(deltaTime, 0.1f);
        _bloodScratch.Clear();
        _bloodScratch.AddRange(_blood.Keys);
        foreach (var entity in _bloodScratch)
        {
            var body = _blood[entity];
            body.Idle += dt;
            // Gone, or its damage texture was taken (the blood on it went with it), or long dry.
            if (!entity.IsAlive() || body.Mesh == null || body.Idle > ParcelLife + 2f && body.Sources.Count == 0)
            {
                _blood.Remove(entity);
                continue;
            }
            int layer = _textures.IndexOf(entity);
            if (layer == 0)
            {
                // Its damage texture was taken (or cleared): the blood on it went with it, and the blood still to come
                // goes nowhere until a new hit paints it a texture again.
                _blood.Remove(entity);
                continue;
            }
            _bloodPass.SetBody(layer, entity, body.Mesh);
            if (!BloodFlow) continue;

            for (int i = body.Sources.Count - 1; i >= 0; i--)
            {
                var s = body.Sources[i];
                s.Quiet += dt;
                int sent = 0;
                float least = s.Came ? 0.01f : ParcelSize * 0.1f;
                // The wound stopped: what is left goes as one last, smaller parcel.
                if (s.Quiet > 0.5f && s.Pending < ParcelSize && s.Pending > least && _bloodPass.Emit(layer, s.At.Triangle, s.At.B1, s.At.B2, s.Pending, s.Fluid, s.Arrived))
                    s.Pending = 0f;
                while (s.Pending >= ParcelSize && sent < MaxParcelsPerSourcePerFrame && _bloodPass.Emit(layer, s.At.Triangle, s.At.B1, s.At.B2, ParcelSize, s.Fluid, s.Arrived))
                {
                    s.Pending -= ParcelSize;
                    sent++;
                    body.Idle = 0f;
                }
                if (s.Pending <= 0.01f || s.Quiet > 0.5f && s.Pending <= least) body.Sources.RemoveAt(i);
                else body.Sources[i] = s;
            }
        }
    }
}

