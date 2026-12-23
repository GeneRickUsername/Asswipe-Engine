using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Atmosphere;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Components.Wormholes;
using Asswipe.Shared.Data.Atmosphere;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Atmosphere;
using Asswipe.Shared.Systems.Blocks;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Systems.Wormholes;

namespace Asswipe.Shared.Systems.Atmosphere;

/// <summary>
/// Turns the air that flows through holes, doors and mouths into wind. Whoever runs the world writes down which openings blow, and
/// everyone works out the wind from that. It pushes whatever asks <see cref="GravitySystem"/> what moves it.
/// </summary>
public sealed class WindSystem : EntitySystem
{
    [Dependency] private RoomAirSystem _rooms = default!;
    [Dependency] private WormholeAirSystem _mouths = default!;
    [Dependency] private GravitySystem _gravity = default!;

    private static readonly QueryDescription Grids = new QueryDescription().WithAll<AirMapComponent, TransformComponent>();
    private static readonly QueryDescription Blowing = new QueryDescription().WithAll<WindComponent>();

    private readonly Dictionary<Entity, List<WindSource>> _found = new();
    private readonly List<WindSource> _all = [];
    private WindRulesPrototype? _rules;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -142; // after the air has moved

    public WindRulesPrototype Rules => _rules ??= Proto.TryIndex<WindRulesPrototype>(WindRulesPrototype.DefaultId) ?? new WindRulesPrototype();

    public WindField Field { get; private set; } = WindField.Still;

    public override void Update(float deltaTime)
    {
        _found.Clear();
        Core.World.Query(in Grids, (Entity e, ref AirMapComponent air, ref TransformComponent t) => { if (Through(air.Map, t) is { Count: > 0 } blows) _found[e] = blows; });
        foreach (var (machine, blows) in _mouths.Blowing) if (machine.IsAlive() && machine.Has<WormholeMouthComponent>()) _found[machine] = [blows];
        foreach (var (e, blows) in _found) Tell(e, blows);

        _all.Clear();
        Core.World.Query(in Blowing, (Entity e, ref WindComponent wind) =>
        {
            // What a server sent is the server's to end.
            if (!_found.ContainsKey(e) && wind.Openings.Count > 0 && (Core.IsServer || !e.Has<Components.Networking.ReplicatedTag>()))
            {
                wind.Openings = [];
                DirtyReliable<WindComponent>(e);
            }
            _all.AddRange(wind.Openings);
        });
        if (_all.Count > 0 || Field.Any) Field = _all.Count > 0 ? new WindField(_all, Rules.Grip, Rules.Least) : WindField.Still;
        _gravity.Field.Wind = Field;
    }

    /// <summary>The openings of a grid with a wind in them, the strongest first.</summary>
    private List<WindSource> Through(AirMap map, in TransformComponent grid)
    {
        var blows = new List<WindSource>();
        foreach (var opening in map.Openings)
        {
            float speed = (float)(Math.Abs(opening.Flow) / Math.Max(opening.Area, 1e-3));
            if (speed < Rules.Least) continue;
            var from = opening.Flow > 0.0 ? map.Find(opening.A) : map.Find(opening.B);
            float pressure = (float)((from ?? map.Find(opening.A))?.Pressure(_rooms.Settings.StandardPressure) ?? 0.0);
            blows.Add(new WindSource
            {
                At = Vector3.Transform(opening.Middle, grid.Rotation) + grid.Position.ToFloat(),
                Way = Vector3.Transform(opening.Way, grid.Rotation) * (opening.Flow > 0.0 ? 1f : -1f),
                Area = (float)opening.Area, Speed = speed, Density = Air.Of(pressure, _rooms.Settings.Temperature, _rooms.Settings.Breathable).Density,
            });
        }
        return blows.OrderByDescending(b => b.Speed * b.Area).Take(Rules.Most).ToList();
    }

    private void Tell(Entity e, List<WindSource> blows)
    {
        if (!e.Has<WindComponent>()) { AddComponent(e, new WindComponent { Openings = blows }); return; }
        ref var wind = ref e.Get<WindComponent>();
        bool same = wind.Openings.Count == blows.Count;
        for (int i = 0; same && i < blows.Count; i++)
        {
            var (was, now) = (wind.Openings[i], blows[i]);
            same = was.At == now.At && was.Way == now.Way && was.Area == now.Area && MathF.Abs(was.Speed - now.Speed) <= Rules.Tell * MathF.Abs(was.Speed) && MathF.Abs(was.Density - now.Density) <= Rules.Tell * was.Density;
        }
        if (same) return;
        wind.Openings = blows;
        DirtyReliable<WindComponent>(e);
    }
}
