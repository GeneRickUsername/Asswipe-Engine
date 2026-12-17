using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Fluids;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Client.Systems.Particles;

/// <summary>
/// Fluid pooling on the ground. Drops that land (blood from wounds, hits and arteries; see <see cref="ParticleSystem"/>)
/// pour their litres into the puddle under them, or start a new one there. Each puddle is an entity with a
/// <see cref="PuddleComponent"/> and a one-container <see cref="FluidContainersComponent"/>, so its fluids react like
/// any other container's (FluidSystem):
/// <list type="bullet">
/// <item><b>Size</b>: a puddle covers the area its volume makes at the fluids' film thickness
/// (<see cref="FluidPrototype.FilmThickness"/>, mixed by volume), and spreads out to it over <see cref="SpreadTime"/>, so
/// a steady drip makes a puddle that keeps growing.</item>
/// <item><b>Merging</b>: two puddles that touch become one: their containers combine, the centre moves to their
/// volume-weighted middle and the covered area is kept, then it spreads on from there.</item>
/// <item><b>Colour</b>: the fluids' colours mixed by their share of the volume, so a splash of water in a pool of blood
/// barely changes it, and the other way round.</item>
/// <item><b>Evaporation</b>: a puddle holding less than <see cref="TinyLitres"/> dries up within
/// <see cref="TinyDrySeconds"/> unless more lands in it, and a drop smaller than <see cref="MinPuddleLitres"/> that lands
/// on bare ground just soaks in. Many tiny puddles cost the most (merging checks them against their neighbours each frame) and are
/// barely seen; a smaller puddle dries up sooner. Touching puddles are found through a flat grid, not by checking every pair.</item>
/// </list>
/// <see cref="PuddleRenderPass"/> draws them (a 256x256 shape texture scaled to the radius, its edge roughed up by noise).
/// A map loading or unloading clears them. <c>puddles [clear|pour &lt;who&gt; &lt;fluid&gt; [litres]]</c> in the console.
/// Runs at PostPhysics / 905 (after the particles have landed this frame).
/// </summary>
public sealed class PuddleSystem : EntitySystem
{
    [Dependency] private PuddleRenderPass _renderPass = default!;
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private CombatConsoleCommands _combat = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 905;

    /// <summary>Most puddles at once: past it, new fluid joins the nearest puddle, and failing that the smallest goes.</summary>
    public int MaxPuddles { get; set; } = 256;
    /// <summary>A puddle holding less than this (litres) evaporates.</summary>
    public float TinyLitres { get; set; } = 0.00f;
    /// <summary>Seconds a puddle takes to dry up from <see cref="TinyLitres"/>; a smaller one dries in proportionally less.</summary>
    public float TinyDrySeconds { get; set; } = 10f;
    /// <summary>A drop carrying less than this (litres) that lands outside every puddle soaks in instead of starting one.</summary>
    public float MinPuddleLitres { get; set; } = 0.0001f;
    /// <summary>Seconds for a puddle to spread most of the way (63%) out to the size its volume covers.</summary>
    public float SpreadTime { get; set; } = 1.5f;
    /// <summary>Film thickness (m) of a fluid with no prototype.</summary>
    public float DefaultFilm { get; set; } = 0.003f;
    /// <summary>A drop joins a puddle when it lands within the puddle's radius plus this (m).</summary>
    public float JoinMargin { get; set; } = 0.02f;
    /// <summary>Two puddles at heights further apart than this (m) never merge (a step, a table).</summary>
    public float MergeHeight { get; set; } = 0.15f;
    /// <summary>How high above the ground a puddle sits (m), so it never fights the floor in the depth test.</summary>
    public float Lift { get; set; } = 0.003f;
    public float Roughness { get; set; } = 0.05f;
    public float Specular { get; set; } = 0.5f;

    private readonly List<Entity> _puddles = new();
    private readonly List<Entity> _scratch = new();
    private GpuPuddle[] _gpu = new GpuPuddle[PuddleRenderPass.MaxPuddlesPerFrame];
    /// <summary>Edge of a cell of the grid that finds touching puddles (m).</summary>
    private const float CellSize = 0.5f;
    private readonly Dictionary<long, List<int>> _grid = new();
    private readonly Stack<List<int>> _cellPool = new();
    private readonly List<int> _candidates = new();
    private readonly Random _rng = new(4242);

    /// <summary>Live puddles (tests, console).</summary>
    public IReadOnlyList<Entity> Puddles => _puddles;
    /// <summary>Puddles merged into another so far (tests).</summary>
    public int Merges { get; private set; }
    /// <summary>Litres poured into puddles so far (tests).</summary>
    public float LitresPooled { get; private set; }
    /// <summary>Puddles that dried up so far (tests).</summary>
    public int Evaporated { get; private set; }

