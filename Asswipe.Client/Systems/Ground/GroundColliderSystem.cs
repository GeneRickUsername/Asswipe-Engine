using System.Collections.Concurrent;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Ground;
using Asswipe.Systems.Physics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Space;
using BepuPhysics;
using BepuPhysics.Collidables;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Ground;

/// <summary>
/// Puts solid ground under everything that moves: tiles of about 32 m with a point every metre, around characters and loose bodies.
/// They are the same triangles that rays and the server use. They are made on other threads, ahead of whoever is coming.
/// </summary>
public sealed class GroundColliderSystem : EntitySystem
{
    /// <summary>How far round a character and round a loose body there is ground (m), and how long it stays after they left (s).</summary>
    private const double AroundCharacter = 40, AroundBody = 6;
    private const float Kept = 5f;
    private const int MostPerFrame = 1;

    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private GroundSystem _ground = default!;
    [Dependency] private PhysicsContext _physics = default!;
    [Dependency] private BepuPhysicsSystem _bepu = default!;

    private static readonly QueryDescription Characters = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>();

    private sealed class Tile
    {
        public StaticHandle Handle;
        public bool Solid;
        public float Unused;
    }

    private readonly Dictionary<(Entity Planet, GroundPatch Patch), Tile> _tiles = new();
    private readonly HashSet<StaticHandle> _solidHandles = new();
    private readonly Dictionary<Entity, int> _planetGradeVersions = new();
    private readonly ConcurrentQueue<(Entity Planet, GroundPatch Patch, int GradeVersion, GroundVertex[] Vertices)> _done = new();
    private readonly List<(Entity, GroundPatch)> _old = [];
    private readonly HashSet<(int X, int Y, int Z)> _visitedCells = new();
    private int _frameTick;

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    /// <summary>How many tiles are solid now.</summary>
    public int Solid => _tiles.Values.Count(t => t.Solid);

    /// <summary>Whether a Bepu static handle belongs to a streamed planet ground tile.</summary>
    public bool IsGround(StaticHandle handle) => _solidHandles.Contains(handle);

    public override void Update(float deltaTime)
    {
        _frameTick++;
        for (int i = 0; i < MostPerFrame && _done.TryDequeue(out var done); i++) Add(done.Planet, done.Patch, done.GradeVersion, done.Vertices);
        foreach (var tile in _tiles.Values) tile.Unused += deltaTime;

        // Deduplicate character terrain queries to a 32 m grid so 300 soldiers in 30 squads share tile lookups!
        _visitedCells.Clear();
        Core.World.Query(in Characters, (ref TransformComponent t) =>
        {
            var cell = ((int)Math.Floor(t.Position.X * 0.03125), (int)Math.Floor(t.Position.Y * 0.03125), (int)Math.Floor(t.Position.Z * 0.03125));
            if (_visitedCells.Add(cell)) Under(t.Position, AroundCharacter);
        });

        // Awake bodies check every frame (deduplicated to 4 m cells); sleeping sets only need a heartbeat every 30 frames (Kept = 5 s).
        _visitedCells.Clear();
        bool checkSleeping = (_frameTick % 30) == 0;
        var sets = _physics.Simulation.Bodies.Sets;
        for (int s = 0; s < sets.Length; s++)
        {
            if (s > 0 && !checkSleeping) break;
            ref var set = ref sets[s];
            if (!set.Allocated) continue;
            for (int i = 0; i < set.Count; i++)
            {
                var pos = _physics.Places.Out(set.SolverStates[i].Motion.Pose.Position);
                var cell = ((int)Math.Floor(pos.X * 0.25), (int)Math.Floor(pos.Y * 0.25), (int)Math.Floor(pos.Z * 0.25));
                if (_visitedCells.Add(cell)) Under(pos, AroundBody);
            }
        }

        _old.Clear();
        foreach (var (key, tile) in _tiles) if (tile.Solid && (tile.Unused > Kept || !Core.World.IsAlive(key.Planet))) _old.Add(key);
        foreach (var key in _old)
        {
            var handle = _tiles[key].Handle;
            _solidHandles.Remove(handle);
            _bepu.RemoveStatic(handle);
            _tiles.Remove(key);
        }
    }

