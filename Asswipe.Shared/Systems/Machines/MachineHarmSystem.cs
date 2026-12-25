using Arch.Core.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Machines;
using Asswipe.Shared.Systems.Cars;

namespace Asswipe.Shared.Systems.Machines;

/// <summary>
/// What lost integrity (<see cref="BoltedComponent"/>) does to the inside of a machine: a hit shakes parts and wires off its board, and
/// from then on its hooks make bad contact now and then. Its board can read how whole it is. Runs where the board does.
/// </summary>
public sealed class MachineHarmSystem : EntitySystem
{
    [Dependency] private BoardWorkSystem _boards = default!;
    [Dependency] private CarTankSystem _tanks = default!;

    private SharedRandom _random = new((uint)Random.Shared.Next(1, int.MaxValue));

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    public static float IntegrityOf(Entity machine) => machine.Has<BoltedComponent>() ? machine.Get<BoltedComponent>().Integrity : 1f;

    // Only what has a bay can be mended, so nothing else loses parts.
    [Event]
    public void OnHarmed(Entity<BoltedComponent> ent, ref BoltsHarmedEvent args)
    {
        var machine = ent.Owner;
        if (!machine.Has<BoardBayComponent>() || !machine.Has<BoardComponent>()) return;
        var rules = _tanks.Rules;
        float part = args.Harm * rules.PartsLost, wire = args.Harm * rules.WiresLost;
        _boards.Shake(machine, () => _random.Value() < part, () => _random.Value() < wire);
    }

    /// <summary>Tells a board how whole its machine is, and takes the level off a hook that makes bad contact.</summary>
    /// <param name="levels">What the machine's hooks drive this tick.</param>
    public void Feel(Entity machine, Dictionary<string, float> levels, float dt)
    {
        float integrity = IntegrityOf(machine);
        var rules = _tanks.Rules;
        if (machine.Has<BadContactComponent>())
        {
            ref var bad = ref machine.Get<BadContactComponent>();
            levels.Remove(bad.Net);
            if ((bad.Left -= dt) <= 0f) RemoveComponent<BadContactComponent>(machine);
        }
        else if (integrity < rules.GlitchesBelow && levels.Count > 0 && _random.Value() < dt * rules.Glitches * (1f - integrity / rules.GlitchesBelow))
        {
            string net = levels.Keys.ElementAt(_random.Range(levels.Count));
            AddComponent(machine, new BadContactComponent { Net = net, Left = rules.GlitchLeast + (rules.GlitchMost - rules.GlitchLeast) * _random.Value() });
            levels.Remove(net);
        }
        // This one is always good, so that a warning can be trusted.
        if (!machine.Has<BoardBayComponent>()) return;
        var bay = machine.Get<BoardBayComponent>();
        if (bay.IntegrityHook is { Length: > 0 } hook) levels[hook] = integrity * bay.IntegrityFull;
    }
}
