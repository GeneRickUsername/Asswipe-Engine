using Arch.Core.Extensions;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;

namespace Asswipe.Shared.Systems;

/// <summary>
/// While a character operates a machine its hands and feet are on the machine: movement and combat intents are cleared
/// (after the input systems at Main / -75 wrote them, before combat reads them), and the operator is released when they die,
/// go limp or leave the machine's range. Also frees machines whose operator was removed from the world.
/// </summary>
public sealed class MachineInteractionSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -74;

    private static readonly QueryDescription Operators = new QueryDescription().WithAll<MachineOperatorComponent>();
    private static readonly QueryDescription Machines = new QueryDescription().WithAll<MachineComponent>();
    private readonly List<Entity> _scratch = new();

    public override void RegisterSystem() { }

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Operators, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
        {
            if (!e.IsAlive()) continue;
            if (MachineInteraction.MustStop(e)) { MachineInteraction.Exit(Core.World, e); continue; }
            Hold(e);
        }

        _scratch.Clear();
        Core.World.Query(in Machines, (Entity e) =>
        {
            var op = e.Get<MachineComponent>().Operator;
            if (op != Entity.Null && (!op.IsAlive() || !op.Has<MachineOperatorComponent>())) _scratch.Add(e);
        });
        foreach (var e in _scratch) e.Get<MachineComponent>().Operator = Entity.Null;
    }

    /// <summary>The operator stands at the panel: no walking, no swinging, no guard.</summary>
    private static void Hold(Entity e)
    {
        if (e.Has<CombatMovementComponent>())
        {
            ref var i = ref e.Get<CombatMovementComponent>().Intent;
            i.Move = default; i.Run = false; i.Jump = false; i.Duck = false; i.Roll = false; i.Grip = false;
        }
        if (e.Has<CombatActionComponent>())
        {
            ref var c = ref e.Get<CombatActionComponent>().Intent;
            c.Attack = false; c.AttackHeld = false; c.Heavy = false; c.Throw = false; c.Block = false; c.Reload = false;
            c.SwapTo = null; c.SwapStep = 0;
        }
    }
}
