using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Furniture;
using Asswipe.Shared.Data.Cars;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Systems.Furniture;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Systems.Space;

namespace Asswipe.Shared.Systems.Cars;

/// <summary>
/// Chairs and machines that came off a car fall over the ground until they lie still. They move as a car without wheels does
/// (<see cref="CarBody"/>). Only whoever decides runs this. Runs right after <see cref="ShipSystem"/>.
/// </summary>
public sealed class TumbleSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private GravitySystem _gravity = default!;
    [Dependency] private CarFixtureSystem _fixtures = default!;
    [Dependency] private CarTankSystem _tanks = default!;
    [Dependency] private ChairSystem _chairs = default!;
    [Dependency] private DragSystem _drags = default!;

    private static readonly QueryDescription Tumbling = new QueryDescription().WithAll<TumblingComponent, BoltedComponent, TransformComponent>();
    private readonly List<Entity> _scratch = [];

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -194;

    public override void Update(float deltaTime)
    {
        if (deltaTime <= 0f) return;
        _scratch.Clear();
        Core.World.Query(in Tumbling, (Entity e) => { if (_ships.Decides(e)) _scratch.Add(e); });
        foreach (var e in _scratch) Tumble(e, deltaTime);
    }

    private void Tumble(Entity e, float dt)
    {
        var rules = _tanks.Rules;
        ref var tumbles = ref e.Get<TumblingComponent>();
        ref var t = ref e.Get<TransformComponent>();
        int past = tumbles.From;
        var (at, middle) = (t.Position, _spaces.Map.Middle(_spaces.SlotAt(t.Position)));
        float mass = e.Get<BoltedComponent>().Mass + (e.Has<ChairComponent>() && _chairs.Sitter(e) != Entity.Null ? rules.SitterWeighs : 0f);
        var (center, size) = CarFixtureSystem.BoxOf(e);
        var lump = CarLayout.Lump(mass, center, size, _fixtures.PointsOf(e, under: true));
        var body = new CarBody(lump, rules);
        bool dragged = _drags.Pull(e, lump, ref tumbles, dt);
        var now = new ShipMotion(at - middle, t.Rotation.ToDouble(), tumbles.Velocity.ToDouble(), tumbles.Turning, default);
        var next = body.Step(now, Vector3.Zero, _gravity.At(at) * TurningFrame.Gravity, 0f, 0f, 0f, dt, (Vector3 from, Vector3 way, float most, out float far, out Vector3 normal) =>
        {
            bool hits = Core.WorldQuery is ShipWorldQuery world && world.RaycastFor(past, at + from.ToDouble(), way, most, out var hit) ? (_hit = hit).Distance >= 0f : false;
            (far, normal) = hits ? (_hit.Distance, _hit.Normal) : (0f, Vector3.Zero);
            return hits;
        });
        t.Position = middle + next.Position;
        t.Rotation = Quaternion.Normalize(next.Rotation.ToFloat());
        t.WorldMatrix = t.LocalMatrix;
        (tumbles.Velocity, tumbles.Turning) = (next.Velocity.ToFloat(), next.Turning);
        tumbles.Time = dragged ? 0f : tumbles.Time + dt;
        // Where nothing pulls it down it needs no floor to rest on.
        bool still = !dragged && (body.Touches || _gravity.At(at).Length() < _gravity.Rules.Weightless) && next.Velocity.Length < rules.RestSpeed && next.Turning.Length() < rules.RestSpeed;
        tumbles.Still = still ? tumbles.Still + dt : 0f;
        if (tumbles.Still < rules.RestAfter && tumbles.Time < rules.TumbleTime)
        {
            Dirty<TransformComponent>(e);
            return;
        }
        DirtyReliable<TransformComponent>(e);
        RemoveComponent<TumblingComponent>(e);
    }

    private WorldHit _hit;
}
