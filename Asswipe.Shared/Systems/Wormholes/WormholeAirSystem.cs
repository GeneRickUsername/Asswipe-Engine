using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Wormholes;
using Asswipe.Shared.Data.Atmosphere;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Wormholes;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Blocks;
using Asswipe.Shared.Systems.Atmosphere;
using Asswipe.Shared.Systems.Blocks;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Wormholes;

/// <summary>
/// Lets air through open mouths. A mouth is an opening like any other: gas goes from the side that has more of it to the other. A
/// room fills or empties, and outdoors never changes. Runs where the rooms are.
/// </summary>
public sealed class WormholeAirSystem : EntitySystem
{
    [Dependency] private RoomAirSystem _rooms = default!;
    [Dependency] private AirSystem _air = default!;

    private static readonly QueryDescription Mouths = new QueryDescription().WithAll<WormholeMouthComponent>();

    private readonly List<(Entity Machine, Wormhole Hole)> _open = [];
    private readonly Dictionary<Entity, WindSource> _blowing = new();
    private float _waiting;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -143; // after the rooms

    /// <summary>What each mouth does to the air on its side.</summary>
    public IReadOnlyDictionary<Entity, WindSource> Blowing => _blowing;

    public override void Update(float deltaTime)
    {
        float step = MathF.Max(_rooms.Settings.StepSeconds, 0.01f);
        if ((_waiting += deltaTime) < step) return;
        float seconds = _waiting;
        _waiting = 0f;
        _open.Clear();
        _blowing.Clear();
        Core.World.Query(in Mouths, (Entity e, ref WormholeMouthComponent mouth) => { if (Core.IsServer || !e.Has<ReplicatedTag>()) _open.Add((e, mouth.Hole())); });
        for (int i = 0; i < _open.Count; i++)
        {
            var (machine, hole) = _open[i];
            int other = _open.FindIndex(o => o.Hole.Near.Center == hole.Far.Center);
            if (other >= 0 && other < i) continue; // done from the other side
            float speed = Flow(hole, seconds, out float density);
            if (speed == 0f) continue;
            Blow(machine, hole, speed, density);
            if (other >= 0) Blow(_open[other].Machine, _open[other].Hole, -speed, density);
        }
    }

    private void Blow(Entity machine, in Wormhole hole, float speed, float density) =>
        _blowing[machine] = new WindSource { At = hole.Near.Center.ToFloat(), Area = Area(hole), Speed = speed, Density = density };

    /// <summary>The part of the ball that stands over the floor.</summary>
    private static float Area(in Wormhole hole) => (float)(Math.Tau * hole.Radius * (hole.Radius + Math.Min(hole.Raise, hole.Radius)));

    /// <summary>Moves the air of some seconds, and gives back how fast it goes in at the near mouth (m/s). Below 0 it comes out there.</summary>
    private float Flow(in Wormhole hole, float seconds, out float density)
    {
        var settings = _rooms.Settings;
        Vector3D<double> near = Over(hole.Near), far = Over(hole.Far);
        Air here = _air.AirAt(near), there = _air.AirAt(far);
        density = MathF.Max(here.Density, there.Density);
        AirZone? a = _rooms.ZoneAt(near.ToFloat()), b = _rooms.ZoneAt(far.ToFloat());
        if (a != null || b != null)
        {
            var (inside, other, outdoors) = a != null ? (a, b, there) : (b!, null, here);
            var outside = outdoors.IsVacuum ? new GasMix(Core.Substances) : GasMix.Filling(Core.Substances, 1.0, outdoors.Gases ?? settings.Breathable, outdoors.Pressure, settings.StandardPressure, outdoors.Temperature);
            AirFlow.Exchange(inside.Gas, inside.Room, other?.Gas, other?.Room ?? 0.0, outside, Area(hole), seconds, settings.MaxStepShare, settings);
        }
        return WindThrough(here.Pressure, there.Pressure, settings);
    }

    /// <summary>How fast air goes from one pressure to another (m/s).</summary>
    public static float WindThrough(float here, float there, RoomAirPrototype settings)
    {
        float high = MathF.Max(here, there);
        if (high <= 0f || MathF.Abs(here - there) <= settings.Equal * settings.StandardPressure) return 0f;
        return (float)AirFlow.Rate(MathF.Min(here, there) / high, settings) * MathF.Sign(here - there);
    }

    private static Vector3D<double> Over(in WormholeEnd end) => end.Center + Vector3.Transform(Vector3.UnitY, end.Facing).ToDouble();
}
