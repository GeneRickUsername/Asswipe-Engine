using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Furniture;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Cars;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Furniture;
using Asswipe.Shared.Systems.Space;

namespace Asswipe.Shared.Systems.Cars;

/// <summary>
/// A ship that crashes stops, and what is bolted to it wants to go on: that pulls at its bolts, and what comes off flies through the
/// ship. Only whoever decides runs this. Runs after <see cref="ShipSystem"/>. Cars have <see cref="CarFixtureSystem"/>.
/// </summary>
public sealed class ShipJoltSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private CarFixtureSystem _fixtures = default!;
    [Dependency] private CarTankSystem _tanks = default!;
    [Dependency] private ChairSystem _chairs = default!;

    private static readonly QueryDescription Things = new QueryDescription().WithAll<TransformComponent>().WithAny<ChairComponent, MachineComponent>().WithNone<ParentComponent, TumblingComponent>();

    private readonly Dictionary<int, (int Around, ShipMotion Motion)> _before = new();
    private readonly List<Entity> _things = [];

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -194;

    public override void Update(float deltaTime)
    {
        foreach (int slot in _before.Keys) if (_ships.MotionOf(slot) == null) _before.Remove(slot);
        foreach (int slot in _ships.Slots)
        {
            if (_ships.MotionOf(slot) is not { } now) continue;
            int around = _ships.Around(slot);
            bool known = _before.TryGetValue(slot, out var last) && last.Around == around;
            _before[slot] = (around, now);
            var ship = _spaces.EntityOf(slot);
            if (known && Stopped(now) && ship != Entity.Null && !ship.Has<CarComponent>() && !(ship.Has<RailsComponent>() && !ship.Get<RailsComponent>().Left) && _ships.Decides(ship)) Jolt(slot, last.Motion, now);
        }
    }

    /// <summary>Whether <see cref="ShipSystem"/> has just let something solid stop it: then nothing else moves it.</summary>
    private static bool Stopped(in ShipMotion now) => now.Held != Vector3.Zero || now is { Push: { X: 0f, Y: 0f, Z: 0f }, Turning: { X: 0f, Y: 0f, Z: 0f }, Fall: { X: 0f, Y: 0f, Z: 0f } };

    private void Jolt(int slot, ShipMotion before, ShipMotion now)
    {
        var rules = _tanks.Rules;
        // A turn that is stopped counts most far out, and those that hardly move are passed over one by one.
        if ((before.Velocity - now.Velocity).Length < rules.ShipJolt && (before.Turning - now.Turning).Length() < 1e-3f) return;
        _things.Clear();
        Core.World.Query(in Things, (Entity e) => { if (_spaces.SlotOf(e) == slot) _things.Add(e); });
        foreach (var thing in _things)
        {
            var at = thing.Get<TransformComponent>().Position - _spaces.Map.Middle(slot);
            double lost = ShipCrash.SpeedLost(before, now, at, out var into);
            if (lost < rules.ShipJolt) continue;
            if (!thing.Has<BoltedComponent>()) AddComponent(thing, new BoltedComponent());
            Vector3 flies = Vector3.Transform(into.ToFloat() * (float)lost, Quaternion.Conjugate(now.Rotation.ToFloat()));
            var bolts = thing.Get<BoltedComponent>();
            if (bolts.Loose)
            {
                AddComponent(thing, new TumblingComponent { From = TumblingComponent.Nowhere, Velocity = flies });
                continue;
            }
            float weighs = bolts.Mass + (thing.Has<ChairComponent>() && _chairs.Sitter(thing) != Entity.Null ? rules.SitterWeighs : 0f);
            new BoltStrain().Step(weighs * (float)lost, 0f, rules.BoltGives, bolts.Holds, bolts.Breaks, out float harm);
            if (harm <= 0f) continue;
            if (_fixtures.Harm(thing, flies, harm)) AddComponent(thing, new TumblingComponent { From = TumblingComponent.Nowhere, Velocity = flies });
        }
    }
}