    public override void RegisterSystem()
    {
        _console.Commands.Register("puddles", "puddles [clear|pour <who> <fluid> [litres]]",
            "Puddles on the ground: how many and what they hold, clear them, or pour a fluid at a character's feet.", Command);
    }

    // =========================================================================================================
    // Pouring
    // =========================================================================================================

    /// <summary>
    /// Pours <paramref name="litres"/> of <paramref name="fluid"/> onto the ground at <paramref name="point"/> (its Y is
    /// the ground's height): into the puddle it lands in, or a new puddle there. Returns that puddle.
    /// </summary>
    public Entity Deposit(Vector3 point, string fluid, float litres)
    {
        if (!(litres > 0f) || string.IsNullOrEmpty(fluid)) return Entity.Null;
        LitresPooled += litres;
        Vector3 ground = point with { Y = point.Y + Lift };

        Entity into = Entity.Null;
        float best = float.MaxValue;
        foreach (var e in _puddles)
        {
            ref readonly var p = ref e.Get<PuddleComponent>();
            if (MathF.Abs(p.Center.Y - ground.Y) > MergeHeight) continue;
            float d = Flat(p.Center - ground).Length();
            float reach = MathF.Max(p.Radius, 0.01f) + JoinMargin;
            if (d <= reach && d - reach < best) { best = d - reach; into = e; }
        }
        if (into == Entity.Null && _puddles.Count >= MaxPuddles)
        {
            // Full: the nearest puddle takes it, unless it is far off; then the smallest makes room.
            float nearest = float.MaxValue;
            foreach (var e in _puddles)
            {
                float d = Flat(e.Get<PuddleComponent>().Center - ground).Length();
                if (d < nearest) { nearest = d; into = e; }
            }
            if (nearest > 1f) { RemoveSmallest(); into = Entity.Null; }
        }

        if (into == Entity.Null)
            return litres < MinPuddleLitres ? Entity.Null : Spawn(ground, fluid, litres); // a speck soaks in

        var box = Container(into)!;
        float before = box.Volume;
        box.Add(fluid, litres);
        ref var puddle = ref into.Get<PuddleComponent>();
        // The centre leans toward where the fluid lands, by its share of the volume.
        float w = litres / MathF.Max(1e-6f, before + litres);
        puddle.Center = Vector3.Lerp(puddle.Center, ground, w);
        Refresh(into);
        return into;
    }

    private Entity Spawn(Vector3 at, string fluid, float litres)
    {
        var e = SpawnEntity();
        var box = new FluidContainer { Id = PuddleComponent.Container, Capacity = float.MaxValue };
        box.Definition.Id = PuddleComponent.Container;
        box.Definition.Capacity = float.MaxValue;
        box.Add(fluid, litres);
        var fluids = new FluidContainersComponent { Live = new List<FluidContainer> { box } };
        AddComponent(e, fluids);
        AddComponent(e, new PuddleComponent
        {
            Center = at,
            Seed = new Vector2(_rng.NextSingle(), _rng.NextSingle()),
            Radius = 0f,
        });
        _puddles.Add(e);
        Refresh(e);
        // A fresh puddle starts at a third of its size and spreads from there.
        ref var p = ref e.Get<PuddleComponent>();
        p.Radius = p.TargetRadius / 3f;
        return e;
    }

    /// <summary>The fluid container a puddle holds.</summary>
    public static FluidContainer? Container(Entity puddle) =>
        SkeletonHierarchy.IsAlive(puddle) && puddle.Has<FluidContainersComponent>() ? puddle.Get<FluidContainersComponent>().Get(PuddleComponent.Container) : null;

    // =========================================================================================================
    // Update: spread, merge, draw
    // =========================================================================================================

    public override void Update(float deltaTime)
    {
        _puddles.RemoveAll(e => !SkeletonHierarchy.IsAlive(e) || !e.Has<PuddleComponent>());
        float dt = Math.Clamp(deltaTime, 0f, 0.1f);

        Evaporate(dt);
        foreach (var e in _puddles)
        {
            Refresh(e); // the fluids may have reacted since
            ref var p = ref e.Get<PuddleComponent>();
            p.Age += dt;
            // Spreads out to what its volume covers, and draws in as it dries.
            p.Radius += (p.TargetRadius - p.Radius) * (1f - MathF.Exp(-dt / MathF.Max(0.05f, SpreadTime)));
        }
        MergeTouching();
        Upload();
    }

    /// <summary>Tiny puddles dry up: they lose <see cref="TinyLitres"/> per <see cref="TinyDrySeconds"/>, and go when empty.</summary>
    private void Evaporate(float dt)
    {
        if (!(TinyLitres > 0f) || !(dt > 0f)) return;
        float loss = TinyLitres / MathF.Max(0.05f, TinyDrySeconds) * dt;
        for (int i = _puddles.Count - 1; i >= 0; i--)
        {
            var box = Container(_puddles[i]);
            float volume = box?.Volume ?? 0f;
            if (volume >= TinyLitres) continue;
            if (box != null && volume > loss)
            {
                box.RemoveShare(loss / volume);
                continue;
            }
            DespawnEntity(_puddles[i]);
            _puddles.RemoveAt(i);
            Evaporated++;
        }
    }

