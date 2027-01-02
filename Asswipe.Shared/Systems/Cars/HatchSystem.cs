using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Furniture;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Interaction;
using Asswipe.Shared.Systems.Furniture;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Cars;

/// <summary>
/// Drives interactive vehicle & bunker hatches (<see cref="HatchComponent"/>):
/// Alt-click to open/close, guided entry/exit bypassing tight capsule collisions, and turned-out cupola mode.
/// </summary>
public sealed class HatchSystem : EntitySystem
{
    [Dependency] private ChairSystem _chairs = default!;

    private static readonly QueryDescription Hatches = new QueryDescription().WithAll<HatchComponent, TransformComponent>();
    private static readonly QueryDescription Doors = new QueryDescription().WithAll<HingedDoorComponent, TransformComponent>();
    private static readonly QueryDescription ChairsQuery = new QueryDescription().WithAll<ChairComponent, TransformComponent>();

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -68;

    /// <summary>Returns true when the hatch is closed and maintaining an airtight &amp; ballistic seal.</summary>
    public static bool IsSealed(Entity hatch) =>
        hatch.IsAlive() && hatch.Has<HatchComponent>() && hatch.Get<HatchComponent>().OpenProgress < 0.05f;

    /// <summary>Returns true when the actor is positioned on the inside of the hatch (or seated inside the vehicle).</summary>
    public static bool IsActorInside(Entity hatchEntity, in HatchComponent hatch, Entity actor)
    {
        if (!hatchEntity.Has<TransformComponent>() || !actor.IsAlive() || !actor.Has<TransformComponent>()) return false;
        if (actor.Has<SeatedComponent>()) return true;
        var ht = hatchEntity.Get<TransformComponent>();
        var actorPos = actor.Get<TransformComponent>().Position;
        var outWorld = ToWorld(ht, hatch.OutsidePoint);
        var inWorld = ToWorld(ht, hatch.InsidePoint);
        return (actorPos - inWorld).LengthSquared < (actorPos - outWorld).LengthSquared;
    }

    /// <summary>Rotates a hatch's interior dogging/lock wheel (only effective from inside when closed).</summary>
    public static bool SpinLockWheel(ref HatchComponent hatch, float delta)
    {
        if (!hatch.HasLockWheel || hatch.OpenProgress > 0.08f) return false;
        hatch.LockWheelProgress = Math.Clamp(hatch.LockWheelProgress + delta, 0f, 1f);
        hatch.Locked = hatch.LockWheelProgress >= 0.5f;
        return true;
    }

    /// <summary>How much faster than <see cref="HatchComponent.OpenSpeed"/> a lid starts, to get all the way while it slows down.</summary>
    private const float Push = 1.6f;

    /// <summary>Gives a lid a push that opens it, or shuts it.</summary>
    public static void Swing(ref HatchComponent hatch, bool open)
    {
        if (hatch.Locked) return;
        (hatch.IsOpen, hatch.ManualDrag, hatch.HingeVelocity) = (open, false, hatch.OpenSpeed * (open ? Push : -Push));
    }

    /// <summary>The hatch whose lid, or whose opening if it is open, a line from the eye goes through first.</summary>
    public static Entity UnderCursor(Arch.Core.World world, Vector3D<double> origin, Vector3 dir, float reach, out float distance)
    {
        Entity found = Entity.Null;
        float nearest = reach;
        world.Query(in Hatches, (Entity e, ref HatchComponent hatch, ref TransformComponent t) =>
        {
            var half = Vector3.Max(hatch.LidSize * 0.5f, new Vector3(0.05f));
            if (Asswipe.Shared.Maps.MapMath.RayBox(Vector3.Zero, dir, (t.Position - origin).ToFloat(), t.Rotation, half, nearest, out float far, out _) && far <= nearest) (found, nearest) = (e, far);
        });
        distance = nearest;
        return found;
    }

