using Arch.Core.Extensions;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Data.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Machines;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Prototypes.Machines;

namespace Asswipe.Shared.Systems.Machines;

/// <summary>
/// Joins chips to the boards they are on. A chip's outputs are inputs of the next board step, so two chips in a ring can't
/// freeze a board, and it is only told when a pin changed. Called by <see cref="MachineBoardSystem"/>.
/// </summary>
public sealed class ChipSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => 9; // before the boards tick

    /// <summary>Seconds between two looks for minds whose chip is gone.</summary>
    private const float SweepEvery = 5f;

    private static readonly QueryDescription Boards = new QueryDescription().WithAll<BoardComponent>();
    private static readonly QueryDescription Items = new QueryDescription().WithAll<BoardPartItemComponent>();
    private static readonly QueryDescription Minds = new QueryDescription().WithAll<ChipComponent>();
    private readonly HashSet<Entity> _running = new();
    private readonly List<Entity> _scratch = new();
    private float _swept;

    public override void Update(float deltaTime)
    {
        // A board from a prototype names its chips. What is drawn and wired needs their size and pins.
        Core.World.Query(in Boards, (ref BoardComponent board) =>
        {
            if (board.Parts == null || !board.Parts.Any(p => p.Kind == BoardPartKind.Chip && p.Shape == null)) return;
            foreach (var part in board.Parts) part.Shape ??= ShapeOf(part.Chip);
            board.Logic = null;
            board.Parts = new List<BoardPart>(board.Parts); // a new list is how the drawing sees that it changed
        });
        if ((_swept += deltaTime) < SweepEvery) return;
        _swept = 0f;
        Sweep();
    }

    public ChipPrototype? ShapeOf(string chip) => chip.Length > 0 ? Proto.EnumeratePrototypes<ChipPrototype>().FirstOrDefault(p => p.ID == chip) : null;

    public ChipPrototype? Numbered(int number) => Proto.EnumeratePrototypes<ChipPrototype>().FirstOrDefault(p => p.Number == number);

    /// <summary>The chip's mind, made when it is first needed.</summary>
    public Entity MindOf(BoardPart part)
    {
        if (part.Mind == Entity.Null || !part.Mind.IsAlive()) part.Mind = Awaken(part.Shape);
        return part.Mind;
    }

    private Entity Awaken(ChipPrototype? shape)
    {
        if (shape == null) return Entity.Null;
        var mind = Proto.SpawnFromPrototype(shape.Mind);
        if (mind != Entity.Null && mind.IsAlive() && mind.Has<ChipComponent>()) return mind;
        LogWarning($"'{shape.Mind}' is not the mind of a chip.");
        return Entity.Null;
    }

    /// <summary>Puts a number on one of a chip's output pins, from the next board step on.</summary>
    public void Set(Entity mind, string pin, float value)
    {
        if (mind.IsAlive() && mind.Has<ChipComponent>()) mind.Get<ChipComponent>().Out[pin] = value;
    }

    /// <summary>The number on one of a chip's input pins.</summary>
    public static float Read(Entity mind, string pin) => mind.Has<ChipComponent>() ? mind.Get<ChipComponent>().In.GetValueOrDefault(pin) : 0f;

    /// <summary>Starts a round of board steps: a chip no board feeds by the end of it loses its power.</summary>
    internal void Begin() => _running.Clear();

    /// <summary>Adds what a board's chips put out to the levels its nets are driven with.</summary>
    internal static void Drive(IReadOnlyList<BoardPart> parts, Dictionary<string, float> levels)
    {
        foreach (var part in parts)
        {
            if (part.Shape == null || !part.Mind.IsAlive() || !part.Mind.Has<ChipComponent>() || !part.Mind.Get<ChipComponent>().Powered) continue;
            var chip = part.Mind.Get<ChipComponent>();
            foreach (var pin in part.Shape.Pins)
                if (pin.Way == ChipPinWay.Out && part.Pins.TryGetValue(pin.Id, out var net) && net.Length > 0)
                    levels[net] = MathF.Max(levels.GetValueOrDefault(net), chip.Out.GetValueOrDefault(pin.Id));
        }
    }

    /// <summary>Tells a board's chips what changed on their pins.</summary>
    internal void Tell(IReadOnlyList<BoardPart> parts, LogicBoard logic)
    {
        foreach (var part in parts)
        {
            if (part.Shape == null || !part.Mind.IsAlive() || !part.Mind.Has<ChipComponent>()) continue;
            var mind = part.Mind;
            float On(ChipPin pin) => part.Pins.TryGetValue(pin.Id, out var net) && net.Length > 0 ? logic.Level(net) : 0f;
            bool powered = part.Shape.Pins.Any(p => p.Way == ChipPinWay.Power && On(p) >= LogicBoard.PowerMinimum);
            if (powered) _running.Add(mind);
            Power(mind, powered);
            if (!powered) continue;
            foreach (var pin in part.Shape.Pins)
            {
                if (pin.Way != ChipPinWay.In || !mind.IsAlive()) continue;
                float now = On(pin), was = Read(mind, pin.Id);
                if (MathF.Abs(now - was) <= 1e-3f) continue;
                mind.Get<ChipComponent>().In[pin.Id] = now;
                var ev = new ChipInputEvent { Pin = pin.Id, Value = now, Previous = was };
                RaiseLocalEvent(mind, ref ev);
            }
        }
    }

    /// <summary>Ends the round.</summary>
    internal void End()
    {
        _scratch.Clear();
        Core.World.Query(in Minds, (Entity e, ref ChipComponent chip) => { if (chip.Powered && !_running.Contains(e)) _scratch.Add(e); });
        foreach (var mind in _scratch) Power(mind, false);
    }

    private void Power(Entity mind, bool on)
    {
        ref var chip = ref mind.Get<ChipComponent>();
        if (chip.Powered == on) return;
        chip.Powered = on;
        chip.In.Clear();
        chip.Out.Clear();
        var ev = new ChipPowerEvent { On = on };
        RaiseLocalEvent(mind, ref ev);
    }

    /// <summary>A mind goes when neither a board nor a loose chip has it any more.</summary>
    private void Sweep()
    {
        var kept = new HashSet<Entity>();
        Core.World.Query(in Boards, (ref BoardComponent board) =>
        {
            foreach (var part in board.Parts ?? new()) kept.Add(part.Mind);
        });
        Core.World.Query(in Items, (ref BoardPartItemComponent item) => { if (item.Mind is { } mind) kept.Add(mind); });
        _scratch.Clear();
        Core.World.Query(in Minds, (Entity e) => { if (!kept.Contains(e)) _scratch.Add(e); });
        foreach (var mind in _scratch) DespawnEntity(mind);
    }
}
