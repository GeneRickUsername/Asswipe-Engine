using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Items;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Systems.Weapons;
using Asswipe.Shared.Weapons;

namespace Asswipe.Client.Systems.Weapons.Handling;

/// <summary>Lets a gun that is up to the eyes be pulled about by the part that the mouse has hold of (<see cref="WeaponTug"/>). FirearmViewSystem shows it.</summary>
public sealed class WeaponTugSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -59; // after FirearmSystem has moved the parts

    private static readonly QueryDescription Guns = new QueryDescription().WithAll<HeldFirearmComponent, FirearmComponent>();
    private static readonly QueryDescription Tugged = new QueryDescription().WithAll<WeaponTugComponent>();
    private readonly List<Entity> _scratch = new();

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Guns, (Entity e) => { if (CloseLookView.Active(e) && !e.Has<WeaponTugComponent>()) _scratch.Add(e); });
        foreach (var e in _scratch)
            if (FirearmSystem.DefinitionFor(e, Proto)?.Mechanism is { } m && e.Get<FirearmComponent>().Mechanism is { } state)
                AddComponent(e, new WeaponTugComponent { Momentum = WeaponTug.Momentum(m, state) });

        _scratch.Clear();
        Core.World.Query(in Tugged, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
            if (!Tug(e, Math.Clamp(deltaTime, 0f, 0.1f))) RemoveComponent<WeaponTugComponent>(e);
    }

    private bool Tug(Entity e, float dt)
    {
        if (!e.Has<HeldFirearmComponent>() || !e.Has<FirearmComponent>() || FirearmSystem.DefinitionFor(e, Proto) is not { Mechanism: { } m } def ||
            e.Get<FirearmComponent>() is not { Mechanism: { } state } f) return false;
        ref var tug = ref e.Get<WeaponTugComponent>();
        Vector3 force = Vector3.Zero, lever = Vector3.Zero, momentum = WeaponTug.Momentum(m, state);
        var grip = def.FindSocket(WeaponSocketKind.Grip)?.Position ?? Vector3.Zero;
        if (NaturalWeaponsComponent.WieldsLeft(e)) grip = WeaponPlacementSystem.FlipX(grip);
        bool held = e.Has<HeldPartComponent>();
        if (held)
        {
            var part = e.Get<HeldPartComponent>();
            force = part.Way * WeaponTug.Force(m, f, part);
            lever = part.Where - grip;
        }
        // While a hand moves a part, the hand takes up its momentum. A shot has its own recoil.
        var jolt = held || state.SinceShot >= 0f ? Vector3.Zero : tug.Momentum - momentum;
        tug.Momentum = momentum;
        // The parts slide in line with the barrel.
        if (!held) lever = new Vector3(0f, (def.FindSocket(WeaponSocketKind.Muzzle)?.Position ?? grip).Y - grip.Y, 0f);
        bool moves = WeaponTug.Run(ref tug, m.Hold, force, lever, jolt, dt);
        return moves || CloseLookView.Active(e);
    }
}
