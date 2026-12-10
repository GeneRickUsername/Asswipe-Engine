using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Close-quarters awareness for every character (<see cref="CombatMovementComponent"/>): the nearest other living
/// character within <see cref="CombatMovementComponent.LookTargetRange"/> in front becomes the look target, and the head
/// turns to face that character's head (ProceduralLocomotion's head look). Within
/// <see cref="CombatMovementComponent.FaceTargetRange"/> (any direction) the whole body turns to face them: a target override
/// on the facing (CombatMovementSystem), while the keys still move the body as before, so it circles and backs off
/// facing them. Runs before the movement (Main, -74).
/// </summary>
public sealed class TargetAwarenessSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -74;

    /// <summary>Half-angle of the head's field of view for picking a look target (degrees from the facing).</summary>
    public float LookArc = 110f;
    /// <summary>Eye height above a character's feet (m), where the look aims when no head bone is found.</summary>
    public float EyeHeight = 1.62f;

    private readonly QueryDescription _characters = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>();
    private readonly List<(Entity E, Vector3D<double> Pos, Vector3 Up, Vector3 Facing, bool Alive, bool Living)> _all = new();
    private readonly Dictionary<Entity, Entity> _heads = new();
    private readonly Dictionary<string, Entity> _scratch = new(StringComparer.Ordinal);

    /// <summary>Last look and face target per character (tests, debug).</summary>
    public readonly Dictionary<Entity, (Entity Look, Entity Face)> LastTargets = new();

    public override void Update(float deltaTime)
    {
        _all.Clear();
        Core.World.Query(in _characters, (Entity e, ref TransformComponent t) =>
        {
            Vector3 up = Vector3.Transform(Vector3.UnitY, t.Rotation);
            Vector3 facing = Vector3.Transform(Vector3.UnitZ, t.Rotation);
            // A living body that is down (ragdolled) is still a target, where its body lies (not where it fell from).
            var at = t.Position;
            if (e.Has<RagdollComponent>() && e.Get<RagdollComponent>() is { HasRootBody: true } r && r.Mode is RagdollMode.Active or RagdollMode.Limp)
                at = r.RootBodyPosition;
            _all.Add((e, at, up, facing, !Disabled(e), !Dead(e)));
        });
        LastTargets.Clear();

        foreach (var me in _all)
        {
            ref var move = ref me.E.Get<CombatMovementComponent>();
            move.HasLookTarget = false;
            move.HasFaceTarget = false;
            move.FaceTargetDown = false;
            // Only while it can fight: not down, dying, or on its way up off the floor.
            if (!me.Alive || move.GettingUp) continue;
            float cosArc = MathF.Cos(LookArc * MathF.PI / 180f);
            Entity look = Entity.Null, face = Entity.Null;
            float bestLook = float.MaxValue, bestFace = float.MaxValue;
            Vector3D<double> lookAt = default, faceAt = default;
            bool faceDown = false;
            foreach (var other in _all)
            {
                if (other.E == me.E || !other.Living) continue;
                Vector3 to = (other.Pos - me.Pos).ToFloat();
                to -= me.Up * Vector3.Dot(to, me.Up);
                float d = to.Length();
                if (d < 1e-3f) continue;
                if (d <= move.FaceTargetRange && d < bestFace) { bestFace = d; face = other.E; faceAt = other.Pos; faceDown = !other.Alive; }
                if (d <= move.LookTargetRange && d < bestLook && Vector3.Dot(to / d, me.Facing) >= cosArc)
                {
                    bestLook = d; look = other.E;
                    lookAt = HeadOf(other.E, other.Pos, other.Up);
                }
            }
            if (look != Entity.Null) { move.HasLookTarget = true; move.LookTarget = lookAt; }
            if (face != Entity.Null) { move.HasFaceTarget = true; move.FaceTarget = faceAt; move.FaceTargetDown = faceDown; move.FaceTargetEntity = face; }
            if (look != Entity.Null || face != Entity.Null) LastTargets[me.E] = (look, face);
        }
        if (_heads.Count > 256) _heads.Clear();
    }

    /// <summary>The character's head bone (world), else its eye height above the feet.</summary>
    private Vector3D<double> HeadOf(Entity e, Vector3D<double> pos, Vector3 up)
    {
        if (!_heads.TryGetValue(e, out var head) || !SkeletonHierarchy.IsAlive(head))
        {
            _scratch.Clear();
            SkeletonHierarchy.BuildBoneNameMap(e, _scratch);
            head = _scratch.TryGetValue("head", out var h) ? h : Entity.Null;
            _heads[e] = head;
        }
        return head != Entity.Null && SkeletonHierarchy.IsAlive(head)
            ? SkeletonHierarchy.ComputeWorldMatrix(head).GetTranslation()
            : pos + (up * EyeHeight).ToDouble();
    }

    /// <summary>Dead or dying: no longer anyone's target.</summary>
    public static bool Dead(Entity e) =>
        e.Has<DeadComponent>() || (e.Has<HitReactionComponent>() && (e.Get<HitReactionComponent>().Dead || e.Get<HitReactionComponent>().Dying));

    /// <summary>A living character lying in its ragdoll (knocked down, out cold).</summary>
    public static bool IsDown(Entity e) =>
        !Dead(e) && e.Has<RagdollComponent>() && e.Get<RagdollComponent>().Mode is RagdollMode.Active or RagdollMode.Limp;

    private static bool Disabled(Entity e)
    {
        if (e.Has<DeadComponent>()) return true;
        if (e.Has<RagdollComponent>() && e.Get<RagdollComponent>().Mode is RagdollMode.Active or RagdollMode.Limp) return true;
        if (e.Has<HitReactionComponent>() && (e.Get<HitReactionComponent>().Dead || e.Get<HitReactionComponent>().Dying)) return true;
        return false;
    }
}
