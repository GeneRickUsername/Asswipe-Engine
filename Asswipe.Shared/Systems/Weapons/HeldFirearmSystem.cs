using Arch.Core.Extensions;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Weapons;

namespace Asswipe.Shared.Systems.Weapons;

/// <summary>
/// Gives a player the working state of the gun in their hand: a gun whose definition has a <see cref="WeaponMechanism"/> puts its
/// <see cref="FirearmComponent"/> on the character, and takes it back to the item when it leaves the hand. Other guns, and
/// guns in the hands of others than players, keep to CombatActionSystem's plain shots.
/// Main / -67: before FirearmSystem (-66).
/// </summary>
public sealed class HeldFirearmSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -67;

    private static readonly QueryDescription Holders = new QueryDescription().WithAll<NaturalWeaponsComponent, CombatMovementComponent>();
    private readonly List<Entity> _scratch = new();

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Holders, (Entity e, ref CombatMovementComponent move) =>
        {
            if (move.PlayerControlled || e.Has<HeldFirearmComponent>()) _scratch.Add(e);
        });
        foreach (var e in _scratch)
        {
            if (!SkeletonHierarchy.IsAlive(e) || !Core.IsServer && e.Has<NetworkIdComponent>() && !e.Has<PredictedLocallyComponent>()) continue;
            Follow(e);
        }
    }

    private void Follow(Entity e)
    {
        var item = new WeaponView(e).Held;
        var weapon = SkeletonHierarchy.IsAlive(item) ? Proto.TryIndex<CombatWeaponPrototype>(item.Get<WeaponItemComponent>().Weapon) : null;
        var def = weapon?.Kind == WeaponKind.Firearm ? Proto.TryIndex<WeaponDefinitionPrototype>(weapon.ID) : null;
        if (def?.Mechanism == null || !e.Get<CombatMovementComponent>().PlayerControlled) item = Entity.Null;

        if (e.Has<HeldFirearmComponent>())
        {
            var held = e.Get<HeldFirearmComponent>().Item;
            Keep(e, held);
            if (held == item) return;
            if (SkeletonHierarchy.IsAlive(held) && held.Has<StoredFirearmComponent>() &&
                Proto.TryIndex<WeaponDefinitionPrototype>(held.Get<WeaponItemComponent>().Weapon)?.Mechanism is { } mechanism)
                MechanismHandling.Cancel(ref held.Get<StoredFirearmComponent>().State, mechanism);
            RemoveComponent<HeldFirearmComponent>(e);
            if (e.Has<FirearmComponent>()) RemoveComponent<FirearmComponent>(e);
        }
        if (item == Entity.Null || e.Has<FirearmComponent>()) return;

        FirearmComponent state;
        if (item.Has<StoredFirearmComponent>()) state = item.Get<StoredFirearmComponent>().State;
        else
        {
            state = new FirearmComponent { Ammo = weapon!.Ammo };
            MechanismHandling.Initialize(ref state, def!);
        }
        AddComponent(e, state);
        AddComponent(e, new HeldFirearmComponent { Item = item });
    }

    /// <summary>The item knows what its gun is like, so it can leave the hand at any moment.</summary>
    private void Keep(Entity e, Entity item)
    {
        if (!e.Has<FirearmComponent>() || !SkeletonHierarchy.IsAlive(item)) return;
        var state = e.Get<FirearmComponent>();
        if (!state.Initialized) return;
        state.Intent = default;
        state.Drawn = false;
        state.ByHand = false;
        state.Step = FirearmStep.None;
        state.StepTime = state.StepLength = 0f;
        if (item.Has<StoredFirearmComponent>()) item.Get<StoredFirearmComponent>().State = state;
        else AddComponent(item, new StoredFirearmComponent { State = state });
        item.Get<WeaponItemComponent>().Ammo = state.MagazineRounds + (state.Chamber == ChamberState.Live ? 1 : 0);
    }
}
