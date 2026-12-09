using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Shared.Movement;

/// <summary>
/// Builds and poses every <see cref="CharacterRigComponent"/> (server and client alike):
///
/// <list type="number">
/// <item>Spawns the rig's pole and camera entities the first time (and again if they die or arrive as stale server
/// handles), and despawns them with their character.</item>
/// <item>Anchors the pole at the character's neck. Position comes from the body; orientation comes from
/// <see cref="AimComponent"/> only, so tank-control turning and mouse look never fight.</item>
/// <item>Places the camera at the pole end over the shoulder, pulled in by a world ray so it doesn't clip into walls,
/// and blends to the shorter, tighter ADS boom while <see cref="AimComponent.Aiming"/>.</item>
/// <item>Traces the aim from the camera through the crosshair, then builds the shot ray from the weapon shoulder to that
/// target (<see cref="AimComponent.Origin"/>/<see cref="AimComponent.Direction"/>), which is what weapons fire along.</item>
/// </list>
///
/// Runs at PostPhysics / -10: after movement and ragdoll write-back, before the client's CameraSystem builds the view.
/// </summary>
public sealed class CharacterRigSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => -10;

    private const float Deg2Rad = MathF.PI / 180f;
    private static readonly QueryDescription Rigs = new QueryDescription().WithAll<CharacterRigComponent, AimComponent, TransformComponent>();
    private readonly List<Entity> _scratch = new();

    public override void Update(float deltaTime)
    {
        float dt = Math.Clamp(deltaTime, 0f, 0.1f);
        _scratch.Clear();
        Core.World.Query(in Rigs, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
        {
            if (!SkeletonHierarchy.IsAlive(e)) continue;
            EnsureParts(e);
            Pose(e, dt);
        }
    }

    /// <summary>World rotation of an aim: yaw about <paramref name="up"/>, then pitch (+ = up) about the yawed right axis.</summary>
    public static Quaternion AimRotation(Vector3 up, float yaw, float pitch) =>
        Quaternion.Normalize(Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(Vector3.UnitX, -pitch), CombatMovementSystem.Orientation(up, yaw)));

    public static Vector3 AimForward(Vector3 up, float yaw, float pitch) => Vector3.Transform(Vector3.UnitZ, AimRotation(up, yaw, pitch));

    private void EnsureParts(Entity e)
    {
        var rig = e.Get<CharacterRigComponent>();
        bool poleOk = SkeletonHierarchy.IsAlive(rig.Pole) && rig.Pole.Has<RigPoleComponent>() && rig.Pole.Get<RigPoleComponent>().Owner == e;
        bool camOk = SkeletonHierarchy.IsAlive(rig.Camera) && rig.Camera.Has<RigCameraComponent>() && rig.Camera.Get<RigCameraComponent>().Owner == e;
        if (poleOk && camOk) return;

        if (!poleOk)
        {
            rig.Pole = SpawnEntity();
            AddComponent(rig.Pole, new TransformComponent());
            AddComponent(rig.Pole, new RigPoleComponent { Owner = e, Length = rig.PoleLength });
        }
        if (!camOk)
        {
            rig.Camera = SpawnEntity();
            AddComponent(rig.Camera, new TransformComponent());
            AddComponent(rig.Camera, new RigCameraComponent { Owner = e });
            AddComponent(rig.Camera, new CameraComponent { FieldOfView = rig.FieldOfView, NearClip = 0.05f, FarClip = 10000f, IsActive = false });
        }
        // Structural changes above moved e's archetype? No (only new entities), but re-fetch to be safe.
        ref var r = ref e.Get<CharacterRigComponent>();
        r.Pole = rig.Pole;
        r.Camera = rig.Camera;
    }

    /// <summary>Per character: the camera pivot while it follows a ragdoll (world, smoothed).</summary>
    private readonly Dictionary<Entity, Vector3> _follow = new();
    /// <summary>Follow smoothing (1/s) and how far above the pelvis the pivot sits while ragdolled (m).</summary>
    public float RagdollFollowSmoothing = 8f;
    public float RagdollPivotAboveHips = 0.45f;

    /// <summary>
    /// While the body is a ragdoll its bones leave the character's transform behind (the transform stays where it went
    /// limp until it gets up). The camera follows the pelvis instead, weighted by how much physics drives the pose, and
    /// eases back onto the body as it gets up.
    /// </summary>
    private Vector3 RagdollFollow(Entity e, Vector3 bodyPos, Vector3 up, float dt)
    {
        Vector3 want = Vector3.Zero;
        if (e.Has<Asswipe.Shared.Components.Physics.RagdollComponent>())
        {
            float w = Math.Clamp(e.Get<Asswipe.Shared.Components.Physics.RagdollComponent>().PhysicsWeight, 0f, 1f);
            bool whole = e.Get<Asswipe.Shared.Components.Physics.RagdollComponent>().Mode is Asswipe.Shared.Components.Physics.RagdollMode.Active
                or Asswipe.Shared.Components.Physics.RagdollMode.Limp;
            var rd = e.Get<Asswipe.Shared.Components.Physics.RagdollComponent>();
            if (whole && w > 0f && rd.HasRootBody)
            {
                Vector3 target = rd.RootBodyPosition.ToFloat() + up * RagdollPivotAboveHips;
                Vector3 standing = bodyPos + up * e.Get<CharacterRigComponent>().PoleHeight;
                want = (target - standing) * w;
            }
        }
        // Smoothed in world space, so the body jumping to the ragdoll when it gets up does not jerk the view.
        Vector3 standingPivot = bodyPos + up * e.Get<CharacterRigComponent>().PoleHeight;
        Vector3 goal = standingPivot + want;
        if (!_follow.TryGetValue(e, out var pivot))
        {
            if (want == Vector3.Zero) return Vector3.Zero;
            pivot = standingPivot;
        }
        pivot += (goal - pivot) * (1f - MathF.Exp(-RagdollFollowSmoothing * MathF.Max(0f, dt)));
        if (want == Vector3.Zero && Vector3.DistanceSquared(pivot, standingPivot) < 1e-4f) { _follow.Remove(e); return Vector3.Zero; }
        _follow[e] = pivot;
        if (_follow.Count > 256) _follow.Clear();
        return pivot - standingPivot;
    }

    private void Pose(Entity e, float dt)
    {
        ref var rig = ref e.Get<CharacterRigComponent>();
        ref var aim = ref e.Get<AimComponent>();
        var body = e.Get<TransformComponent>();
        Vector3 up = Vector3.Transform(Vector3.UnitY, body.Rotation);

        if (!aim.Initialized)
        {
            // Start looking where the body faces.
            float bodyYaw = e.Has<CombatMovementComponent>() && e.Get<CombatMovementComponent>().Initialized
                ? e.Get<CombatMovementComponent>().Yaw
                : CombatMovementSystem.YawOf(up, Vector3.Transform(Vector3.UnitZ, body.Rotation));
            aim.Yaw = bodyYaw;
            aim.Pitch = 0f;
            aim.Initialized = true;
        }
        aim.Pitch = Math.Clamp(aim.Pitch, rig.MinPitch * Deg2Rad, rig.MaxPitch * Deg2Rad);
        aim.Yaw = Movement.LaneMath.WrapAngle(aim.Yaw);
        aim.Zoom = Movement.LaneMath.MoveTowards(aim.Zoom, aim.Aiming ? 1f : 0f, dt * 6f);

        Quaternion rot = AimRotation(up, aim.Yaw, aim.Pitch);
        Vector3 fwd = Vector3.Transform(Vector3.UnitZ, rot);
        Vector3 right = Vector3.Normalize(Vector3.Cross(fwd, up) + new Vector3(0, 1e-6f, 0));
        Vector3 bodyPos = body.Position.ToFloat();
        Vector3 pivot = bodyPos + up * rig.PoleHeight;
        pivot += RagdollFollow(e, bodyPos, up, dt);

        // Arena (free movement off the lanes): centred above and behind the head; on lanes, and while aiming, over the shoulder.
        bool arena = e.Has<CombatMovementComponent>() && e.Get<CombatMovementComponent>().Initialized && e.Get<CombatMovementComponent>().InFreeZone;
        rig.ArenaBlend = Movement.LaneMath.MoveTowards(rig.ArenaBlend, arena ? 1f : 0f, dt * 2.5f);
        float arenaW = rig.ArenaBlend * rig.ArenaBlend * (3f - 2f * rig.ArenaBlend) * (1f - aim.Zoom);
        float baseLength = rig.PoleLength + (rig.ArenaPoleLength - rig.PoleLength) * arenaW;
        float length = baseLength + (rig.AdsPoleLength - baseLength) * aim.Zoom;
        float shoulder = rig.ShoulderOffset + (rig.ArenaShoulderOffset - rig.ShoulderOffset) * arenaW;
        float lift = rig.CameraLift + (rig.ArenaCameraLift - rig.CameraLift) * arenaW;
        Vector3 shoulderPivot = pivot + right * shoulder;
        Vector3 wanted = shoulderPivot - fwd * length + up * lift;
        Vector3 boom = wanted - shoulderPivot;
        float boomLen = boom.Length();
        Vector3 cam = wanted;
        if (boomLen > 1e-3f && Core.WorldQuery.RaycastWorld(shoulderPivot, boom / boomLen, boomLen + 0.2f, out var wall))
            cam = shoulderPivot + boom / boomLen * MathF.Max(0.1f, wall.Distance - 0.2f);

        // Pole: pivot at the neck, +Z along the aim, scaled to its length (a boom you could hang a mesh on).
        ref var pt = ref rig.Pole.Get<TransformComponent>();
        pt.Position = pivot.ToDouble();
        pt.Rotation = rot;
        pt.Scale = new Vector3(1f, 1f, length);
        pt.WorldMatrix = pt.LocalMatrix;
        rig.Pole.Get<RigPoleComponent>().Length = length;

        // Camera looks along -Z, so turn the aim rotation half way round.
        ref var ct = ref rig.Camera.Get<TransformComponent>();
        ct.Position = cam.ToDouble();
        ct.Rotation = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI), rot));
        ct.Scale = Vector3.One;
        ct.WorldMatrix = ct.LocalMatrix;
        if (rig.Camera.Has<CameraComponent>())
            rig.Camera.Get<CameraComponent>().FieldOfView = rig.FieldOfView + (rig.AdsFieldOfView - rig.FieldOfView) * aim.Zoom;

        // Aim trace: from the camera through the crosshair; the shot leaves the shoulder toward that point.
        aim.LookDirection = fwd;
        float range = MathF.Max(1f, rig.AimRange);
        // The crosshair stops at a character as well as at level geometry, so the shot converges on what is under it.
        float targetDist = range;
        aim.HasTarget = false;
        if (Core.WorldQuery.RaycastWorld(cam, fwd, range, out var hit)) { targetDist = hit.Distance; aim.HasTarget = true; }
        if (Core.CharacterQuery is { } chars && chars(cam, fwd, targetDist, e, out float charDist) && charDist < targetDist)
        {
            targetDist = charDist;
            aim.HasTarget = true;
        }
        aim.Target = cam + fwd * targetDist;
        Vector3 bodyRight = Vector3.Normalize(Vector3.Cross(Vector3.Transform(Vector3.UnitZ, body.Rotation), up) + new Vector3(0, 1e-6f, 0));
        aim.Origin = bodyPos + up * rig.ShoulderHeight + (Vector3.Dot(bodyRight, right) >= 0f ? bodyRight : -bodyRight) * 0.2f;
        Vector3 toTarget = aim.Target - aim.Origin;
        aim.TargetDistance = toTarget.Length();
        // A target closer than the shoulder-to-camera gap (hugging a wall) would point the shot backwards: use the look ray.
        aim.Direction = aim.TargetDistance > 0.5f && Vector3.Dot(toTarget, fwd) > 0f ? toTarget / aim.TargetDistance : fwd;
    }

    [Event]
    public void OnCharacterDeleted(ref EntityBeforeDeletedEvent ev)
    {
        var e = ev.Entity;
        if (!Core.World.IsAlive(e) || !e.Has<CharacterRigComponent>()) return;
        var rig = e.Get<CharacterRigComponent>();
        if (SkeletonHierarchy.IsAlive(rig.Pole) && rig.Pole.Has<RigPoleComponent>() && rig.Pole.Get<RigPoleComponent>().Owner == e) _pendingDespawn.Add(rig.Pole);
        if (SkeletonHierarchy.IsAlive(rig.Camera) && rig.Camera.Has<RigCameraComponent>() && rig.Camera.Get<RigCameraComponent>().Owner == e) _pendingDespawn.Add(rig.Camera);
    }

    private readonly List<Entity> _pendingDespawn = new();

    /// <summary>Rig parts of despawned characters go at the start of the next tick (not inside another despawn).</summary>
    public void FlushDespawns()
    {
        foreach (var p in _pendingDespawn)
            if (Core.World.IsAlive(p)) DespawnEntity(p);
        _pendingDespawn.Clear();
    }
}

/// <summary>Despawns rig parts orphaned by <see cref="CharacterRigSystem.OnCharacterDeleted"/> early in the tick.</summary>
public sealed class CharacterRigCleanupSystem : EntitySystem
{
    [Dependency] private CharacterRigSystem _rigs = default!;
    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -300;
    public override void Update(float deltaTime) => _rigs.FlushDespawns();
}