    /// <summary>Applies 1D manual hinge drag to a hatch (blocked if dogged/locked from the inside).</summary>
    public static bool DragHatch(ref HatchComponent hatch, float delta, float dt)
    {
        if (hatch.Locked) { hatch.OpenProgress = 0f; hatch.HingeVelocity = 0f; return false; }
        hatch.ManualDrag = true;
        float next = Math.Clamp(hatch.OpenProgress + delta, 0f, 1f);
        hatch.HingeVelocity = dt > 1e-4f ? (next - hatch.OpenProgress) / dt : 0f;
        hatch.OpenProgress = next;
        hatch.IsOpen = hatch.OpenProgress > 0.15f;
        return true;
    }

    /// <summary>Applies 1D manual hinge drag to a hinged door (blocked if locked).</summary>
    public static bool DragDoor(ref HingedDoorComponent door, float delta, float dt)
    {
        if (door.Locked) { door.OpenProgress = 0f; door.HingeVelocity = 0f; return false; }
        door.ManualDrag = true;
        float next = Math.Clamp(door.OpenProgress + delta, 0f, 1f);
        door.HingeVelocity = dt > 1e-4f ? (next - door.OpenProgress) / dt : 0f;
        door.OpenProgress = next;
        return true;
    }

    /// <summary>Effective ballistic armor thickness in mm (full thickness when closed, 0 when open).</summary>
    public static float EffectiveArmorMm(Entity hatch) =>
        IsSealed(hatch) ? hatch.Get<HatchComponent>().ArmorThicknessMm : 0f;

    [Event]
    public void OnAltClick(Entity<HatchComponent> entity, ref AltClickEvent ev)
    {
        if (ev.Handled) return;
        ref var hatch = ref entity.Comp;
        if (!entity.Owner.Has<TransformComponent>() || !ev.Actor.IsAlive() || !ev.Actor.Has<TransformComponent>())
            return;

        var ht = entity.Owner.Get<TransformComponent>();
        var actorPos = ev.Actor.Get<TransformComponent>().Position;
        var outWorld = ToWorld(ht, hatch.OutsidePoint);
        var inWorld = ToWorld(ht, hatch.InsidePoint);
        bool actorInside = (actorPos - inWorld).LengthSquared < (actorPos - outWorld).LengthSquared
                           || ev.Actor.Has<SeatedComponent>();

        if (!ev.Click)
        {
            ev.Handled = true;
            if (hatch.Locked && !actorInside)
            {
                ev.Result = "Hatch locked";
                return;
            }
            if (!hatch.IsOpen)
                ev.Result = hatch.IsDoor ? "Alt-click: Open door" : "Alt-click: Open hatch";
            else if (hatch.IsDoor)
                ev.Result = "Alt-click: Shut door";
            else if (actorInside)
                ev.Result = ev.Actor.Has<SeatedComponent>() && hatch.SupportsTurnedOut
                    ? (hatch.TurnedOut ? "Alt-click: Button up / Close hatch" : "Alt-click: Turn out / Exit hatch")
                    : "Alt-click: Climb out hatch";
            else
                ev.Result = "Alt-click: Climb into hatch";
            return;
        }

        ev.Handled = true;

        // Closed -> Open
        if (!hatch.IsOpen)
        {
            if (hatch.Locked && !actorInside)
            {
                ev.Result = "Hatch is locked from inside.";
                return;
            }
            Swing(ref hatch, open: true);
            DirtyReliable<HatchComponent>(entity.Owner);
            ev.Result = "Hatch opened.";
            return;
        }

        if (hatch.IsDoor)
        {
            Swing(ref hatch, open: false);
            DirtyReliable<HatchComponent>(entity.Owner);
            ev.Result = "Door shut.";
            return;
        }

        // Open + actor is outside -> guided climb in (bypassing capsule snag)
        if (!actorInside)
        {
            Entity seat = FindNearestFreeChair(inWorld, 2.4);
            MoveActorGuided(ev.Actor, inWorld);
            if (seat != Entity.Null)
            {
                string? err = _chairs.Sit(ev.Actor, seat, slack: 2.5f);
                ev.Result = err == null ? "Entered hatch & took seat." : "Climbed through hatch.";
            }
            else
            {
                ev.Result = "Climbed through hatch.";
            }
            return;
        }

        // Open + actor is seated inside -> toggle turned-out cupola or exit
        if (ev.Actor.Has<SeatedComponent>())
        {
            if (hatch.SupportsTurnedOut && !hatch.TurnedOut)
            {
                hatch.TurnedOut = true;
                DirtyReliable<HatchComponent>(entity.Owner);
                ev.Result = "Turned out in cupola.";
                return;
            }
            if (hatch.TurnedOut)
            {
                hatch.TurnedOut = false;
                hatch.IsOpen = false;
                DirtyReliable<HatchComponent>(entity.Owner);
                ev.Result = "Buttoned up & sealed hatch.";
                return;
            }
            _chairs.GetUp(ev.Actor);
            MoveActorGuided(ev.Actor, outWorld);
            ev.Result = "Climbed out of hatch.";
            return;
        }

        // Open + actor is standing inside -> climb out onto outside point
        MoveActorGuided(ev.Actor, outWorld);
        ev.Result = "Climbed out of hatch.";
    }

