using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Audio;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Items;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Movement;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Movement;

/// <summary>
/// Builds and poses every <see cref="CharacterRigComponent"/> (server and client alike):
///
/// <list type="number">
/// <item>Spawns the rig's pole and camera entities the first time (and again if they die or arrive as stale server
/// handles), and despawns them with their character.</item>
/// <item>Anchors the pole at the character's neck. Position comes from the body; orientation comes from
/// <see cref="AimComponent"/> only, so tank-control turning and mouse look never fight.</item>
/// <item>Places the camera at the pole end over the shoulder, pulled in by a world ray so it doesn't clip into walls,
/// and blends to the shorter, tighter ADS boom while <see cref="AimComponent.Aiming"/>. In first person
/// (<see cref="CharacterRigComponent.FirstPerson"/>) it is in the eyes, and behind the sights of a gun that is aimed.</item>
/// <item>While the character operates a machine, eases the camera to frame its panel over the shoulder, and back
/// when they stop (<see cref="MachineView"/>). The same for an item held up to the eyes (<see cref="CloseLookView"/>).</item>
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
            AddComponent(rig.Camera, new SpeakerComponent { Voice = e });
            AddComponent(rig.Camera, new CameraComponent { FieldOfView = rig.FieldOfView, NearClip = NearClip, FarClip = 10000f, IsActive = false });
        }
        // Structural changes above moved e's archetype? No (only new entities), but re-fetch to be safe.
        ref var r = ref e.Get<CharacterRigComponent>();
        r.Pole = rig.Pole;
        r.Camera = rig.Camera;
    }

    /// <summary>Per character: the camera pivot while it follows a ragdoll (world, smoothed).</summary>
    private readonly Dictionary<Entity, Vector3D<double>> _follow = new();
    /// <summary>Follow smoothing (1/s) and how far above the pelvis the pivot sits while ragdolled (m).</summary>
    public float RagdollFollowSmoothing = 8f;
    public float RagdollPivotAboveHips = 0.45f;

    /// <summary>
    /// While the body is a ragdoll its bones leave the character's transform behind (the transform only keeps to the floor
    /// under it). The camera follows the pelvis instead, weighted by how much physics drives the pose, and
    /// eases back onto the body as it gets up.
    /// </summary>
    private Vector3 RagdollFollow(Entity e, Vector3D<double> bodyPos, Vector3 up, float height, float dt)
    {
        Vector3 want = Vector3.Zero;
        if (e.Has<RagdollComponent>())
        {
            float w = Math.Clamp(e.Get<RagdollComponent>().PhysicsWeight, 0f, 1f);
            bool whole = e.Get<RagdollComponent>().Mode is Asswipe.Shared.Components.Physics.RagdollMode.Active
                or Asswipe.Shared.Components.Physics.RagdollMode.Limp;
            var rd = e.Get<RagdollComponent>();
            if (whole && w > 0f && rd.HasRootBody)
            {
                Vector3 target = (rd.RootBodyPosition - bodyPos).ToFloat() + up * RagdollPivotAboveHips;
                want = (target - up * height) * w;
            }
        }
        // Smoothed in world space, so the body jumping to the ragdoll when it gets up does not jerk the view.
        var standingPivot = bodyPos + (up * height).ToDouble();
        var goal = standingPivot + want.ToDouble();
        if (!_follow.TryGetValue(e, out var pivot))
        {
            if (want == Vector3.Zero) return Vector3.Zero;
            pivot = standingPivot;
        }
        pivot += (goal - pivot) * (1f - MathF.Exp(-RagdollFollowSmoothing * MathF.Max(0f, dt)));
        if (want == Vector3.Zero && (pivot - standingPivot).LengthSquared < 1e-4) { _follow.Remove(e); return Vector3.Zero; }
        _follow[e] = pivot;
        if (_follow.Count > 256) _follow.Clear();
        return (pivot - standingPivot).ToFloat();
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
        aim.Yaw = LaneMath.WrapAngle(aim.Yaw);
        aim.Zoom = LaneMath.MoveTowards(aim.Zoom, aim.Aiming ? 1f : 0f, dt * 6f);

        Quaternion rot = AimRotation(up, aim.Yaw, aim.Pitch);
        Vector3 fwd = Vector3.Transform(Vector3.UnitZ, rot);
        Vector3 right = Vector3.Normalize(Vector3.Cross(fwd, up) + new Vector3(0, 1e-6f, 0));
        // The pole and the camera are measured from the body: far from the world's origin floats are too coarse for places in it, and the view would shake.
        rig.SitBlend = LaneMath.MoveTowards(rig.SitBlend, e.Has<CombatMovementComponent>() && e.Get<CombatMovementComponent>().Mode == MovementMode.Sit ? 1f : 0f, dt / SitTime);
        float sunk = rig.SitDrop * rig.SitBlend * rig.SitBlend * (3f - 2f * rig.SitBlend);
        Vector3 pivot = up * (rig.PoleHeight - sunk) + RagdollFollow(e, body.Position, up, rig.PoleHeight - sunk, dt);
        Vector3D<double> InWorld(Vector3 fromBody) => body.Position + fromBody.ToDouble();

        // Arena (free movement off the lanes): centred above and behind the head; on lanes, and while aiming, over the shoulder.
        bool arena = e.Has<CombatMovementComponent>() && e.Get<CombatMovementComponent>().Initialized && e.Get<CombatMovementComponent>().InFreeZone;
        rig.ArenaBlend = LaneMath.MoveTowards(rig.ArenaBlend, arena ? 1f : 0f, dt * 2.5f);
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
        if (boomLen > 1e-3f && Core.WorldQuery.RaycastWorld(InWorld(shoulderPivot), boom / boomLen, boomLen + 0.2f, out var wall))
            cam = shoulderPivot + boom / boomLen * MathF.Max(0.1f, wall.Distance - 0.2f);

        // First person: in the eyes, and with a gun aimed in the one that its sights are in front of. The target is traced from there too,
        // so the shot goes where the sights point.
        rig.FirstBlend = LaneMath.MoveTowards(rig.FirstBlend, rig.FirstPerson ? 1f : 0f, dt * 5f);
        rig.SightBlend = LaneMath.MoveTowards(rig.SightBlend, aim.Aiming && aim.OnSights ? 1f : 0f, dt * 6f);
        if (aim.OnSights) rig.SightEye = aim.SightEye;
        float first = Eased(rig.FirstBlend);
        if (first > 0f)
        {
            var eyes = CloseLookView.EyesOf(e, rig);
            rig.EyesAt = rig.EyesAt == Vector3.Zero ? eyes : Vector3.Lerp(rig.EyesAt, eyes, 1f - MathF.Exp(-EyesFollow * dt));
            cam = Vector3.Lerp(cam, Vector3.Lerp(Vector3.Transform(rig.EyesAt, body.Rotation), rig.SightEye, Eased(rig.SightBlend)), first);
        }
        else rig.EyesAt = Vector3.Zero;

        // Pole: pivot at the neck, +Z along the aim, scaled to its length (a boom you could hang a mesh on).
        ref var pt = ref rig.Pole.Get<TransformComponent>();
        pt.Position = body.Position + pivot.ToDouble();
        pt.Rotation = rot;
        pt.Scale = new Vector3(1f, 1f, length);
        pt.WorldMatrix = pt.LocalMatrix;
        rig.Pole.Get<RigPoleComponent>().Length = length;

        // Camera looks along -Z, so turn the aim rotation half way round.
        Quaternion camRot = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI), rot));
        float fov = rig.FieldOfView + (rig.AdsFieldOfView - rig.FieldOfView) * aim.Zoom;
        // Only what is shown moves to a machine's panel; the aim below still traces from the normal camera position.
        Vector3 shown = cam;
        BlendToMachine(e, ref rig, body.Position, dt, ref shown, ref camRot, ref fov, out float near);
        near = MathF.Max(near, FirstPersonNearClip * first); // the face that the eyes are in isn't seen
        ref var ct = ref rig.Camera.Get<TransformComponent>();
        ct.Position = body.Position + shown.ToDouble();
        ct.Rotation = camRot;
        ct.Scale = Vector3.One;
        ct.WorldMatrix = ct.LocalMatrix;
        if (rig.Camera.Has<CameraComponent>())
            (rig.Camera.Get<CameraComponent>().FieldOfView, rig.Camera.Get<CameraComponent>().NearClip) = (fov, near);

        // Aim trace: from the camera through the crosshair; the shot leaves the shoulder toward that point.
        var eye = InWorld(cam);
        aim.LookDirection = fwd;
        float range = MathF.Max(1f, rig.AimRange);
        // The crosshair stops at a character as well as at level geometry, so the shot converges on what is under it.
        float targetDist = range;
        aim.HasTarget = false;
        if (Core.WorldQuery.RaycastWorld(eye, fwd, range, out var hit)) { targetDist = hit.Distance; aim.HasTarget = true; }
        if (Core.CharacterQuery is { } chars && chars(eye, fwd, targetDist, e, out float charDist) && charDist < targetDist)
        {
            targetDist = charDist;
            aim.HasTarget = true;
        }
        aim.Target = eye + (fwd * targetDist).ToDouble();
        Vector3 bodyRight = Vector3.Normalize(Vector3.Cross(Vector3.Transform(Vector3.UnitZ, body.Rotation), up) + new Vector3(0, 1e-6f, 0));
        aim.Origin = InWorld(up * (rig.ShoulderHeight - sunk) + (Vector3.Dot(bodyRight, right) >= 0f ? bodyRight : -bodyRight) * 0.2f);
        Vector3 toTarget = (aim.Target - aim.Origin).ToFloat();
        aim.TargetDistance = toTarget.Length();
        // A target closer than the shoulder-to-camera gap (hugging a wall) would point the shot backwards: use the look ray.
        aim.Direction = aim.TargetDistance > 0.5f && Vector3.Dot(toTarget, fwd) > 0f ? toTarget / aim.TargetDistance : fwd;
    }

    /// <summary>Seconds the view takes to go down with someone who sits, and up again.</summary>
    private const float SitTime = 0.5f;

    /// <summary>How near (m) the camera things are still shown, away from a machine.</summary>
    private const float NearClip = 0.05f;

    /// <summary>The same in first person, and how fast the view follows the head's sway (a share of the way, each second).</summary>
    private const float FirstPersonNearClip = 0.12f, EyesFollow = 15f;

    private static float Eased(float t) => t * t * (3f - 2f * t);

    /// <summary>Seconds to ease into and out of a machine's framing.</summary>
    public const float MachineBlendIn = 0.35f, MachineBlendOut = 0.25f;

    private void BlendToMachine(Entity e, ref CharacterRigComponent rig, Vector3D<double> bodyPos, float dt,
        ref Vector3 cam, ref Quaternion rot, ref float fov, out float near)
    {
        near = NearClip;
        var machine = MachineInteraction.Operating(Core.World, e);
        bool board = machine == Entity.Null && e.Has<BoardWorkerComponent>();
        if (board) machine = e.Get<BoardWorkerComponent>().Machine;
        bool operating = SkeletonHierarchy.IsAlive(machine) && machine.Has<TransformComponent>() && (board ? machine.Has<BoardBayComponent>() : machine.Has<MachineComponent>());
        operating = operating && (board || !e.Get<MachineOperatorComponent>().Away);
        bool looking = !operating && CloseLookView.Active(e) && e.Get<LookingCloselyComponent>().Item is var item && SkeletonHierarchy.IsAlive(item) && item.Has<CloseLookComponent>();
        if (looking)
        {
            var closely = e.Get<LookingCloselyComponent>();
            Frame(ref rig, CloseLookView.Camera(e.Get<TransformComponent>(), closely.Eyes, rig.CloseLookTilt, closely.Item.Get<CloseLookComponent>(), rig.ViewAspect));
        }
        if (operating)
        {
            var t = machine.Get<TransformComponent>();
            Frame(ref rig, board ? MachineView.FrameBoard(BoardBays.FrameOf(in t, in machine.Get<BoardBayComponent>()), rig.ViewAspect)
                : MachineView.Frame(in t, machine.Get<MachineComponent>(), rig.ViewAspect));
        }
        operating |= looking;
        rig.MachineBlend = LaneMath.MoveTowards(rig.MachineBlend, operating ? 1f : 0f,
            dt / (operating ? MachineBlendIn : MachineBlendOut));
        if (rig.MachineBlend <= 0f) return;
        float w = rig.MachineBlend * rig.MachineBlend * (3f - 2f * rig.MachineBlend);
        cam = Vector3.Lerp(cam, (rig.MachineCameraPosition - bodyPos).ToFloat(), w);
        rot = Quaternion.Slerp(rot, rig.MachineCameraRotation, w);
        fov += (rig.MachineCameraFov - fov) * w;
        near = MathF.Max(NearClip, rig.MachineCameraNear * w);
    }

    private static void Frame(ref CharacterRigComponent rig, in MachineView.View view) =>
        (rig.MachineCameraPosition, rig.MachineCameraRotation, rig.MachineCameraFov, rig.MachineCameraNear) = (view.Position, view.Rotation, view.FieldOfView, view.Near);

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


