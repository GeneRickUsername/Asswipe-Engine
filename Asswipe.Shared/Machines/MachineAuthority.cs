using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Network.Messages;

namespace Asswipe.Shared.Machines;

/// <summary>
/// The server's check of what a client says it is doing at a machine: the enter rules, one hand per control, targets
/// inside the control's travel and no faster than a hand could move them, and a press held long enough to be simulated.
/// </summary>
public sealed class MachineAuthority
{
    /// <summary>A lever, knob or slider can cross its whole travel this many times a second.</summary>
    public const float TravelsPerSecond = 5f;
    /// <summary>A control taken and let go within this is still held this long (s), so a quick click lands.</summary>
    public const double MinimumHold = 0.1;

    private struct Hand
    {
        public Entity Control;
        public double Since, Heard;
        public bool LettingGo;
    }

    private readonly Dictionary<Entity, Hand> _hands = new();
    private readonly List<Entity> _scratch = new();

    public void Apply(World world, Entity character, Entity machine, in MachineInputMessage msg, double now)
    {
        if (!character.IsAlive()) return;
        var current = MachineInteraction.Operating(world, character);
        if (current != Entity.Null && current != machine)
        {
            Drop(character);
            MachineInteraction.Exit(world, character);
        }
        if (machine == Entity.Null) return;
        if (MachineInteraction.Operating(world, character) == Entity.Null &&
            !MachineInteraction.TryEnter(world, character, machine, out _))
            return;
        if (!machine.Has<TransformComponent>()) return;

        var half = MachineView.Panel(machine.Get<TransformComponent>(), machine.Get<MachineComponent>()).HalfSize;
        var cursor = new Vector2(Finite(msg.CursorU), Finite(msg.CursorV));
        Entity control = MachineControls.Find(world, machine, msg.Grab);
        Entity hover = MachineControls.Find(world, machine, msg.Hover);

        _hands.TryGetValue(character, out var hand);
        float since = (float)Math.Clamp(now - hand.Heard, 0.0, 0.5);
        hand.Heard = now;

        if (control == Entity.Null || control != hand.Control) hand.LettingGo = hand.Control != Entity.Null;
        if (hand.LettingGo && now - hand.Since >= MinimumHold) LetGo(ref hand);

        if (control != Entity.Null && !HeldByAnother(character, control))
        {
            ref var c = ref control.Get<MachineControlComponent>();
            if (control != hand.Control)
            {
                LetGo(ref hand);
                hand.Control = control;
                hand.Since = now;
                c.Grabbed = true;
                c.Target = c.Value;
                since = 1f / 30f;
            }
            hand.LettingGo = false;
            c.Target = Limit(in c, c.Target, msg.Target, since);
        }
        _hands[character] = hand;

        // TryEnter added the component, so take the reference only now.
        ref var op = ref character.Get<MachineOperatorComponent>();
        op.Cursor = Vector2.Clamp(cursor, -half, half);
        op.Hover = hover;
        op.Grab = hand.Control;
    }

    /// <summary>Call every tick: finishes short presses and lets go for characters that stopped operating or are gone.</summary>
    public void Tick(World world, double now)
    {
        _scratch.Clear();
        _scratch.AddRange(_hands.Keys);
        foreach (var character in _scratch)
        {
            if (!character.IsAlive() || !character.Has<MachineOperatorComponent>())
            {
                Drop(character);
                continue;
            }
            var hand = _hands[character];
            if (!hand.LettingGo || now - hand.Since < MinimumHold) continue;
            LetGo(ref hand);
            _hands[character] = hand;
            character.Get<MachineOperatorComponent>().Grab = Entity.Null;
        }
    }

    private static float Limit(in MachineControlComponent c, float from, float to, float seconds)
    {
        if (!float.IsFinite(to)) return from;
        to = MachineJoint.Clamp(in c, to);
        if (c.Kind is ControlKind.Button or ControlKind.Switch) return to;
        float most = MathF.Max(0f, c.Max - c.Min) * TravelsPerSecond * seconds;
        return from + Math.Clamp(to - from, -most, most);
    }

    private bool HeldByAnother(Entity character, Entity control)
    {
        foreach (var (other, hand) in _hands)
            if (other != character && hand.Control == control) return true;
        return false;
    }

    private void Drop(Entity character)
    {
        if (!_hands.Remove(character, out var hand)) return;
        LetGo(ref hand);
    }

    private static void LetGo(ref Hand hand)
    {
        if (hand.Control != Entity.Null && hand.Control.IsAlive() && hand.Control.Has<MachineControlComponent>())
            hand.Control.Get<MachineControlComponent>().Grabbed = false;
        hand.Control = Entity.Null;
        hand.LettingGo = false;
    }

    private static float Finite(float v) => float.IsFinite(v) ? v : 0f;
}