    public override void Update(float deltaTime)
    {
        if (deltaTime <= 0f) return;
        float dt = deltaTime;
        Core.World.Query(in Hatches, (Entity e, ref HatchComponent hatch, ref TransformComponent t) =>
        {
            if (hatch.HasLockWheel) hatch.Locked = hatch.LockWheelProgress >= 0.5f;
            if (hatch.Locked)
            {
                hatch.IsOpen = false;
                hatch.OpenProgress = 0f;
                hatch.HingeVelocity = 0f;
                return;
            }
            if (hatch.ManualDrag) return;
            if (MathF.Abs(hatch.HingeVelocity) > 0.02f)
            {
                hatch.OpenProgress = Math.Clamp(hatch.OpenProgress + hatch.HingeVelocity * dt, 0f, 1f);
                hatch.HingeVelocity *= MathF.Exp(-4.5f * dt);
                if (hatch.OpenProgress is <= 0f or >= 1f) hatch.HingeVelocity = 0f;
                hatch.IsOpen = hatch.OpenProgress > 0.15f;
            }
            else if (hatch.OpenProgress < 0.06f && !hatch.IsOpen)
            {
                hatch.OpenProgress = MathF.Max(0f, hatch.OpenProgress - 2.5f * dt);
            }
        });

        Core.World.Query(in Doors, (Entity e, ref HingedDoorComponent door, ref TransformComponent t) =>
        {
            if (door.HasLockWheel) door.Locked = door.LockWheelProgress >= 0.5f;
            if (door.Locked)
            {
                door.OpenProgress = 0f;
                door.HingeVelocity = 0f;
                return;
            }
            if (door.ManualDrag) return;
            if (MathF.Abs(door.HingeVelocity) > 0.02f)
            {
                door.OpenProgress = Math.Clamp(door.OpenProgress + door.HingeVelocity * dt, 0f, 1f);
                door.HingeVelocity *= MathF.Exp(-4.0f * dt);
                if (door.OpenProgress is <= 0f or >= 1f) door.HingeVelocity = 0f;
            }
        });
    }

    private Entity FindNearestFreeChair(Vector3D<double> center, double maxRadius)
    {
        Entity best = Entity.Null;
        double bestSq = maxRadius * maxRadius;
        Core.World.Query(in ChairsQuery, (Entity chair, ref ChairComponent _, ref TransformComponent ct) =>
        {
            double dSq = (ct.Position - center).LengthSquared;
            if (dSq < bestSq && _chairs.Sitter(chair) == Entity.Null)
            {
                bestSq = dSq;
                best = chair;
            }
        });
        return best;
    }

    private static void MoveActorGuided(Entity actor, Vector3D<double> destination)
    {
        ref var t = ref actor.Get<TransformComponent>();
        t.Position = destination;
        t.WorldMatrix = t.LocalMatrix;
        if (actor.Has<CombatMovementComponent>())
        {
            ref var cm = ref actor.Get<CombatMovementComponent>();
            cm.Velocity = Vector3.Zero;
        }
    }

    private static Vector3D<double> ToWorld(in TransformComponent parent, Vector3 local) =>
        parent.Position + Vector3.Transform(local, parent.Rotation).ToDouble();
}
