using Arch.Core.Extensions;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Power;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Machines;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Systems.Machines;

namespace Asswipe.Shared.Systems;

/// <summary>
/// Ticks every machine's <see cref="BoardComponent"/> at a fixed rate from its controls' levels, and raises
/// <see cref="PinChangedEvent"/> / <see cref="ActuatorFiredEvent"/> on the machine. A server's machines tick only there.
/// </summary>
public sealed class MachineBoardSystem : EntitySystem
{
    [Dependency] private ChipSystem _chips = default!;
    [Dependency] private MachineHarmSystem _harm = default!;

    private const float Tick = 1f / 30f;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => 10; // after MachineControlSystem has stepped the controls

    private static readonly QueryDescription Boards = new QueryDescription().WithAll<MachineComponent, BoardComponent>();
    private static readonly QueryDescription Outputs = new QueryDescription().WithAll<MachineControlComponent, DoodadOutputComponent>();

    private readonly List<Entity> _scratch = new();
    private readonly Dictionary<Entity, Dictionary<string, float>> _inputs = new();
    private readonly List<(string Net, float Level, float Previous)> _changed = new();
    private readonly List<BoardPart> _fired = new();
    private static readonly QueryDescription Slots = new QueryDescription().WithAll<MachineControlComponent, MachineSlotComponent>();
    private static readonly QueryDescription Cables = new QueryDescription().WithAll<PowerCableComponent, MachineIndicatorComponent>();
    private static readonly QueryDescription Batteries = new QueryDescription().WithAll<BatterySlotComponent, MachineIndicatorComponent>();
    private static readonly QueryDescription Screens = new QueryDescription().WithAll<PageScreenComponent, MachineIndicatorComponent>();
    private static readonly QueryDescription Keyboards = new QueryDescription().WithAll<KeyboardComponent, MachineControlComponent>();
    private static readonly QueryDescription Coins = new QueryDescription().WithAll<CoinHolderComponent, MachineControlComponent>();
    private static readonly QueryDescription Plugs = new QueryDescription().WithAll<CarPlugComponent, MachineIndicatorComponent>();
    private static readonly QueryDescription Hooks = new QueryDescription().WithAll<MachineHooksComponent, BoardComponent>();
    private static readonly QueryDescription Indicators = new QueryDescription().WithAll<MachineIndicatorComponent>();
    private readonly Dictionary<(Entity Machine, int Index), string> _nets = new();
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
            if (control.Kind == ControlKind.Joystick)
            {
                if (!string.IsNullOrEmpty(control.RollPin) && control.RollMax > control.RollMin)
                {
                    float rPos = Math.Clamp((control.RollValue - control.RollMin) / (control.RollMax - control.RollMin), 0f, 1f);
                    float rLvl = LogicBoard.Map(output.Map, rPos);
                    levels[control.RollPin] = levels.TryGetValue(control.RollPin, out float ro) ? MathF.Max(ro, rLvl) : rLvl;
                }
                if (!string.IsNullOrEmpty(control.TwistPin) && control.TwistMax > control.TwistMin)
                {
                    float tPos = Math.Clamp((control.TwistValue - control.TwistMin) / (control.TwistMax - control.TwistMin), 0f, 1f);
                    float tLvl = LogicBoard.Map(output.Map, tPos);
                    levels[control.TwistPin] = levels.TryGetValue(control.TwistPin, out float to) ? MathF.Max(to, tLvl) : tLvl;
                }
            }
        });

        // A reader drives its net while its pulse lasts.
        Core.World.Query(in Slots, (Entity e) =>
        {
            var machine = e.Get<MachineControlComponent>().Machine;
            var slot = e.Get<MachineSlotComponent>();
            if (machine == Entity.Null || string.IsNullOrEmpty(slot.Pin) || slot.Remaining <= 0f) return;
            e.Get<MachineSlotComponent>().Remaining = slot.Remaining - Tick;
            if (!_inputs.TryGetValue(machine, out var levels)) _inputs[machine] = levels = new();
            levels[slot.Pin] = 1.2f;
        });

        // A power cable drives its net with what the ship can give.
        Core.World.Query(in Cables, (ref PowerCableComponent cable, ref MachineIndicatorComponent fitted) =>
        {
            if (fitted.Machine == Entity.Null || string.IsNullOrEmpty(fitted.Net)) return;
            if (!_inputs.TryGetValue(fitted.Machine, out var levels)) _inputs[fitted.Machine] = levels = new();
            levels[fitted.Net] = MathF.Max(levels.GetValueOrDefault(fitted.Net), cable.Gives);
        });

        // So does a battery bay, while its battery holds charge.
        Core.World.Query(in Batteries, (ref BatterySlotComponent battery, ref MachineIndicatorComponent fitted) =>
        {
            if (fitted.Machine == Entity.Null || string.IsNullOrEmpty(fitted.Net) || battery.Gives <= 0f) return;
            if (!_inputs.TryGetValue(fitted.Machine, out var levels)) _inputs[fitted.Machine] = levels = new();
            levels[fitted.Net] = MathF.Max(levels.GetValueOrDefault(fitted.Net), battery.Gives);
        });

        // A touch screen sends which button is touched and what is typed.
        Core.World.Query(in Screens, (ref PageScreenComponent screen, ref MachineIndicatorComponent fitted) =>
        {
            if (fitted.Machine == Entity.Null) return;
            if (!_inputs.TryGetValue(fitted.Machine, out var levels)) _inputs[fitted.Machine] = levels = new();
            float touched = screen.Touched.Next(), typed = screen.Typed.Next();
            if (screen.On(screen.Mouse) is { Length: > 0 } mouse) levels[mouse] = touched;
            if (screen.On(screen.Keys) is { Length: > 0 } keys) levels[keys] = typed;
        });

        // So does a keyboard.
        Core.World.Query(in Keyboards, (ref KeyboardComponent keyboard, ref MachineControlComponent control) =>
        {
            float typed = keyboard.Typed.Next();
            if (control.Machine == Entity.Null || string.IsNullOrEmpty(keyboard.Pin)) return;
            if (!_inputs.TryGetValue(control.Machine, out var levels)) _inputs[control.Machine] = levels = new();
            levels[keyboard.Pin] = MathF.Max(levels.GetValueOrDefault(keyboard.Pin), typed);
        });

        // A coin holder says how much there is to spend.
        Core.World.Query(in Coins, (ref CoinHolderComponent holder, ref MachineControlComponent control) =>
        {
            if (control.Machine == Entity.Null || holder.On(holder.Pin) is not { Length: > 0 } net) return;
            if (!_inputs.TryGetValue(control.Machine, out var levels)) _inputs[control.Machine] = levels = new();
            levels[net] = MathF.Max(levels.GetValueOrDefault(net), holder.Credit);
        });

        // A car says how it is doing.
        Core.World.Query(in Plugs, (ref CarPlugComponent plug, ref MachineIndicatorComponent fitted) =>
        {
            if (fitted.Machine == Entity.Null) return;
            if (!_inputs.TryGetValue(fitted.Machine, out var levels)) _inputs[fitted.Machine] = levels = new();
            foreach (var (net, level) in plug.Gives)
                if (plug.On(net) is { Length: > 0 } hook) levels[hook] = level;
        });

        // The machine tells its board how it is doing.
        Core.World.Query(in Hooks, (Entity machine, ref MachineHooksComponent hooks) =>
        {
            if (!_inputs.TryGetValue(machine, out var levels)) _inputs[machine] = levels = new();
            foreach (var (net, level) in hooks.Gives) levels[net] = level;
        });

        // A pulser drives its net while its pulse lasts.
        Core.World.Query(in Boards, (Entity machine) =>
        {
            var probes = machine.Get<BoardComponent>().Probes;
            if (probes == null || probes.Count == 0) return;
            if (!_inputs.TryGetValue(machine, out var levels)) _inputs[machine] = levels = new();
            foreach (var net in probes.Keys.ToArray())
            {
                levels[net] = 1.2f;
                if ((probes[net] -= Tick) <= 0f) probes.Remove(net);
            }
        });

        _nets.Clear();
        Core.World.Query(in Indicators, (Entity e) =>
        {
            var indicator = e.Get<MachineIndicatorComponent>();
            if (indicator.Machine != Entity.Null) _nets[(indicator.Machine, indicator.Index)] = indicator.Net;
        });

        _scratch.Clear();
        Core.World.Query(in Boards, (Entity e) => { if (Core.IsServer || !e.Has<ReplicatedTag>()) _scratch.Add(e); });
        _chips.Begin();
        foreach (var machine in _scratch)
        {
            if (!machine.IsAlive()) continue;
            if (machine.Has<BoardBayComponent>() && !BoardBays.Connected(in machine.Get<BoardBayComponent>()))
            {
                // Off its hooks, a board forgets and the machine goes dark.
                machine.Get<BoardComponent>().Logic = null;
                ShowLevels(machine, null);
                continue;
            }
            var logic = machine.Get<BoardComponent>().Logic;
            if (logic == null)
            {
                var board = machine.Get<BoardComponent>();
                foreach (var part in board.Parts ?? new()) if (part.Kind == BoardPartKind.Chip) _chips.MindOf(part);
                if (board.Wires == null) logic = new LogicBoard(board.Parts);
                else
                {
                    var (parts, aliases) = BoardEditing.Compile(board.Parts, board.Wires);
                    logic = new LogicBoard(parts, aliases);
                }
                machine.Get<BoardComponent>().Logic = logic;
                if (logic.HasUnlatchedLoop) LogWarning($"Machine #{machine.Id}: its board has a loop with no latch.");
            }

            _changed.Clear();
            _fired.Clear();
            var driven = _inputs.GetValueOrDefault(machine) ?? new Dictionary<string, float>();
            _harm.Feel(machine, driven, Tick);
            ChipSystem.Drive(logic.Parts, driven);
            logic.Step(driven, _changed, _fired);

            ShowLevels(machine, logic);

            _chips.Tell(logic.Parts, logic);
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
        _chips.End();
    }

    /// <summary>Puts the levels the machine's indicators watch where they (and clients) can read them.</summary>
    private void ShowLevels(Entity machine, LogicBoard? logic)
    {
        var indicators = machine.Get<MachineComponent>().Indicators;
        if (indicators == null || indicators.Count == 0) return;
        if (!machine.Has<MachineIndicatorStateComponent>())
            AddComponent(machine, new MachineIndicatorStateComponent { Levels = new List<float>(new float[indicators.Count]) });
        ref var state = ref machine.Get<MachineIndicatorStateComponent>();
        while (state.Levels.Count < indicators.Count) state.Levels.Add(0f); // people fit new ones
        for (int i = 0; i < indicators.Count && i < state.Levels.Count; i++)
        {
            if (!_nets.TryGetValue((machine, i), out var net)) continue;
            float level = logic?.Level(net) ?? 0f;
            if (MathF.Abs(state.Levels[i] - level) < 1e-3f) continue;
            state.Levels[i] = level;
            state.Version++;
        }
    }
}
