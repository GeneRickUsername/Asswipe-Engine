using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Riposte counter hook (legacy combat pose graphs removed; will be rebuilt inside the unified procedural melee combat system).
/// </summary>
public sealed class CounterSystem : EntitySystem
{
    public (Entity From, Entity At, AttackLimb Hand, string Move, string Spot) LastCounter { get; private set; }
    public int CounterCount { get; private set; }

    public bool TryCounter(Entity e, ref CombatActionComponent a, CombatWeaponPrototype? w, in CombatActionIntent intent) => false;
}
