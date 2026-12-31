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
        public Hand() { Control = Entity.Null; }
    }

    /// <summary>A character's active hand, the one left holding something, and the foot that drives.</summary>
    private sealed class Pair { public Hand Active = new(), Held = new(), Foot = new(); }

    private readonly Dictionary<Entity, Pair> _hands = new();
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
        Entity held = MachineControls.Find(world, machine, msg.Held);
        Entity hover = MachineControls.Find(world, machine, msg.Hover);
        if (held == control) held = Entity.Null;

        if (!_hands.TryGetValue(character, out var hands)) _hands[character] = hands = new Pair();
        // The active hand was switched: what each hand holds stays in it.
        if (held != Entity.Null && held == hands.Active.Control || control != Entity.Null && control == hands.Held.Control)
            (hands.Active, hands.Held) = (hands.Held, hands.Active);
        Move(character, hands, ref hands.Active, control, msg.Target, now);
        Move(character, hands, ref hands.Held, held, msg.HeldTarget, now);
        // Only a foot that can reach it, and all the way.
        Entity pedal = MachineControls.Find(world, machine, msg.Foot);
        if (pedal != Entity.Null && (!pedal.Has<PedalComponent>() || Pedals.Foot(character) == null)) pedal = Entity.Null;
        Move(character, hands, ref hands.Foot, pedal, pedal != Entity.Null ? pedal.Get<MachineControlComponent>().Max : 0f, now);

        // TryEnter added the component, so take the reference only now.
        ref var op = ref character.Get<MachineOperatorComponent>();
        op.Cursor = Vector2.Clamp(cursor, -half, half);
        op.Hover = hover;
        op.Away = msg.Away;
        op.Grab = hands.Active.Control;
        op.Held = hands.Held.Control;
        op.Foot = hands.Foot.Control;
    }

    /// <summary>One hand takes hold of, moves or lets go of a control.</summary>
    private void Move(Entity character, Pair hands, ref Hand hand, Entity control, float target, double now)
    {
        float since = (float)Math.Clamp(now - hand.Heard, 0.0, 0.5);
        hand.Heard = now;

        if (control == Entity.Null || control != hand.Control) hand.LettingGo = hand.Control != Entity.Null;
        if (hand.LettingGo && now - hand.Since >= MinimumHold) LetGo(ref hand);

        if (control != Entity.Null && !HeldByAnother(character, hands, in hand, control))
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
            c.Target = Limit(in c, c.Target, target, since);
        }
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
            var hands = _hands[character];
            ref var op = ref character.Get<MachineOperatorComponent>();
            if (Finished(in hands.Active, now)) { LetGo(ref hands.Active); op.Grab = Entity.Null; }
            if (Finished(in hands.Held, now)) { LetGo(ref hands.Held); op.Held = Entity.Null; }
            if (Finished(in hands.Foot, now) || hands.Foot.Control != Entity.Null && Pedals.Foot(character) == null) { LetGo(ref hands.Foot); op.Foot = Entity.Null; }
        }
    }

    private static bool Finished(in Hand hand, double now) => hand.LettingGo && now - hand.Since >= MinimumHold;

    private static float Limit(in MachineControlComponent c, float from, float to, float seconds)
    {
        if (!float.IsFinite(to)) return from;
        to = MachineJoint.Clamp(in c, to);
        if (c.Kind is ControlKind.Button or ControlKind.Switch) return to;
        float most = MathF.Max(0f, c.Max - c.Min) * TravelsPerSecond * seconds;
        return from + Math.Clamp(to - from, -most, most);
    }

    private bool HeldByAnother(Entity character, Pair mine, in Hand hand, Entity control)
    {
        if (hand.Control != control && (mine.Active.Control == control || mine.Held.Control == control || mine.Foot.Control == control)) return true;
        foreach (var (other, hands) in _hands)
            if (other != character && (hands.Active.Control == control || hands.Held.Control == control || hands.Foot.Control == control)) return true;
        return false;
    }

    private void Drop(Entity character)
    {
        if (!_hands.Remove(character, out var hands)) return;
        LetGo(ref hands.Active);
        LetGo(ref hands.Held);
        LetGo(ref hands.Foot);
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