    /// <summary>
    /// Joins every pair of puddles that touch, until none do. Puddles are binned into a flat grid by the cells their
    /// circle covers, so each one is only tested against its neighbours (not every other puddle).
    /// </summary>
    private void MergeTouching()
    {
        if (_puddles.Count < 2) return;
        var gone = new bool[_puddles.Count];
        bool merged = true;
        int guard = 0;
        while (merged && guard++ < 8)
        {
            merged = false;
            BuildGrid(gone);
            for (int i = 0; i < _puddles.Count; i++)
            {
                if (gone[i]) continue;
                CollectNear(i, gone);
                foreach (int j in _candidates)
                {
                    if (gone[j] || gone[i]) continue;
                    ref var a = ref _puddles[i].Get<PuddleComponent>();
                    ref var b = ref _puddles[j].Get<PuddleComponent>();
                    if (MathF.Abs(a.Center.Y - b.Center.Y) > MergeHeight) continue;
                    if (Flat(a.Center - b.Center).Length() >= a.Radius + b.Radius) continue;
                    // The lower index keeps the merged puddle, as before.
                    int keep = Math.Min(i, j), drop = Math.Max(i, j);
                    Merge(_puddles[keep], _puddles[drop]);
                    gone[drop] = true;
                    merged = true;
                }
            }
            if (!merged) break;
            for (int i = _puddles.Count - 1; i >= 0; i--)
                if (gone[i]) { _puddles.RemoveAt(i); }
            gone = new bool[_puddles.Count];
        }
        // Puddles flagged in a last pass that still had merges pending were removed above; nothing is left flagged.
    }

    private static long Key(int cx, int cz) => ((long)cx << 32) ^ (uint)cz;

    private void BuildGrid(bool[] gone)
    {
        foreach (var list in _grid.Values) { list.Clear(); _cellPool.Push(list); }
        _grid.Clear();
        for (int i = 0; i < _puddles.Count; i++)
        {
            if (gone[i]) continue;
            ref readonly var p = ref _puddles[i].Get<PuddleComponent>();
            Cells(p, out int x0, out int x1, out int z0, out int z1);
            for (int x = x0; x <= x1; x++)
                for (int z = z0; z <= z1; z++)
                {
                    long k = Key(x, z);
                    if (!_grid.TryGetValue(k, out var list))
                        _grid[k] = list = _cellPool.Count > 0 ? _cellPool.Pop() : new List<int>();
                    list.Add(i);
                }
        }
    }

    private static void Cells(in PuddleComponent p, out int x0, out int x1, out int z0, out int z1)
    {
        float r = MathF.Max(p.Radius, 0.01f);
        x0 = (int)MathF.Floor((p.Center.X - r) / CellSize);
        x1 = (int)MathF.Floor((p.Center.X + r) / CellSize);
        z0 = (int)MathF.Floor((p.Center.Z - r) / CellSize);
        z1 = (int)MathF.Floor((p.Center.Z + r) / CellSize);
    }

    /// <summary>Fills <see cref="_candidates"/> with the other puddles that share a cell with puddle <paramref name="i"/>.</summary>
    private void CollectNear(int i, bool[] gone)
    {
        _candidates.Clear();
        ref readonly var p = ref _puddles[i].Get<PuddleComponent>();
        Cells(p, out int x0, out int x1, out int z0, out int z1);
        for (int x = x0; x <= x1; x++)
            for (int z = z0; z <= z1; z++)
                if (_grid.TryGetValue(Key(x, z), out var list))
                    foreach (int j in list)
                        if (j != i && !gone[j] && !_candidates.Contains(j)) _candidates.Add(j);
    }

    /// <summary>Pours <paramref name="from"/> into <paramref name="into"/> and removes it.</summary>
    private void Merge(Entity into, Entity from)
    {
        var a = Container(into)!;
        var b = Container(from)!;
        float va = a.Volume, vb = b.Volume;
        foreach (var (id, litres) in b.Contents) a.Add(id, litres);
        ref var pa = ref into.Get<PuddleComponent>();
        var pb = from.Get<PuddleComponent>();
        float w = vb / MathF.Max(1e-6f, va + vb);
        pa.Center = Vector3.Lerp(pa.Center, pb.Center, w);
        // The bigger one's outline wins; the area both covered is kept, and it spreads on from there.
        if (vb > va) pa.Seed = pb.Seed;
        pa.Radius = MathF.Sqrt(pa.Radius * pa.Radius + pb.Radius * pb.Radius);
        pa.Age = MathF.Max(pa.Age, pb.Age);
        Refresh(into);
        DespawnEntity(from);
        Merges++;
    }

