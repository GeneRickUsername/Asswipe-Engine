using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Furniture;
using Asswipe.Shared.Components.Building;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Gravity;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Furniture;
using Asswipe.Shared.Movement;
using Asswipe.Shared.Systems.Furniture;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Movement;

/// <summary>
/// Keeps a body in the chair it sits in, wherever the chair goes and whichever way up it is (a limp or dead one too, if the chair has a belt), and puts it on its feet beside the
/// chair when it gets up. <see cref="CombatMovementSystem"/> asks it before anything else.
/// </summary>
public sealed class SitMovementSystem : EntitySystem
{
    [Dependency] private GravitySystem _gravity = default!;
    [Dependency] private FloatMovementSystem _floating = default!;
    [Dependency] private SpaceSystem _spaces = default!;

    /// <summary>How high over the feet (m) it looks for walls and the floor beside the chair, and how far off a wall it stands.</summary>
    private const float ProbeHeight = 1.1f, Clearance = 0.3f;
    /// <summary>How far (m) from the seat it stands up.</summary>
    private const float StepOff = 0.7f;
    /// <summary>How much higher or lower (m) than the chair the floor beside it can be.</summary>
    private const float Step = 0.35f;
    /// <summary>A chair that leans more than this (cosine) is one to climb out of.</summary>
    private const float Leans = 0.8f;
    /// <summary>How high over the chair's place (m) the middle of someone who sits is.</summary>
    private const float Middle = 0.75f;
    /// <summary>How far (m) from there the ground can be, how high a body needs it to be clear over that, and how far off it starts to look.</summary>
    private const float Below = 3f, Tall = 1.75f, Off = 0.05f;
    /// <summary>How far (m) someone climbs to get out from under what lies on them, in how many steps, and in how many directions they look.</summary>
    private const float Farthest = 4.2f;
    private const int Rings = 6, Ways = 8;
    /// <summary>How far (m) past the face of a part of the wreck they look on.</summary>
    private const float Squeeze = 0.1f;
    private static readonly Vector3[] Sides = [Vector3.UnitZ, Vector3.UnitX, -Vector3.UnitX, -Vector3.UnitZ];

    /// <summary>One step of a body that sits. False when it doesn't, so that it moves by itself.</summary>
    public bool Sit(Entity body, ref CombatMovementComponent move, ref TransformComponent transform, float dt)
    {
        bool limp = ChairSystem.LimpOrDead(body);
        if (limp && !Chairs.Buckled(body) || !body.Has<SeatedComponent>() || !Chairs.IsChair(body.Get<SeatedComponent>().Chair))
        {
            if (move.Mode != MovementMode.Sit) return false;
            if (!limp && !ClimbOut(body, ref move, ref transform)) StandBeside(body, ref transform);
            // As after a fall, it finds its footing anew.
            move.Mode = MovementMode.Disabled;
            move.CarryVelocity = Vector3.Zero;
            return false;
        }

        ref var seated = ref body.Get<SeatedComponent>();
        var t = seated.Chair.Get<TransformComponent>();
        var chair = seated.Chair.Get<ChairComponent>();
        var place = Chairs.Place(t, chair);
        var back = Quaternion.Inverse(t.Rotation);
        if (move.Mode != MovementMode.Sit)
        {
            Enter(ref move);
            seated.Time = 0f;
            seated.From = Vector3.Transform((transform.Position - place).ToFloat(), back);
            seated.FromTurn = Quaternion.Normalize(back * transform.Rotation);
        }
        seated.Time += dt;
        float down = Math.Clamp(seated.Time / MathF.Max(0.01f, chair.SitTime), 0f, 1f);
        down = down * down * (3f - 2f * down);

        var at = place + Vector3.Transform(seated.From * (1f - down), t.Rotation).ToDouble();
        var stance = Quaternion.Normalize(t.Rotation * Quaternion.Slerp(seated.FromTurn, Quaternion.Identity, down));
        var turn = Quaternion.Normalize(stance * Quaternion.Inverse(transform.Rotation));
        // Where it looks turns with it.
        if (new Vector3(turn.X, turn.Y, turn.Z).Length() < 1e-5f) turn = Quaternion.Identity;
        _gravity.Turn(body, ref move, ref transform, at, turn, 0f);
        MovementManeuvers.StepCrouch(ref move, default, dt);
        if (body.Has<BodyUpComponent>()) (body.Get<BodyUpComponent>().Held, body.Get<BodyUpComponent>().Drift) = (false, Vector3.Zero);
        move.Velocity = move.PendingHitVelocity = Vector3.Zero;
        move.Intent.Jump = false;
        return true;
    }

    private static void Enter(ref CombatMovementComponent move)
    {
        move.Mode = MovementMode.Sit;
        move.Grounded = false;
        move.Maneuver = Maneuver.None;
        move.FallTime = 0f;
        MovementManeuvers.DropGetUp(ref move);
        move.SquaredUp = move.HasGroundPush = move.HoldFacing = false;
        move.Tilt = Vector2.Zero;
    }

