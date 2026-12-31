using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Wormholes;
using Asswipe.Shared.Data.Atmosphere;
using Asswipe.Shared.Data.Wormholes;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Atmosphere;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Wormholes;

/// <summary>Computes pressure-driven airflow drafts between open wormhole mouths.</summary>
public sealed class WormholeAirSystem : EntitySystem
{
    [Dependency] private AirSystem _air = default!;

    private static readonly QueryDescription Mouths = new QueryDescription().WithAll<WormholeMouthComponent>();

    private readonly List<(Entity Machine, Wormhole Hole)> _open = [];
    private readonly Dictionary<Entity, WindSource> _blowing = new();
    private float _waiting;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -143;

    public IReadOnlyDictionary<Entity, WindSource> Blowing => _blowing;

    public override void Update(float deltaTime)
    {
        if ((_waiting += deltaTime) < 0.25f) return;
        _waiting = 0f;
        _open.Clear();
        _blowing.Clear();
        Core.World.Query(in Mouths, (Entity e, ref WormholeMouthComponent mouth) => { if (Core.IsServer || !e.Has<ReplicatedTag>()) _open.Add((e, mouth.Hole())); });
        for (int i = 0; i < _open.Count; i++)
        {
            var (machine, hole) = _open[i];
            int other = _open.FindIndex(o => o.Hole.Near.Center == hole.Far.Center);
            if (other >= 0 && other < i) continue;
            float speed = Flow(hole, out float density);
            if (speed == 0f) continue;
            Blow(machine, hole, speed, density);
            if (other >= 0) Blow(_open[other].Machine, _open[other].Hole, -speed, density);
        }
    }

    private void Blow(Entity machine, in Wormhole hole, float speed, float density) =>
        _blowing[machine] = new WindSource { At = hole.Near.Center, Area = Area(hole), Speed = speed, Density = density };

    private static float Area(in Wormhole hole) => (float)(Math.Tau * hole.Radius * (hole.Radius + Math.Min(hole.Raise, hole.Radius)));

    private float Flow(in Wormhole hole, out float density)
    {
        Air here = _air.AirAt(Over(hole.Near)), there = _air.AirAt(Over(hole.Far));
        density = MathF.Max(here.Density, there.Density);
        float high = MathF.Max(here.Pressure, there.Pressure);
        if (high <= 0.1f || MathF.Abs(here.Pressure - there.Pressure) <= 0.5f) return 0f;
        float ratio = MathF.Abs(here.Pressure - there.Pressure) / high;
        return MathF.Sqrt(ratio) * 35f * MathF.Sign(here.Pressure - there.Pressure);
    }

    private static Vector3D<double> Over(in WormholeEnd end) => end.Center + Vector3.Transform(Vector3.UnitY, end.Facing).ToDouble();
}
