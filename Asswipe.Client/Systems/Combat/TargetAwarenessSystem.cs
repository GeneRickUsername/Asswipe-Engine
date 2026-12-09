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
    private readonly List<(Entity E, Vector3D<double> Pos, Vector3 Up, Vector3 Facing, bool Alive)> _all = new();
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
            _all.Add((e, t.Position, up, facing, !Disabled(e)));
        });
        LastTargets.Clear();

        foreach (var me in _all)
        {
            ref var move = ref me.E.Get<CombatMovementComponent>();
            move.HasLookTarget = false;
            move.HasFaceTarget = false;
            if (!me.Alive) continue;
            float cosArc = MathF.Cos(LookArc * MathF.PI / 180f);
            Entity look = Entity.Null, face = Entity.Null;
            float bestLook = float.MaxValue, bestFace = float.MaxValue;
            Vector3D<double> lookAt = default, faceAt = default;
            foreach (var other in _all)
            {
                if (other.E == me.E || !other.Alive) continue;
                Vector3 to = (other.Pos - me.Pos).ToFloat();
                to -= me.Up * Vector3.Dot(to, me.Up);
                float d = to.Length();
                if (d < 1e-3f) continue;
                if (d <= move.FaceTargetRange && d < bestFace) { bestFace = d; face = other.E; faceAt = other.Pos; }
                if (d <= move.LookTargetRange && d < bestLook && Vector3.Dot(to / d, me.Facing) >= cosArc)
                {
                    bestLook = d; look = other.E;
                    lookAt = HeadOf(other.E, other.Pos, other.Up);
                }
            }
            if (look != Entity.Null) { move.HasLookTarget = true; move.LookTarget = lookAt; }
            if (face != Entity.Null) { move.HasFaceTarget = true; move.FaceTarget = faceAt; }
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

    private static bool Disabled(Entity e)
    {
        if (e.Has<DeadComponent>()) return true;
        if (e.Has<RagdollComponent>() && e.Get<RagdollComponent>().Mode is RagdollMode.Active or RagdollMode.Limp) return true;
        if (e.Has<HitReactionComponent>() && (e.Get<HitReactionComponent>().Dead || e.Get<HitReactionComponent>().Dying)) return true;
        return false;
    }
}