    /// <summary>
    /// Out of a chair that lies on its side or upside down: upright onto the nearest ground with room to stand, such as beside a car
    /// that has turned over. False when the chair stands, or nothing pulls.
    /// </summary>
    private bool ClimbOut(Entity body, ref CombatMovementComponent move, ref TransformComponent transform)
    {
        Vector3 was = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, transform.Rotation));
        var middle = transform.Position + (was * Middle).ToDouble();
        if (_floating.Weightless(body, middle)) return false;
        Vector3 up = _gravity.UpAt(middle);
        if (Vector3.Dot(was, up) > Leans) return false;

        var feet = Room(middle, up, transform.Rotation, crawls: false) ?? Room(middle, up, transform.Rotation, crawls: true);
        // Nowhere to go, at least it is on the ground and not in it.
        if (feet == null) feet = Core.WorldQuery.RaycastWorld(middle, -up, Below, out var under) ? middle - (up * under.Distance).ToDouble() : middle;
        var turn = Upright.Toward(was, up, Vector3.Transform(Vector3.UnitX, transform.Rotation), MathF.PI);
        _gravity.Turn(body, ref move, ref transform, feet.Value, turn, 0f);
        return true;
    }

    /// <summary>The nearest place to stand that nothing solid is before, off the wreck and off furniture.</summary>
    /// <param name="crawls">Out through gaps of the wreck and past furniture too, for someone shut in by them. Never through a wall or the ground.</param>
    private Vector3D<double>? Room(Vector3D<double> middle, Vector3 up, Quaternion turned, bool crawls)
    {
        Vector3 ahead = Upright.Level(Vector3.Transform(Vector3.UnitZ, turned), up);
        ahead = ahead.Length() > 0.1f ? Vector3.Normalize(ahead) : Vector3.Normalize(Upright.Level(Vector3.Transform(Vector3.UnitX, turned), up));
        for (int ring = 1; ring <= Rings; ring++)
        for (int i = 0; i < Ways; i++)
        {
            Vector3 way = Vector3.Transform(ahead, Quaternion.CreateFromAxisAngle(up, MathF.Tau * i / Ways));
            float far = Farthest * ring / Rings;
            if (!Open(middle, way, far + Clearance, up, crawls)) continue;
            if (!Core.WorldQuery.RaycastWorld(middle + (way * far).ToDouble(), -up, Below, out var ground) || Vector3.Dot(ground.Normal, up) < 0.5f) continue;
            var feet = middle + (way * far - up * ground.Distance).ToDouble();
            if (!Climbed(ground.Surface, up) && Fits(feet, up, way)) return feet;
        }
        return null;
    }

    private bool Open(Vector3D<double> from, Vector3 way, float far, Vector3 up, bool crawls)
    {
        for (float at = 0f; at < far;)
        {
            if (!Core.WorldQuery.RaycastWorld(from + (way * at).ToDouble(), way, far - at, out var hit)) return true;
            if (!crawls || !Climbed(hit.Surface, up)) return false;
            at += hit.Distance + Squeeze;
        }
        return true;
    }

    /// <summary>It is furniture, a car, or blocks that have turned over, such as a car that is parked.</summary>
    private bool Climbed(Entity surface, Vector3 up) => surface != Entity.Null && surface.IsAlive() &&
        (surface.Has<ChairComponent>() || surface.Has<MachineComponent>() ||
         surface.Has<Asswipe.Shared.Components.Craft.HullCageComponent>() && Vector3.Dot(Vector3.Transform(Vector3.UnitY, surface.Get<TransformComponent>().Rotation), up) < Leans ||
         _spaces.EntityOf(_spaces.SlotOf(surface)) is var space && space != Entity.Null && space.Has<CarComponent>());

    private bool Fits(Vector3D<double> feet, Vector3 up, Vector3 way)
    {
        Vector3 aside = Vector3.Cross(up, way);
        foreach (var edge in new[] { Vector3.Zero, way, -way, aside, -aside })
            if (Core.WorldQuery.RaycastWorld(feet + (edge * Clearance + up * (Step + Off)).ToDouble(), up, Tall - Step - Off, out _)) return false;
        return !Core.WorldQuery.RaycastWorld(feet + (up * Off).ToDouble(), up, Tall - Off, out _);
    }

    /// <summary>In front of the chair, or at another side of it when there is a wall or no floor there.</summary>
    private void StandBeside(Entity body, ref TransformComponent transform)
    {
        Vector3 up = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, transform.Rotation));
        var chest = transform.Position + (up * ProbeHeight).ToDouble();
        bool floats = _floating.Weightless(body, chest);
        foreach (var side in Sides)
        {
            Vector3 way = Vector3.Transform(side, transform.Rotation);
            if (Core.WorldQuery.RaycastWorld(chest, way, StepOff + Clearance, out _)) continue;
            var there = chest + (way * StepOff).ToDouble();
            float drop = ProbeHeight;
            if (Core.WorldQuery.RaycastWorld(there, -up, ProbeHeight + Step, out var floor)) drop = floor.Distance;
            else if (!floats) continue;
            if (drop < ProbeHeight - Step) continue;
            transform.Position = there - (up * drop).ToDouble();
            return;
        }
    }
}