    private void Under(in Vector3D<double> at, double around)
    {
        if (!double.IsFinite(at.X + at.Y + at.Z)) return;
        // The only player may be inside a moving frame. Stream the terrain below
        // that frame as well, before a wheel, limb or loose item reaches it.
        var point = at;
        int slot = _spaces.SlotAt(point);
        for (int depth = 0; depth < Asswipe.Shared.Data.Space.SpaceMap.Most; depth++)
        {
            int parent = _ships.Around(slot);
            if (parent < 0) break;
            if (!_ships.Between(slot, parent, out var pose)) return;
            point = pose.Of(point);
            slot = parent;
        }
        if (_ground.Nearest(point, out var frame) is var planet && planet == Entity.Null) return;
        var settings = planet.Get<PlanetComponent>();
        var ground = _ground.Of(settings);
        int gv = ground.GradeVersion;
        if (!_planetGradeVersions.TryGetValue(planet, out int knownGv))
        {
            _planetGradeVersions[planet] = gv;
        }
        else if (knownGv != gv)
        {
            _planetGradeVersions[planet] = gv;
            EvictPlanetTiles(planet);
        }
        var from = frame.In(point);
        double height = from.Length - ground.Radius;
        if (height > ground.Highest + around || height < ground.Lowest - around) return;
        var (side, x, y) = CubeSphere.Place(from / from.Length);
        int tiles = 1 << ground.Levels;
        double reach = around / (ground.Radius * Math.PI / 2) * tiles, tx = (x + 1) * 0.5 * tiles, ty = (y + 1) * 0.5 * tiles;
        for (int i = (int)Math.Floor(tx - reach); i <= (int)Math.Floor(tx + reach); i++)
        for (int k = (int)Math.Floor(ty - reach); k <= (int)Math.Floor(ty + reach); k++)
        {
            var patch = new GroundPatch(side, ground.Levels, i, k);
            // Over the edge of a side lies the next one.
            if (i < 0 || k < 0 || i >= tiles || k >= tiles)
            {
                var (s, px, py) = CubeSphere.Place(CubeSphere.Direction(side, (i + 0.5) * 2 / tiles - 1, (k + 0.5) * 2 / tiles - 1));
                patch = new GroundPatch(s, ground.Levels, Math.Clamp((int)((px + 1) * 0.5 * tiles), 0, tiles - 1), Math.Clamp((int)((py + 1) * 0.5 * tiles), 0, tiles - 1));
            }
            if (_tiles.TryGetValue((planet, patch), out var tile)) { tile.Unused = 0f; continue; }
            _tiles[(planet, patch)] = new Tile();
            float relief = settings.MaxElevationInMeters;
            Make(planet, ground, patch, gv, relief);
        }
    }

    private void EvictPlanetTiles(Entity planet)
    {
        _old.Clear();
        foreach (var (key, tile) in _tiles)
            if (key.Planet == planet) _old.Add(key);
        foreach (var key in _old)
        {
            if (_tiles[key].Solid)
            {
                var handle = _tiles[key].Handle;
                _solidHandles.Remove(handle);
                _bepu.RemoveStatic(handle);
            }
            _tiles.Remove(key);
        }
    }

    // Apart from Under, which would make room for all this every time it looks.
    private void Make(Entity planet, PlanetGround ground, GroundPatch patch, int gradeVersion, float relief) =>
        Task.Run(() => _done.Enqueue((planet, patch, gradeVersion, GroundMesher.Build(ground, patch, relief))));

    private void Add(Entity planet, GroundPatch patch, int gradeVersion, GroundVertex[] vertices)
    {
        if (!_tiles.TryGetValue((planet, patch), out var tile) || !Core.World.IsAlive(planet)) { _tiles.Remove((planet, patch)); return; }
        // Made for the ground as it was before. The tile that waits here now gets its own: were it taken away, another would be made for it,
        // both would become solid, and the first would stay as invisible ground forever.
        if (tile.Solid || _planetGradeVersions.TryGetValue(planet, out int curGv) && curGv != gradeVersion) return;
        const int Triangles = GroundMesher.Points * GroundMesher.Points * 2;
        _physics.BufferPool.Take<Triangle>(Triangles, out var triangles);
        for (int i = 0; i < Triangles; i++)
        {
            Vector3 Corner(int k) => vertices[GroundMesher.Indices[i * 3 + k]].Position;
            // Bepu's solid side is the other way round.
            triangles[i] = new Triangle(Corner(0), Corner(2), Corner(1));
        }
        var shape = _physics.Simulation.Shapes.Add(new Mesh(triangles, Vector3.One, _physics.BufferPool));
        var frame = GroundSystem.FrameOf(planet.Get<TransformComponent>());
        var at = frame.Out(GroundMesher.Middle(_ground.Of(planet.Get<PlanetComponent>()), patch));
        tile.Handle = _physics.Places.AddStatic(at, frame.TurnFloat, shape);
        tile.Solid = true;
        _solidHandles.Add(tile.Handle);
    }
}
