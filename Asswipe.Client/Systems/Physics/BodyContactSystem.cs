using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Audio;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Physics;
using Silk.NET.Maths;

namespace Asswipe.Systems.Physics;

/// <summary>
/// Which parts of an animated body touch the world: hands on a ledge, a back and shoulders in a roll, a head against a wall.
/// A part is followed from frame to frame, and only one moving fast enough to be heard casts a ray, along its way. Simulated
/// (ragdoll) bodies report their own touches. Feet on the ground or in a wall run are FootstepSoundSystem's.
///
/// PostPhysics / 48: the bones are posed, and the sounds come after.
/// </summary>
public sealed class BodyContactSystem : EntitySystem
{
    [Dependency] private SoundSystem _sound = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 48;

    /// <summary>Slowest speed (m/s, into the surface) that counts as a touch.</summary>
    public float MinSpeed { get; set; } = 1f;
    /// <summary>Bodies farther than this (m) from the listener are not followed: nobody would hear them.</summary>
    public float Range { get; set; } = 40f;
    /// <summary>A part that moved further than this (m) in one frame was put there, not swung there.</summary>
    private const float Jump = 1f;
    /// <summary>Seconds before the same part can touch again.</summary>
    private const float Cooldown = 0.25f;

    private struct Point
    {
        public Vector3D<double> At;
        public bool Known, Touching;
    }

    private sealed class Rig
    {
        /// <summary>Two per collider: the ends of a capsule, the centre (twice) of anything else.</summary>
        public Point[] Points = Array.Empty<Point>();
        public float[] Cooldowns = Array.Empty<float>();
    }

    private static readonly QueryDescription Bodies = new QueryDescription().WithAll<RagdollComponent, TransformComponent>();
    private readonly Dictionary<Entity, Rig> _rigs = new();
    private readonly List<BodyContactEvent> _ofBody = new();
    private readonly List<BodyContactEvent> _contacts = new();

    public override void Update(float deltaTime)
    {
        if (deltaTime <= 0f) return;
        Core.World.Query(in Bodies, (Entity e, ref RagdollComponent ragdoll, ref TransformComponent t) =>
        {
            bool simulated = ragdoll.Mode is RagdollMode.Active or RagdollMode.Limp;
            var profile = ragdoll.Profile.IsValid ? Proto.TryIndex<RagdollProfilePrototype>(ragdoll.Profile.Id!) : null;
            if (simulated || profile == null || Vector3.DistanceSquared(t.Position.ToFloat(), _sound.Listener) > Range * Range)
            {
                _rigs.Remove(e);
                return;
            }
            if (!_rigs.TryGetValue(e, out var rig)) _rigs[e] = rig = new Rig();
            Follow(e, profile, rig, deltaTime);
        });

        for (int i = 0; i < _contacts.Count; i++)
        {
            var contact = _contacts[i];
            EventBus.Send(ref contact);
        }
        _contacts.Clear();
    }

    private void Follow(Entity body, RagdollProfilePrototype profile, Rig rig, float dt)
    {
        int count = profile.Bodies.Count;
        if (rig.Cooldowns.Length != count)
        {
            rig.Points = new Point[count * 2];
            rig.Cooldowns = new float[count];
        }
        var bones = SkeletonHierarchy.BoneMap(body);
        bool stepping = body.Has<CombatMovementComponent>() && body.Get<CombatMovementComponent>() is var move
            && ((move.Grounded && move.Maneuver == Maneuver.None) || move.Mode == MovementMode.WallRun);

        for (int i = 0; i < count; i++)
        {
            var def = profile.Bodies[i];
            rig.Cooldowns[i] = MathF.Max(0f, rig.Cooldowns[i] - dt);
            bool legs = stepping && def.Zone is HitZone.Foot or HitZone.LowerLeg;
            if (legs || !bones.TryGetValue(def.Bone, out var bone) || !SkeletonHierarchy.IsAlive(bone))
            {
                rig.Points[i * 2].Known = rig.Points[i * 2 + 1].Known = false;
                continue;
            }
            var pose = BoneColliderMath.GetWorldPose(bone.Get<TransformComponent>().WorldMatrix, def);
            Vector3 half = def.Shape == ColliderShapeKind.Capsule
                ? Vector3.Transform(Vector3.UnitY * (BoneColliderMath.ScaledLength(def) * 0.5f), pose.Rotation) : Vector3.Zero;
            var size = BoneColliderMath.ScaledSize(def);
            float reach = def.Shape == ColliderShapeKind.Box
                ? MathF.Min(size.X, MathF.Min(size.Y, size.Z)) * 0.5f : BoneColliderMath.ScaledRadius(def);

            for (int end = 0; end < 2; end++)
            {
                ref var point = ref rig.Points[i * 2 + end];
                var at = pose.Center + (end == 0 ? half : -half).ToDouble();
                bool known = point.Known;
                var from = point.At;
                point.At = at;
                point.Known = true;
                if (!known) continue;

                Vector3 moved = (at - from).ToFloat();
                float length = moved.Length();
                if (length > Jump) { point.Touching = false; continue; }
                if (length < MinSpeed * dt) continue; // too slow to hear: still touching, if it was
                Vector3 way = moved / length;
                if (!Core.WorldQuery.RaycastWorld(from.ToFloat(), way, length + reach, out var hit))
                {
                    point.Touching = false;
                    continue;
                }
                float speed = -Vector3.Dot(moved, hit.Normal) / dt;
                if (speed < MinSpeed || point.Touching) continue;
                point.Touching = true;
                if (rig.Cooldowns[i] > 0f) continue;
                rig.Cooldowns[i] = Cooldown;
                _ofBody.Add(new BodyContactEvent(body, def.Bone, def.Zone, from + (way * hit.Distance).ToDouble(), hit.Normal, speed));
            }
        }
        BodyContactEvent.AddHardest(_ofBody, _contacts);
    }

    [Event]
    public void OnDeleted(ref EntityBeforeDeletedEvent ev) => _rigs.Remove(ev.Entity);
}
