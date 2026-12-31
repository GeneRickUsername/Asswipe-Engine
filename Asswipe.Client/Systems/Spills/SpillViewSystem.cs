using Silk.NET.Maths;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Globs;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Prototypes.Spills;

namespace Asswipe.Client.Systems.Spills;

/// <summary>
/// Draws the mess: a soft shape for each patch, as wide as its liquid lies at the fluids' film thickness, as deep as it
/// stands and in their mixed color. The shaders grow the shapes together. Each one spreads, swells and trails on its own
/// spring (<see cref="GlobWobble"/>), and a drop that just landed is a small shape of its own for a moment.
/// </summary>
public sealed class SpillViewSystem : EntitySystem
{
    [Dependency] private PuddleRenderPass _renderPass = default!;
    [Dependency] private SpillSyncSystem _sync = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 905; // after the particles have landed this frame

    private sealed class Shape(float radius, float depth)
    {
        public readonly GlobWobble Wobble = new(radius, depth);
        public float Litres;
        /// <summary>Where its cell was and how fast it moved, to tell when its grid speeds up.</summary>
        public Vector3D<double>? Was;
        public Vector3? Speed;
        public bool Seen;
    }

    private record struct Drop(Vector3D<double> Point, Vector3 Normal, Vector4 Color, float Radius, float Age);

    private readonly Dictionary<(Entity Grid, int Id), Shape> _shapes = new();
    private readonly List<(Entity Grid, int Id)> _gone = new();
    private float _elapsed;
    private bool _movingGrid;
    private int _lastCount;
    private readonly List<Drop> _drops = new();
    private readonly List<GpuPuddle> _all = new();
    private readonly GlobLinker _linker = new();
    /// <summary>The graphics card gets floats, so the places in <see cref="_all"/> are measured from here, close to the camera.</summary>
    private Vector3D<double> _from;
    private readonly GpuPuddle[] _gpu = new GpuPuddle[PuddleRenderPass.MaxPuddlesPerFrame];
    private SpillLookPrototype? _look;

    public SpillLookPrototype Look => _look ??= Proto.TryIndex<SpillLookPrototype>(SpillLookPrototype.DefaultId) ?? new SpillLookPrototype();

    [Event]
    public void OnSpillUnload(ref Asswipe.Shared.Maps.MapUnloadedEvent ev)
    {
        _lastCount = 0;
        _drops.Clear();
        _shapes.Clear();
        _renderPass.Stage(_gpu, 0, 0, Look, _from);
    }

    [Event]
    public void OnDropLanded(ref DropLandedEvent ev)
    {
        if (_drops.Count >= Look.MostDrops) return;
        // Half a ball of its volume.
        float radius = MathF.Cbrt(1.5f * ev.Litres * 0.001f / MathF.PI);
        _drops.Add(new Drop(ev.Point, ev.Normal, (Proto.TryIndex<FluidPrototype>(ev.Fluid) ?? new FluidPrototype()).Color, radius, 0f));
    }

    public override void Update(float deltaTime)
    {
        _elapsed += Math.Max(0f, deltaTime);
        // The pass compensates for eye motion. Reuse heavy stationary batches between visual ticks.
        if (!_movingGrid && _lastCount >= 128 && _elapsed < 1f / 15f &&
            (RenderFrameContext.Eye - _from).LengthSquared < 1.0) return;
        float dt = Math.Clamp(_elapsed, 1e-4f, 0.1f);
        _elapsed = 0f;
        _movingGrid = false;
        _all.Clear();
        _from = RenderFrameContext.Eye;
        foreach (var shape in _shapes.Values) shape.Seen = false;
        foreach (var (grid, look) in _sync.Known())
        {
            var point = look.Cell.ExactCorner + look.At.ToDouble();
            if (grid != Entity.Null && grid.Has<TransformComponent>())
                point = ToWorld(grid.Get<TransformComponent>(), point.ToFloat());
            if (_sync.SupportsPuddles(point) || look.Holds.All(h => Core.Substances.StateOf(h.Fluid) != SubstanceState.Liquid))
                _all.Add(Draw(grid, look, dt));
        }
        _gone.Clear();
        foreach (var (key, shape) in _shapes) if (!shape.Seen) _gone.Add(key);
        foreach (var gone in _gone) _shapes.Remove(gone);

        for (int i = _drops.Count - 1; i >= 0; i--)
        {
            var drop = _drops[i] with { Age = _drops[i].Age + dt };
            float left = 1f - drop.Age / MathF.Max(0.01f, Look.DropTime);
            if (left <= 0f) { _drops.RemoveAt(i); continue; }
            _drops[i] = drop;
            _all.Add(Shaped(drop.Point, drop.Normal, Along(drop.Normal), Vector2.Zero, drop.Radius * left, drop.Radius * left, drop.Color, true));
        }

        if (_all.Count > _gpu.Length) _all.Sort((a, b) => a.Center.LengthSquared().CompareTo(b.Center.LengthSquared()));
        int count = Math.Min(_all.Count, _gpu.Length);
        _lastCount = count;
        _all.CopyTo(0, _gpu, 0, count);
        int films = _linker.Link(_gpu.AsSpan(0, count), Look.PoolDepth);
        _renderPass.Stage(_gpu, films, count, Look, _from);
    }

