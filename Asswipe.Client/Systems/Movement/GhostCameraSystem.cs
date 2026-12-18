using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Engine.Actions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Movement;

/// <summary>
/// The dead player's camera: when the local player's character is dead (<see cref="DeadComponent"/>: its brain is at 0%) the
/// active camera lets go of the body and becomes a ghost, a floater the player flies: <c>W/A/S/D</c> forward and sideways
/// (along where it looks), <c>Space</c> up, <c>Ctrl</c> down, <c>Shift</c> faster, mouse look. It has no body and no collision,
/// so it passes through walls. Purely local: the client sees the replicated <see cref="DeadComponent"/> and switches. When
/// the character lives again (respawn, revive) the normal cameras take over on their own.
/// Runs after the combat camera (-5) so it has the last word on the camera's transform.
/// </summary>
public sealed class GhostCameraSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => -4;

    /// <summary>Flying speed (m/s), and the multiple of it with Shift held.</summary>
    public float Speed { get; set; } = 4f;
    public float FastScale { get; set; } = 3f;
    /// <summary>Degrees per pixel of mouse movement.</summary>
    public float Sensitivity { get; set; } = 0.1f;

    /// <summary>True while the camera is a ghost.</summary>
    public bool Active { get; private set; }
    public Vector3D<double> Position { get; private set; }
    public float Yaw { get; private set; }
    public float Pitch { get; private set; }

    private readonly QueryDescription _players = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>();
    private readonly QueryDescription _cameras = new QueryDescription().WithAll<CameraComponent, TransformComponent>();

    public override void Update(float deltaTime)
    {
        Entity player = Entity.Null;
        Core.World.Query(in _players, (Entity e, ref CombatMovementComponent m) =>
        {
            if (player != Entity.Null || !m.PlayerControlled) return;
            if (e.Has<NetworkIdComponent>() && !e.Has<PredictedLocallyComponent>()) return; // someone else's
            player = e;
        });
        bool dead = player != Entity.Null && player.Has<DeadComponent>();
        if (!dead) { if (Active) Release(); return; }

        Entity camera = Entity.Null;
        Core.World.Query(in _cameras, (Entity e, ref CameraComponent c) => { if (c.IsActive && camera == Entity.Null) camera = e; });
        if (camera == Entity.Null) return;
        ref var t = ref camera.Get<TransformComponent>();

        if (!Active)
        {
            // Start where the camera was, looking where it looked.
            Active = true;
            Position = t.Position;
            Vector3 f = Vector3.Transform(-Vector3.UnitZ, t.Rotation);
            Yaw = MathF.Atan2(f.X, f.Z);
            Pitch = MathF.Asin(Math.Clamp(f.Y, -1f, 1f));
            Input.SetCursorMode(EngineCursorMode.Raw);
        }
        Fly(deltaTime);

        Vector3 fwd = Forward();
        Vector3 right = Vector3.Normalize(Vector3.Cross(fwd, Vector3.UnitY));
        Vector3 up = Vector3.Cross(right, fwd);
        var look = new Matrix4x4(right.X, right.Y, right.Z, 0, up.X, up.Y, up.Z, 0, -fwd.X, -fwd.Y, -fwd.Z, 0, 0, 0, 0, 1);
        t.Position = Position;
        t.Rotation = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(look));
        t.WorldMatrix = t.LocalMatrix;
    }

    /// <summary>Moves and turns the ghost for <paramref name="dt"/> seconds from the player's input (tests call it with keys down).</summary>
    public void Fly(float dt)
    {
        if (Input.CursorMode == EngineCursorMode.Raw && !Input.IsKeyboardCapturedByUi)
        {
            var delta = Input.MouseDelta;
            Yaw -= delta.X * Sensitivity * MathF.PI / 180f;
            Pitch = Math.Clamp(Pitch - delta.Y * Sensitivity * MathF.PI / 180f, -1.55f, 1.55f);
        }
        Vector3 fwd = Forward();
        Vector3 right = Vector3.Normalize(Vector3.Cross(fwd, Vector3.UnitY));
        Vector3 move = Vector3.Zero;
        if (InputActions.IsDown(GameAction.MoveForward)) move += fwd;
        if (InputActions.IsDown(GameAction.MoveBack)) move -= fwd;
        if (InputActions.IsDown(GameAction.MoveRight)) move += right;
        if (InputActions.IsDown(GameAction.MoveLeft)) move -= right;
        if (Input.IsKeyDown(Key.Space)) move += Vector3.UnitY;
        if (Input.IsKeyDown(Key.ControlLeft)) move -= Vector3.UnitY;
        if (move == Vector3.Zero) return;
        float speed = Speed * (Input.IsKeyDown(Key.ShiftLeft) ? FastScale : 1f);
        Position += (Vector3.Normalize(move) * speed * dt).ToDouble();
    }

    private Vector3 Forward() => new(MathF.Sin(Yaw) * MathF.Cos(Pitch), MathF.Sin(Pitch), MathF.Cos(Yaw) * MathF.Cos(Pitch));

    private void Release()
    {
        Active = false;
        Input.SetCursorMode(EngineCursorMode.Normal);
    }
}
