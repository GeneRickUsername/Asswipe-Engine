using Arch.Core.Extensions;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Machines;
using Asswipe.Shared.Machines;

namespace Asswipe.Shared.Systems;

/// <summary>
/// Ticks every machine's <see cref="BoardComponent"/> at a fixed rate from its controls' levels, and raises
/// <see cref="PinChangedEvent"/> / <see cref="ActuatorFiredEvent"/> on the machine.
/// </summary>
public sealed class MachineBoardSystem : EntitySystem
{
    private const float Tick = 1f / 30f;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => 10; // after MachineControlSystem has stepped the controls

    private static readonly QueryDescription Boards = new QueryDescription().WithAll<MachineComponent, BoardComponent>();
    private static readonly QueryDescription Outputs = new QueryDescription().WithAll<MachineControlComponent, DoodadOutputComponent>();

    private readonly List<Entity> _scratch = new();
    private readonly Dictionary<Entity, Dictionary<string, float>> _inputs = new();
    private readonly List<(string Net, float Level, float Previous)> _changed = new();
    private readonly List<BoardPart> _fired = new();
    private float _pending;

    public override void RegisterSystem() { }

    public override void Update(float deltaTime)
    {
        _pending = MathF.Min(_pending + deltaTime, 4 * Tick); // a long frame doesn't owe a burst of ticks
        for (; _pending >= Tick; _pending -= Tick) Step();
    }

    private void Step()
    {
        _inputs.Clear();
        Core.World.Query(in Outputs, (Entity e) =>
        {
            var control = e.Get<MachineControlComponent>();
            var output = e.Get<DoodadOutputComponent>();
            if (control.Machine == Entity.Null || string.IsNullOrEmpty(output.Pin)) return;
            if (!_inputs.TryGetValue(control.Machine, out var levels)) _inputs[control.Machine] = levels = new();
            float level = LogicBoard.Map(output.Map, LogicBoard.Position(in control));
            levels[output.Pin] = levels.TryGetValue(output.Pin, out float other) ? MathF.Max(other, level) : level;
        });

        _scratch.Clear();
        Core.World.Query(in Boards, (Entity e) => _scratch.Add(e));
        foreach (var machine in _scratch)
        {
            if (!machine.IsAlive()) continue;
            var logic = machine.Get<BoardComponent>().Logic;
            if (logic == null)
            {
                logic = new LogicBoard(machine.Get<BoardComponent>().Parts);
                machine.Get<BoardComponent>().Logic = logic;
                if (logic.HasUnlatchedLoop) LogWarning($"Machine #{machine.Id}: its board has a loop with no latch.");
            }

            _changed.Clear();
            _fired.Clear();
            logic.Step(_inputs.GetValueOrDefault(machine) ?? new Dictionary<string, float>(), _changed, _fired);

            foreach (var (net, level, previous) in _changed)
            {
                var ev = new PinChangedEvent { Net = net, Level = level, Previous = previous };
                RaiseLocalEvent(machine, ref ev);
            }
            foreach (var part in _fired)
            {
                if (!machine.IsAlive()) break;
                LogInfo($"Machine #{machine.Id}: actuator '{part.Id}' fired.");
                var ev = new ActuatorFiredEvent { Id = part.Id, Operator = machine.Get<MachineComponent>().Operator };
                RaiseLocalEvent(machine, ref ev, broadcast: true);
            }
        }
    }
}