    private GpuPuddle Draw(Entity grid, in SpillLook look, float dt)
    {
        var (color, litres, film, powder) = Mix(look);
        float volume = litres * 0.001f;
        film = MathF.Max(1e-4f, film);
        float radius = MathF.Min(Look.Widest, MathF.Sqrt(volume / (MathF.PI * film)) * Look.Widen);
        float depth = MathF.Max(film, volume); // a cell is one square metre

        var corner = look.Cell.ExactCorner;
        var point = corner + look.At.ToDouble();
        Vector3 normal = Vector3.Normalize(look.Normal), along = Along(normal);
        var near = PatchPlace.Of(point).Offset; // the noise's place on the surface
        var on = new Vector2(Vector3.Dot(near, along), Vector3.Dot(near, Vector3.Cross(along, normal)));
        bool rides = grid != Entity.Null && grid.Has<TransformComponent>();
        if (rides)
        {
            _movingGrid = true;
            var t = grid.Get<TransformComponent>();
            corner = ToWorld(t, corner.ToFloat());
            point = ToWorld(t, point.ToFloat());
            normal = Vector3.Transform(normal, t.Rotation);
            along = Vector3.Transform(along, t.Rotation);
        }

        var key = (grid, look.Id);
        if (!_shapes.TryGetValue(key, out var shape)) _shapes[key] = shape = new Shape(radius / 3f, depth) { Litres = litres };
        shape.Seen = true;
        if (litres > shape.Litres) shape.Wobble.Splash((litres - shape.Litres) / litres * (1f - powder), Look);
        shape.Litres = litres;
        Vector3 speedingUp = Vector3.Zero;
        if (rides)
        {
            Vector3? speed = shape.Was is { } was ? (corner - was).ToFloat() / dt : null;
            if (speed is { } now && shape.Speed is { } before) speedingUp = (now - before) / dt;
            (shape.Was, shape.Speed) = (corner, speed);
        }
        shape.Wobble.Step(radius, depth, speedingUp, dt, Look);

        Vector3 trail = shape.Wobble.Trail * (1f - powder);
        return Shaped(point + (trail - normal * Vector3.Dot(trail, normal)).ToDouble(), normal, along, on, shape.Wobble.Radius, shape.Wobble.Depth, color, false, powder);
    }

    private GpuPuddle Shaped(Vector3D<double> point, Vector3 normal, Vector3 along, Vector2 on, float radius, float depth, Vector4 color, bool drop, float powder = 0f) => new()
    {
        CenterReach = new Vector4((point - _from).ToFloat(), MathF.Max(1e-3f, GlobField.Reach(radius, Look))),
        Color = color,
        Params = new Vector4(on, float.Lerp(Look.Roughness, Look.PowderRoughness, powder), float.Lerp(Look.Specular, Look.PowderSpecular, powder)),
        NormalDepth = new Vector4(normal, depth),
        Along = new Vector4(along, drop ? 1f : 0f),
    };

    private static Vector3D<double> ToWorld(in TransformComponent t, Vector3 local) =>
        t.Position + Vector3.Transform(local, t.Rotation).ToDouble();

    /// <summary>A direction along a surface, the same for every patch on it.</summary>
    private static Vector3 Along(Vector3 normal) =>
        Vector3.Normalize(Vector3.Cross(normal, MathF.Abs(normal.Z) < 0.9f ? Vector3.UnitZ : -Vector3.UnitX));

    /// <summary>The fluids' colors and film thickness by their share of the volume, and how much of it is powder (0..1).</summary>
    private (Vector4 Color, float Litres, float Film, float Powder) Mix(in SpillLook look)
    {
        Vector4 color = Vector4.Zero;
        float all = 0f, film = 0f, powder = 0f;
        foreach (var (fluid, litres) in look.Holds)
        {
            var kind = Proto.TryIndex<FluidPrototype>(fluid) ?? new FluidPrototype();
            all += litres;
            color += kind.Color * litres;
            film += kind.FilmThickness * litres;
            if (kind.State != SubstanceState.Liquid) powder += litres;
        }
        return all > 0f ? (color / all, all, film / all, powder / all) : default;
    }
}
