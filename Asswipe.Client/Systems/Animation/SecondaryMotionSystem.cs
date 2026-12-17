using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// Per-bone softness (<see cref="SecondaryMotionComponent"/>): the last layer of the pose. Runs after the IK solve
/// (PostPhysics 0) and before the ragdoll writeback (10) and skinning (100). Each soft bone's tip is a point mass on a
/// spring (frequency from its softness, under-damped) pulled toward where the final pose puts the tip; the bone then turns
/// to point at it. The target is taken from the already-softened parent, so the arms trail the body as one chain and
/// still follow the chest look, the tilt and the keys exactly at rest. Fades out under the ragdoll; a hand that a layer
/// claimed for IK (a grip, a clutch, a ledge) stays where the solver put it.
/// </summary>
public sealed class SecondaryMotionSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 5;

    private readonly QueryDescription _query = new QueryDescription().WithAll<SecondaryMotionComponent, SkeletonComponent, TransformComponent>();
    private readonly List<Entity> _rigs = new();
    private readonly Dictionary<string, Entity> _names = new(StringComparer.Ordinal);
    private readonly List<Entity> _subtree = new();
    private readonly HashSet<Entity> _claimed = new();

    private sealed class RigState
    {
        public Entity SkeletonRoot;
        public readonly List<(Entity Bone, Vector3 Tip, float Softness)> Bones = new();
        public Vector3[] Position = Array.Empty<Vector3>();
        public Vector3[] Velocity = Array.Empty<Vector3>();
        public bool Primed;
        /// <summary>Rig's world matrix last frame (the springs are carried along by the character's own travel).</summary>
        public Matrix4X4<double> PrevFrame;
        /// <summary>0..1: how much the combat tension is on (eased).</summary>
        public float Tension;
    }

    /// <summary>Share of the softness left while fighting (striking, guarding, squared up in the stance, defending).</summary>
    public float CombatSoftness = 0f;

    private static bool Fighting(Entity rig)
    {
        if (rig.Has<Asswipe.Shared.Components.Movement.CombatMovementComponent>() && rig.Get<Asswipe.Shared.Components.Movement.CombatMovementComponent>().SquaredUp)
            return true;
        if (!rig.Has<Asswipe.Shared.Components.Combat.CombatActionComponent>()) return false;
        ref readonly var a = ref rig.Get<Asswipe.Shared.Components.Combat.CombatActionComponent>();
        return a.State != Asswipe.Shared.Components.Combat.CombatActionState.Idle || a.Blocking
            || a.Defense != Asswipe.Shared.Components.Combat.AutoDefense.None;
    }

    private readonly Dictionary<Entity, RigState> _states = new();

    /// <summary>Last angle (degrees) each soft bone trailed its animated direction by (tests, debug).</summary>
    public readonly RigMap<(Entity Rig, string Bone), float> LastLag = new(k => k.Rig);

    /// <summary>The spring of every soft bone this frame (debug overlay's <c>springs</c> layer, tests): where the pose puts the
    /// tip (<c>Target</c>), where the spring has it (<c>Tip</c>), the bone's head, and its speed (m/s). Rebuilt every update.</summary>
    public readonly List<(Entity Rig, int Index, Vector3 Head, Vector3 Target, Vector3 Tip, float Speed)> DebugSprings = new();

    public override void Update(float deltaTime)
    {
        DebugSprings.Clear();
        if (!(deltaTime > 0f) || !float.IsFinite(deltaTime)) return;
        float dt = MathF.Min(deltaTime, 1f / 30f);

        _rigs.Clear();
        Core.World.Query(in _query, (Entity rig) => _rigs.Add(rig));
        foreach (var rig in _rigs)
            if (SkeletonHierarchy.IsAlive(rig)) Step(rig, dt);

        if (_states.Count > 0)
        {
            List<Entity>? dead = null;
            foreach (var rig in _states.Keys)
                if (!SkeletonHierarchy.IsAlive(rig) || !rig.Has<SecondaryMotionComponent>()) (dead ??= new()).Add(rig);
            if (dead != null) foreach (var rig in dead) _states.Remove(rig);
        }
    }

    private void Step(Entity rig, float dt)
    {
        ref var settings = ref rig.Get<SecondaryMotionComponent>();
        var state = GetState(rig, settings);
        if (state == null || state.Bones.Count == 0) return;

        float weight = Math.Clamp(settings.Weight, 0f, 1f);
        if (rig.Has<RagdollComponent>()) weight *= 1f - Math.Clamp(rig.Get<RagdollComponent>().PhysicsWeight, 0f, 1f);
        // Fighting, the limbs are held with intent: a strike, a guard, the stance or a defence takes most of the softness out,
        // so the arms don't trail and wobble behind the moves (or flop when two fighters are close).
        float tense = Fighting(rig) ? 1f : 0f;
        state.Tension += (tense - state.Tension) * (1f - MathF.Exp(-dt * (tense > state.Tension ? 20f : 3f)));
        weight *= 1f - (1f - CombatSoftness) * state.Tension;
        if (weight <= 0.001f) { state.Primed = false; return; }

        CollectClaimedBones(rig);
        float maxAngle = Math.Clamp(settings.MaxAngle, 0f, 170f) * MathF.PI / 180f;
        float zeta = Math.Clamp(settings.DampingRatio, 0.05f, 2f);
        bool changed = false;

        // Carry the springs along with the character, so only the animation (and a little of the travel) moves them.
        Matrix4X4<double> frame = SkeletonHierarchy.ComputeWorldMatrix(rig);
        float carry = 1f - Math.Clamp(settings.Inertia, 0f, 1f);
        if (state.Primed && carry > 0f && SkeletonHierarchy.IsFinite(frame) && Matrix4X4.Invert(state.PrevFrame, out var prevInv))
        {
            Matrix4X4<double> delta = prevInv * frame;
            Quaternion turn = Quaternion.CreateFromRotationMatrix(new Matrix4x4(
                (float)delta.M11, (float)delta.M12, (float)delta.M13, 0f,
                (float)delta.M21, (float)delta.M22, (float)delta.M23, 0f,
                (float)delta.M31, (float)delta.M32, (float)delta.M33, 0f,
                0f, 0f, 0f, 1f));
            turn = Quaternion.Slerp(Quaternion.Identity, SafeNormalize(turn), carry);
            for (int i = 0; i < state.Bones.Count; i++)
            {
                var pos = state.Position[i];
                var moved = Vector3D.Transform(new Vector3D<double>(pos.X, pos.Y, pos.Z), delta);
                state.Position[i] = Vector3.Lerp(pos, new Vector3((float)moved.X, (float)moved.Y, (float)moved.Z), carry);
                state.Velocity[i] = Vector3.Transform(state.Velocity[i], turn);
            }
        }
        state.PrevFrame = frame;

        for (int i = 0; i < state.Bones.Count; i++)
        {
            var (bone, tipLocal, softness) = state.Bones[i];
            if (!SkeletonHierarchy.IsAlive(bone)) continue;

            ref var tr = ref bone.Get<TransformComponent>();
            Quaternion local = SafeNormalize(tr.Rotation);
            Quaternion world = WorldRotation(bone);
            Matrix4X4<double> m = SkeletonHierarchy.ComputeWorldMatrix(bone);
            if (!SkeletonHierarchy.IsFinite(m)) continue;
            Vector3 head = m.GetTranslation().ToFloat();
            Vector3D<double> tipD = Vector3D.Transform(new Vector3D<double>(tipLocal.X, tipLocal.Y, tipLocal.Z), m);
            Vector3 target = new((float)tipD.X, (float)tipD.Y, (float)tipD.Z);

            // Teleports, spawns and the first frame start at rest on the pose.
            if (!state.Primed || !IsFinite(state.Position[i]) || Vector3.DistanceSquared(state.Position[i], target) > 1f)
            {
                state.Position[i] = target;
                state.Velocity[i] = Vector3.Zero;
            }

            float s = Math.Clamp(softness * weight, 0f, 1f);
            if (s <= 0.001f || _claimed.Contains(bone))
            {
                state.Position[i] = target;
                state.Velocity[i] = Vector3.Zero;
                LastLag[(rig, bone.Get<BoneComponent>().BoneName)] = 0f;
                continue;
            }

            // Spring toward the animated tip, implicit Euler (stable at any frame rate, even a stiff spring at 30 fps).
            float freq = settings.StiffFrequency + (settings.SoftFrequency - settings.StiffFrequency) * s;
            float w = 2f * MathF.PI * MathF.Max(0.1f, freq);
            Vector3 x = state.Position[i] - target;
            Vector3 v = state.Velocity[i];
            v = (v - w * w * dt * x) / (1f + 2f * zeta * w * dt + w * w * dt * dt);
            x += v * dt;

            // Keep the tip on the bone's sphere, within the largest lag.
            Vector3 animDir = target - head;
            float len = animDir.Length();
            if (len < 1e-4f) continue;
            animDir /= len;
            Vector3 simDir = x + target - head;
            if (simDir.LengthSquared() < 1e-8f) simDir = animDir;
            simDir = Vector3.Normalize(simDir);
            float angle = MathF.Acos(Math.Clamp(Vector3.Dot(animDir, simDir), -1f, 1f));
            if (angle > maxAngle && angle > 1e-5f)
            {
                Vector3 axis = Vector3.Cross(animDir, simDir);
                if (axis.LengthSquared() > 1e-10f)
                    simDir = Vector3.Transform(animDir, Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), maxAngle));
                angle = maxAngle;
                // Lose the speed pushing further out.
                Vector3 outward = simDir - animDir;
                if (outward.LengthSquared() > 1e-8f)
                {
                    outward = Vector3.Normalize(outward);
                    float vo = Vector3.Dot(v, outward);
                    if (vo > 0f) v -= outward * vo;
                }
            }
            Vector3 simTip = head + simDir * len;
            state.Position[i] = simTip;
            state.Velocity[i] = v;
            LastLag[(rig, bone.Get<BoneComponent>().BoneName)] = angle * 180f / MathF.PI;
            DebugSprings.Add((rig, i, head, target, simTip, v.Length()));

            if (angle < 1e-5f) continue;
            // World swing D, then back into the bone's local frame: W' = D W, L' = P^-1 D P L with P = W L^-1.
            Quaternion d = FromTo(animDir, simDir);
            Quaternion parent = SafeNormalize(world * Quaternion.Inverse(local));
            tr.Rotation = SafeNormalize(Quaternion.Inverse(parent) * d * parent * local);
            changed = true;
        }

        state.Primed = true;
        if (!changed) return;
        Matrix4X4<double> parentWorld = SkeletonHierarchy.TryGetParent(rig, out Entity p)
            ? SkeletonHierarchy.ComputeWorldMatrix(p)
            : Matrix4X4<double>.Identity;
        SkeletonHierarchy.PropagateWorldMatrices(rig, parentWorld);
    }

    /// <summary>Bones of chains a layer claimed this frame (the solver owns them).</summary>
    private void CollectClaimedBones(Entity rig)
    {
        _claimed.Clear();
        if (!rig.Has<FabrikChainSourceComponent>()) return;
        var chains = rig.Get<FabrikChainSourceComponent>().Chains;
        if (chains == null) return;
        foreach (var c in chains)
        {
            if (c.EffectiveLock > 0.5f || c.ResolvedEntities == null) continue;
            // Only the limb itself: the first bone of an arm chain is the chest, which the soft arms hang from.
            for (int k = 1; k < c.ResolvedEntities.Count; k++) _claimed.Add(c.ResolvedEntities[k]);
        }
    }

    private RigState? GetState(Entity rig, in SecondaryMotionComponent settings)
    {
        Entity skeletonRoot = rig.Get<SkeletonComponent>().RootBone;
        if (!SkeletonHierarchy.IsAlive(skeletonRoot)) return null;
        if (_states.TryGetValue(rig, out var state) && state.SkeletonRoot == skeletonRoot && state.Bones.Count == (settings.Bones?.Count ?? 0))
            return state;

        state = new RigState { SkeletonRoot = skeletonRoot };
        _names.Clear();
        SkeletonHierarchy.BuildBoneNameMap(rig, _names);
        _subtree.Clear();
        SkeletonHierarchy.CollectSubtree(rig, _subtree, includeRoot: false, bonesOnly: true);

        // Parents first: the subtree is in hierarchy order.
        var wanted = new Dictionary<Entity, float>();
        if (settings.Bones != null)
            foreach (var sb in settings.Bones)
                if (!string.IsNullOrEmpty(sb.Bone) && _names.TryGetValue(sb.Bone, out var b)) wanted[b] = sb.Softness;

        foreach (var bone in _subtree)
        {
            if (!wanted.TryGetValue(bone, out float softness)) continue;
            state.Bones.Add((bone, TipOf(bone), softness));
        }
        // Keep the count check above stable even when a listed bone is missing.
        while (state.Bones.Count < (settings.Bones?.Count ?? 0)) state.Bones.Add((Entity.Null, Vector3.UnitY * 0.1f, 0f));
        state.Position = new Vector3[state.Bones.Count];
        state.Velocity = new Vector3[state.Bones.Count];
        _states[rig] = state;
        return state;
    }

    /// <summary>The bone's tip in its own frame: its longest child bone's head, or 10 cm along +Y for a leaf.</summary>
    private Vector3 TipOf(Entity bone)
    {
        Vector3 best = Vector3.UnitY * 0.1f;
        float bestLen = 0f;
        foreach (var other in _subtree)
        {
            if (!SkeletonHierarchy.TryGetParent(other, out var parent) || parent != bone) continue;
            var p = other.Get<TransformComponent>().Position;
            var v = new Vector3((float)p.X, (float)p.Y, (float)p.Z);
            if (v.Length() > bestLen) { bestLen = v.Length(); best = v; }
        }
        return best;
    }

    private static Quaternion WorldRotation(Entity entity)
    {
        Quaternion q = Quaternion.Identity;
        Entity current = entity;
        for (int depth = 0; depth <= SkeletonHierarchy.MaxDepth && SkeletonHierarchy.IsAlive(current); depth++)
        {
            if (current.Has<TransformComponent>())
                q = Quaternion.Concatenate(q, SafeNormalize(current.Get<TransformComponent>().Rotation));
            if (!SkeletonHierarchy.TryGetParent(current, out Entity parent)) break;
            current = parent;
        }
        return SafeNormalize(q);
    }

    private static Quaternion FromTo(Vector3 a, Vector3 b)
    {
        float d = Vector3.Dot(a, b);
        if (d > 0.999999f) return Quaternion.Identity;
        Vector3 axis = Vector3.Cross(a, b);
        if (axis.LengthSquared() < 1e-12f) return Quaternion.Identity;
        return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.Acos(Math.Clamp(d, -1f, 1f)));
    }

    private static Quaternion SafeNormalize(Quaternion q) =>
        q.LengthSquared() > 1e-12f && float.IsFinite(q.W) ? Quaternion.Normalize(q) : Quaternion.Identity;

    private static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
