using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// The weapon of the pose graph in the posing characters' hands, and the dummy opponent the stage fights. Every character
/// (the graph's nodes and the stage) carries just this weapon in its preview, so HeldWeaponViewSystem shows it in the
/// hand's grip socket as in game: a sword's poses are seen with the sword. Fists and claws have no model and show nothing.
/// The stage faces a dummy a weapon's reach away, so the combat systems that look for an opponent (look target, guard
/// zones, strike targeting) have one. The dummy is a plain stripped body: no AI, no weapons, nothing hits it.
/// </summary>
public sealed partial class PoseGraphEditorSystem
{
    [Dependency] private HeldWeaponViewSystem _heldView = default!;

    private Entity _dummy = Entity.Null;
    private readonly List<(Entity Rig, string Hand)> _sockets = new();

    /// <summary>The opponent standing in front of the stage character (Entity.Null before the graph is built).</summary>
    public Entity DummyActor => _dummy;

    /// <summary>The weapon of the graph is drawn in <paramref name="rig"/>'s hand: the entity (or entities) drawing it.</summary>
    public IReadOnlyList<Entity> WeaponParts(Entity rig) => _heldView.Drawn(rig, 0);

    /// <summary>Gives <paramref name="rig"/> only the graph's weapon, drawn (a shield goes in the off hand).</summary>
    private void Equip(Entity rig, CombatWeaponPrototype? weapon, List<FabrikChainSpec> chains)
    {
        if (!SkeletonHierarchy.IsAlive(rig)) return;
        if (!rig.Has<NaturalWeaponsComponent>()) AddComponent(rig, new NaturalWeaponsComponent());
        if (!rig.Has<WeaponPreviewComponent>()) AddComponent(rig, new WeaponPreviewComponent { Item = Entity.Null });
        var old = rig.Get<WeaponPreviewComponent>().Item;
        if (SkeletonHierarchy.IsAlive(old)) DespawnEntity(old);
        rig.Get<WeaponPreviewComponent>().Item = Entity.Null;
        rig.Get<NaturalWeaponsComponent>().Offhand = default;
        var def = weapon != null ? Proto.TryIndex<WeaponDefinitionPrototype>(weapon.ID) : null;
        if (weapon != null && def != null)
        {
            if (weapon.Kind == WeaponKind.Shield) rig.Get<NaturalWeaponsComponent>().Offhand = weapon.ID;
            else
            {
                var item = SpawnEntity();
                AddComponent(item, new WeaponItemComponent { Weapon = weapon.ID, Ammo = 1 });
                rig.Get<WeaponPreviewComponent>().Item = item;
            }
        }


        // The rig's own chains are cleared for posing; the hands' grip sockets stay available for placing the weapon.
        foreach (var c in chains)
            if (c.HasEffectorSocket && c.EndEffectorBone is "hand.R" or "hand.L")
            {
                HolsterSystem.EditorSockets[(rig, c.EndEffectorBone)] = c;
                _sockets.Add((rig, c.EndEffectorBone));
            }
    }

    private void SpawnDummy()
    {
        float reach = _graph.Weapon?.Reach ?? 1.3f;
        var spot = StageSpot + new Vector2(0f, MathF.Max(0.8f, MathF.Min(reach, 1.6f)));
        _dummy = _view.SpawnStripped(ActorPrototype, World(spot), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI), out var chains);
        if (_dummy != Entity.Null) Equip(_dummy, null, chains);
    }

    private void DespawnDummy()
    {
        if (SkeletonHierarchy.IsAlive(_dummy)) DespawnEntity(_dummy);
        _dummy = Entity.Null;
        foreach (var k in _sockets) HolsterSystem.EditorSockets.Remove(k);
        _sockets.Clear();
    }
}
