using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Movement;

/// <summary>
/// Follows the player-controlled combat character with the active <see cref="CombatCameraComponent"/> camera: a side view of the lane track in lane mode
/// (track runs screen-left to screen-right, lanes recede into the screen), and a low chase camera behind the character
/// in free-roam zones (tank controls read naturally from behind). Smoothly blends between the two.
/// Runs at PostPhysics / -5, after ragdoll write-back and before CameraSystem builds the view matrix.
/// </summary>
public sealed class CombatCameraSystem : EntitySystem
{

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => -5;

    public bool Enabled = true;

    private readonly QueryDescription _players = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>();
    private readonly QueryDescription _cameras = new QueryDescription().WithAll<CameraComponent, CombatCameraComponent, TransformComponent>();
    private readonly QueryDescription _tracks = new QueryDescription().WithAll<LaneTrackComponent, TransformComponent>();
    private Vector3D<double>? _eye;
    private Vector3D<double> _look;

    private readonly List<Entity> _suspendedCameras = new();
    private Entity _combatCamera = Entity.Null;

    /// <summary>True while the combat camera (spawned by <see cref="Activate"/>) is the active camera.</summary>
    public bool IsActive => SkeletonHierarchy.IsAlive(_combatCamera) && _combatCamera.Get<CameraComponent>().IsActive;

    /// <summary>
    /// Makes the combat camera the active one (spawning it from the <c>CombatCamera</c> prototype the first time) and
    /// suspends every other active camera, so <see cref="Deactivate"/> can hand back to them. Used by the <c>combat on</c>
    /// console command and by Single Player.
    /// </summary>
    public bool Activate(out string error)
    {
        error = string.Empty;
        if (!SkeletonHierarchy.IsAlive(_combatCamera))
        {
            _combatCamera = Proto.SpawnFromPrototype("CombatCamera");
            if (_combatCamera == Entity.Null) { error = "No 'CombatCamera' prototype."; return false; }
        }
        _suspendedCameras.Clear();
        var query = new QueryDescription().WithAll<CameraComponent>();
        Core.World.Query(in query, (Entity e, ref CameraComponent c) =>
        {
            if (e == _combatCamera || !c.IsActive) return;
            c.IsActive = false;
            _suspendedCameras.Add(e);
        });
        _combatCamera.Get<CameraComponent>().IsActive = true;
        _eye = null;
        return true;
    }

    /// <summary>Turns the combat camera off and re-activates the cameras <see cref="Activate"/> suspended.</summary>
    public void Deactivate()
    {
        if (SkeletonHierarchy.IsAlive(_combatCamera)) _combatCamera.Get<CameraComponent>().IsActive = false;
        foreach (var e in _suspendedCameras)
            if (SkeletonHierarchy.IsAlive(e) && e.Has<CameraComponent>()) e.Get<CameraComponent>().IsActive = true;
        _suspendedCameras.Clear();
    }

    public override void Update(float deltaTime)
    {
        if (!Enabled) return;

        Entity player = Entity.Null;
        Core.World.Query(in _players, (Entity e, ref CombatMovementComponent m) => { if (m.PlayerControlled && player == Entity.Null) player = e; });
        if (player == Entity.Null) { _eye = null; return; }

        Entity camera = Entity.Null;
        Core.World.Query(in _cameras, (Entity e, ref CameraComponent c) => { if (c.IsActive && camera == Entity.Null) camera = e; });
        if (camera == Entity.Null) return;
        var cfg = camera.Get<CombatCameraComponent>();

        var move = player.Get<CombatMovementComponent>();
        var body = player.Get<TransformComponent>();
        Vector3 up = Vector3.Transform(Vector3.UnitY, body.Rotation);
        Vector3D<double> target = body.Position + (up * 1.1f).ToDouble();

        Vector3D<double> eye;
        if (move.InFreeZone)
        {
            Vector3 forward = Vector3.Transform(Vector3.UnitZ, body.Rotation);
            eye = target - (forward * cfg.ChaseDistance).ToDouble() + (up * (cfg.ChaseHeight - 1.1f)).ToDouble();
        }
        else
        {
            Vector3 across = Vector3.UnitZ;
            Quaternion trackRot = Quaternion.Identity;
            bool found = false;
            Core.World.Query(in _tracks, (ref LaneTrackComponent _, ref TransformComponent t) => { if (!found) { trackRot = t.Rotation; found = true; } });
            if (found) across = Vector3.Transform(Vector3.UnitZ, trackRot);
            eye = target + (across * cfg.SideDistance).ToDouble() + (up * (cfg.SideHeight - 1.1f)).ToDouble();
        }

        float k = 1f - MathF.Exp(-cfg.Smoothing * MathF.Max(0f, deltaTime));
        _eye = _eye is { } prev ? prev + (eye - prev) * k : eye;
        _look = _eye == eye ? target : _look + (target - _look) * k;
        if (Vector3D.DistanceSquared(_look, target) > 100) _look = target;

        Vector3 fwd = Vector3.Normalize((_look - _eye.Value).ToFloat());
        Vector3 right = Vector3.Normalize(Vector3.Cross(fwd, up));
        Vector3 camUp = Vector3.Cross(right, fwd);
        var look = new Matrix4x4(right.X, right.Y, right.Z, 0, camUp.X, camUp.Y, camUp.Z, 0, -fwd.X, -fwd.Y, -fwd.Z, 0, 0, 0, 0, 1);

        ref var t = ref camera.Get<TransformComponent>();
        t.Position = _eye.Value;
        t.Rotation = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(look));
        t.WorldMatrix = t.LocalMatrix;
    }
}
