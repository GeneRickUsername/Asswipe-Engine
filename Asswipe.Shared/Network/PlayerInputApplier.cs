using Arch.Core.Extensions;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Components.Weapons;
using System.Numerics;

namespace Asswipe.Shared.Network;

/// <summary>
/// Turns a character's intents into a <see cref="PlayerInputMessage"/> (client) and back (server). Held buttons are
/// replaced each message; edge buttons are ORed in, so several client frames between two server ticks never drop a press
/// (the simulation clears them when it consumes them).
/// </summary>
public static class PlayerInputApplier
{
    public static PlayerInputMessage Capture(Entity e, uint sequence)
    {
        var msg = new PlayerInputMessage { Sequence = sequence, SwapTo = sbyte.MinValue };
        if (e.Has<CombatMovementComponent>())
        {
            var m = e.Get<CombatMovementComponent>();
            var i = m.Intent;
            if (m.FollowLook) msg.Buttons |= PlayerButtons.FollowLook;
            if (!m.TankLaneControls) msg.Buttons |= PlayerButtons.LaneControls;
            if (m.CameraRelativeMove) msg.Buttons |= PlayerButtons.CameraRelative;
            msg.MoveX = i.Move.X;
            msg.MoveY = i.Move.Y;
            if (i.Run) msg.Buttons |= PlayerButtons.Run;
            if (i.Duck) msg.Buttons |= PlayerButtons.Duck;
            if (i.Roll) msg.Buttons |= PlayerButtons.Roll;
            if (i.StanceDown) msg.Buttons |= PlayerButtons.StanceDown;
            if (i.Jump) msg.Buttons |= PlayerButtons.Jump;
            if (i.QuickDuck) msg.Buttons |= PlayerButtons.QuickDuck;
            if (i.Backstep) msg.Buttons |= PlayerButtons.Backstep;
            if (i.Dodge < 0) msg.Buttons |= PlayerButtons.DodgeLeft;
            if (i.Dodge > 0) msg.Buttons |= PlayerButtons.DodgeRight;
        }
        if (e.Has<AimComponent>())
        {
            var a = e.Get<AimComponent>();
            msg.AimYaw = a.Yaw;
            msg.AimPitch = a.Pitch;
            if (a.Aiming) msg.Buttons |= PlayerButtons.Aiming;
        }
        if (e.Has<CombatActionComponent>())
        {
            var c = e.Get<CombatActionComponent>().Intent;
            if (c.Attack) msg.Buttons |= PlayerButtons.Attack;
            if (c.AttackHeld) msg.Buttons |= PlayerButtons.AttackHeld;
            if (c.Heavy) msg.Buttons |= PlayerButtons.Heavy;
            if (c.Throw) msg.Buttons |= PlayerButtons.Throw;
            if (c.Block) msg.Buttons |= PlayerButtons.Block;
            if (c.Reload) msg.Buttons |= PlayerButtons.Reload;
            if (c.SwapStep > 0) msg.Buttons |= PlayerButtons.SwapNext;
            if (c.SwapTo is { } slot) msg.SwapTo = (sbyte)Math.Clamp(slot, -1, 100);
        }
        if (e.Has<FirearmComponent>())
        {
            var f = e.Get<FirearmComponent>().Intent;
            if (f.Drawn) msg.Buttons |= PlayerButtons.FirearmDrawn;
            if (f.Trigger) msg.Buttons |= PlayerButtons.Trigger;
            if (f.Pull) msg.Buttons |= PlayerButtons.TriggerPull;
            msg.HandlingStep = f.Step;
        }
        return msg;
    }

    /// <summary>The message starts a firearm step or presses the trigger (the client waits for the server to ack these).</summary>
    public static bool HasHandling(in PlayerInputMessage msg) =>
        msg.HandlingStep != FirearmStep.None || (msg.Buttons & PlayerButtons.TriggerPull) != 0;

    public static void Apply(Entity e, in PlayerInputMessage msg)
    {
        var b = msg.Buttons;
        if (e.Has<CombatMovementComponent>())
        {
            ref var m = ref e.Get<CombatMovementComponent>();
            m.TankLaneControls = (b & PlayerButtons.LaneControls) == 0;
            m.FollowLook = (b & PlayerButtons.FollowLook) != 0;
            m.CameraRelativeMove = (b & PlayerButtons.CameraRelative) != 0;
            ref var i = ref m.Intent;
            i.Move = Vector2.Clamp(new Vector2(Finite(msg.MoveX), Finite(msg.MoveY)), -Vector2.One, Vector2.One);
            i.Run = (b & PlayerButtons.Run) != 0;
            i.Duck = (b & PlayerButtons.Duck) != 0;
            i.Roll = (b & PlayerButtons.Roll) != 0;
            i.StanceDown |= (b & PlayerButtons.StanceDown) != 0;
            i.Jump |= (b & PlayerButtons.Jump) != 0;
            i.QuickDuck |= (b & PlayerButtons.QuickDuck) != 0;
            i.Backstep |= (b & PlayerButtons.Backstep) != 0;
            if ((b & PlayerButtons.DodgeLeft) != 0) i.Dodge = -1;
            if ((b & PlayerButtons.DodgeRight) != 0) i.Dodge = 1;
        }
        if (e.Has<AimComponent>())
        {
            ref var a = ref e.Get<AimComponent>();
            a.Yaw = Finite(msg.AimYaw);
            a.Pitch = Finite(msg.AimPitch);
            a.Aiming = (b & PlayerButtons.Aiming) != 0;
            a.Initialized = true;
        }
        if (e.Has<CombatActionComponent>())
        {
            ref var c = ref e.Get<CombatActionComponent>().Intent;
            c.Attack |= (b & PlayerButtons.Attack) != 0;
            c.AttackHeld = (b & PlayerButtons.AttackHeld) != 0;
            c.Heavy |= (b & PlayerButtons.Heavy) != 0;
            c.Throw |= (b & PlayerButtons.Throw) != 0;
            c.Block = (b & PlayerButtons.Block) != 0;
            c.Reload |= (b & PlayerButtons.Reload) != 0;
            if ((b & PlayerButtons.SwapNext) != 0) c.SwapStep = 1;
            if (msg.SwapTo != sbyte.MinValue) c.SwapTo = msg.SwapTo;
        }
        ApplyFirearm(e, msg);
    }

    private static void ApplyFirearm(Entity e, in PlayerInputMessage msg)
    {
        if (!e.Has<FirearmComponent>()) return;
        ref var f = ref e.Get<FirearmComponent>().Intent;
        f.Drawn = (msg.Buttons & PlayerButtons.FirearmDrawn) != 0;
        f.Trigger = (msg.Buttons & PlayerButtons.Trigger) != 0;
        f.Pull |= (msg.Buttons & PlayerButtons.TriggerPull) != 0; // edge: kept until the next tick consumes it
        if (msg.HandlingStep != FirearmStep.None && Enum.IsDefined(msg.HandlingStep)) f.Step = msg.HandlingStep;
    }

    private static float Finite(float v) => float.IsFinite(v) ? v : 0f;
}