    /// <summary>Recomputes a puddle's target radius and colour from what it holds.</summary>
    private void Refresh(Entity e)
    {
        var box = Container(e);
        if (box == null) return;
        ref var p = ref e.Get<PuddleComponent>();
        float volume = box.Volume;
        if (volume <= 0f) { p.TargetRadius = 0f; p.Color = Vector4.Zero; return; }
        Vector4 color = Vector4.Zero;
        float film = 0f;
        foreach (var (id, litres) in box.Contents)
        {
            float share = litres / volume;
            var proto = Proto.TryIndex<FluidPrototype>(id);
            color += (proto?.Color ?? Vector4.One) * share;
            film += (proto?.FilmThickness ?? DefaultFilm) * share;
        }
        p.Color = color;
        // Area = volume / thickness (litres to cubic metres).
        p.TargetRadius = MathF.Sqrt(volume * 0.001f / (MathF.PI * MathF.Max(1e-4f, film)));
    }

    private void Upload()
    {
        int n = Math.Min(_puddles.Count, _gpu.Length);
        for (int i = 0; i < n; i++)
        {
            ref readonly var p = ref _puddles[i].Get<PuddleComponent>();
            _gpu[i] = new GpuPuddle
            {
                CenterRadius = new Vector4(p.Center, p.Radius),
                Color = p.Color,
                Params = new Vector4(p.Seed, Roughness, Specular),
            };
        }
        _renderPass.Stage(_gpu, n);
    }

    private void RemoveSmallest()
    {
        int smallest = -1;
        float least = float.MaxValue;
        for (int i = 0; i < _puddles.Count; i++)
        {
            float v = Container(_puddles[i])?.Volume ?? 0f;
            if (v < least) { least = v; smallest = i; }
        }
        if (smallest < 0) return;
        DespawnEntity(_puddles[smallest]);
        _puddles.RemoveAt(smallest);
    }

    /// <summary>Removes every puddle.</summary>
    public void Clear()
    {
        foreach (var e in _puddles) DespawnEntity(e);
        _puddles.Clear();
        _renderPass.Stage(_gpu, 0);
    }

    /// <summary>Puddles belong to the map they were made on.</summary>
    [Event]
    public void OnMapUnloaded(ref MapUnloadedEvent ev) => Clear();

    [Event]
    public void OnMapLoaded(ref MapLoadedEvent ev) => Clear();

    private static Vector3 Flat(Vector3 v) => v with { Y = 0f };

    // =========================================================================================================
    // Console
    // =========================================================================================================

    private void Command(ConsoleContext ctx)
    {
        string verb = ctx.Args.Length > 0 ? ctx.Args[0].ToLowerInvariant() : "status";
        switch (verb)
        {
            case "clear":
                Clear();
                ctx.Success("Puddles cleared.");
                return;
            case "pour":
            {
                if (ctx.Args.Length < 3) { ctx.Error("puddles pour <who> <fluid> [litres]"); return; }
                if (!_combat.TryGetTarget(ctx, 1, out var who)) return;
                string fluid = ctx.Args[2];
                if (Proto.TryIndex<FluidPrototype>(fluid) == null) { ctx.Error($"No fluid '{fluid}'."); return; }
                float litres = CombatConsoleCommands.ParseFloat(ctx, 3, 0.25f);
                Vector3 at = who.Get<TransformComponent>().WorldMatrix.GetTranslation().ToFloat();
                // Just in front of the feet, on whatever ground is under there.
                Vector3 drop = at + new Vector3(0f, 1f, 0f);
                if (Core.WorldQuery is { } q && q.RaycastWorld(drop, -Vector3.UnitY, 5f, out var hit)) drop.Y -= hit.Distance;
                else drop.Y = at.Y;
                var p = Deposit(drop, fluid, litres);
                ctx.Success($"Poured {litres:0.###} L of {fluid}: puddle #{p.Id}, {Describe(p)}");
                return;
            }
        }
        ctx.Print($"{_puddles.Count} puddles, {LitresPooled:0.###} L pooled, {Merges} merges.");
        foreach (var e in _puddles.OrderByDescending(e => Container(e)?.Volume ?? 0f).Take(8))
            ctx.Print($"  #{e.Id} {Describe(e)}");
    }

    private static string Describe(Entity e)
    {
        var p = e.Get<PuddleComponent>();
        var box = Container(e);
        string contents = box == null ? "" : string.Join(", ", box.Contents.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} {kv.Value:0.###}"));
        return $"r {p.Radius:0.00}/{p.TargetRadius:0.00} m, {box?.Volume ?? 0f:0.###} L: {contents}";
    }
}
