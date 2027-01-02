using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Engine.Actions;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Items;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Movement;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;

namespace Asswipe.Client.Systems.Movement;

/// <summary>
/// The local player's over-the-shoulder aim camera: makes the camera at the end of the player's
/// <see cref="CharacterRigComponent"/> pole the active camera, locks the cursor while no menu or console is up, and turns
/// mouse motion into <see cref="AimComponent"/> yaw/pitch (world space, so it never touches the body's tank-control yaw).
/// The AimDownSights action (right mouse) aims down sights. ToggleCamera (V) swaps between third and first person,
/// which is kept (<see cref="ViewSettings"/>). From the side-view combat camera (console) it comes back to this one.
///
/// <para>The local player is the player-controlled rigged character: in single player the one Single Player spawned, when
/// connected the one the server assigned (<see cref="PredictedLocallyComponent"/>). While this camera is on, the player
/// uses tank controls on lanes too (<see cref="CombatMovementComponent.TankLaneControls"/>).</para>
///
/// <para><b>Tank and lane framing.</b> In a free-roam zone the camera is over the shoulder and the controls are tank
/// controls: the mouse turns the look, A/D turn the body and carry the look round with it, and the body follows the look
/// (<see cref="CombatMovementComponent.FollowLook"/>; it turns on the spot with stepping feet once the look is far enough
/// round). On a lane the camera swings out to a side view of the track (<see cref="AimCameraFramingSystem"/>) over
/// <see cref="TransitionTime"/>, the cursor is freed, the controls become side-view lane controls, and the aim is the
/// cursor projected onto the lane's combat plane, so the body faces and aims at it. Leaving the lane swings back.</para>
///
/// Runs at Main / -77, before CombatInputSystem (-75) reads the keyboard.
/// </summary>
public sealed class AimCameraSystem : EntitySystem
{
    [Dependency] private UiScreenSystem _screens = default!;
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private CombatCameraSystem _combatCamera = default!;
    [Dependency] private CombatMovementSystem _movement = default!;
    [Dependency] private LaneTrackSystem _lanes = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -77;

    private static readonly QueryDescription Players = new QueryDescription().WithAll<CombatMovementComponent, CharacterRigComponent, AimComponent>();
    private static readonly QueryDescription Cameras = new QueryDescription().WithAll<CameraComponent>();
    private readonly List<Entity> _suspended = new();

    /// <summary>The aim camera is wanted (Single Player / connect turn it on; V toggles; leaving turns it off).</summary>
    public bool Enabled { get; private set; }
    /// <summary>The aim camera is the active camera right now.</summary>
    public bool Active { get; private set; }
    public Entity Player { get; private set; } = Entity.Null;
    /// <summary>Accumulated mouse look this frame (tests can inject).</summary>
    public Vector2 InjectedLook;
    /// <summary>Tests: right-mouse ADS without a mouse.</summary>
    public bool? InjectedAds;

    /// <summary>Swing to the side view on lanes (off: over the shoulder with tank controls everywhere).</summary>
    public bool AutoLaneFraming = true;
    /// <summary>
    /// Over the shoulder, the move keys push the character relative to the camera and the body turns to the way it goes
    /// (<see cref="CombatMovementComponent.CameraRelativeMove"/>). Off: the older tank controls (A/D turn the body and the camera).
    /// </summary>
    public bool CameraRelativeMovement = true;
    /// <summary>Seconds for the camera to swing between the shoulder and the side view.</summary>
    public float TransitionTime = 0.7f;
    /// <summary>The player is on a lane with side-view framing and lane controls.</summary>
    public bool LaneMode { get; private set; }
    /// <summary>0 (over the shoulder) .. 1 (side view), linear in time; <see cref="LaneFraming"/> is the eased blend.</summary>
    public float LaneProgress { get; private set; }
    public float LaneFraming => LaneProgress * LaneProgress * (3f - 2f * LaneProgress);
    /// <summary>Where the cursor meets the combat plane (lane mode), world.</summary>
    public Vector3 CursorTarget { get; private set; }
    public bool HasCursorTarget { get; private set; }

    private ViewSettings? _view;
    /// <summary>First or third person, as the player left it.</summary>
    public ViewSettings View => _view ??= ViewSettings.Load(LogWarning);

    public void Enable() => Enabled = true;

    public void Disable()
    {
        Enabled = false;
        Deactivate();
    }

    /// <summary>The local player character (rigged and player-controlled; when networked, the predicted one).</summary>
    public Entity FindLocalPlayer()
    {
        Entity found = Entity.Null;
        Core.World.Query(in Players, (Entity e, ref CombatMovementComponent m) =>
        {
            if (found != Entity.Null || !m.PlayerControlled) return;
            if (e.Has<NetworkIdComponent>() && !e.Has<PredictedLocallyComponent>()) return;
            found = e;
        });
        return found;
    }

    public override void Update(float deltaTime)
    {
        bool inGame = _screens.HasStarted && _screens.CurrentScreen.Length == 0 && !_console.IsOpen;
        if (Enabled && inGame && !Input.IsKeyboardCapturedByUi && InputActions.IsPressed(GameAction.ToggleCamera))
        {
            View.FirstPerson = !View.FirstPerson;
            View.Save(LogWarning);
        }
        if (!Enabled && inGame && !Input.IsKeyboardCapturedByUi && InputActions.IsPressed(GameAction.ToggleCamera) && _combatCamera.IsActive && FindLocalPlayer() != Entity.Null)
        {
            _combatCamera.Deactivate();
            Enabled = true;
        }

        if (!Enabled) { if (Active) Deactivate(); return; }

        Player = FindLocalPlayer();
        if (Player == Entity.Null) { if (Active) Deactivate(); return; }

        var rig = Player.Get<CharacterRigComponent>();
        if (!SkeletonHierarchy.IsAlive(rig.Camera) || !rig.Camera.Has<CameraComponent>()) return; // rig builds at PostPhysics

        Activate(rig.Camera);
        // A lane is seen from the side.
        Player.Get<CharacterRigComponent>().FirstPerson = View.FirstPerson && !(AutoLaneFraming && Player.Get<CombatMovementComponent>() is { Initialized: true, InFreeZone: false });
        ref var move = ref Player.Get<CombatMovementComponent>();
        bool wasLane = LaneMode;
        LaneMode = AutoLaneFraming && move.Initialized && !move.InFreeZone;
        move.TankLaneControls = !LaneMode;
        move.FollowLook = true;
        move.CameraRelativeMove = CameraRelativeMovement;
        LaneProgress = Asswipe.Shared.Movement.LaneMath.MoveTowards(LaneProgress, LaneMode ? 1f : 0f, deltaTime / MathF.Max(0.05f, TransitionTime));

        ref var aim = ref Player.Get<AimComponent>();
        // Ran off the end of a lane into the arena: the shoulder camera swings in behind, looking the way we ran.
        if (wasLane && !LaneMode && move.ArenaCarry != 0) aim.Yaw = move.ArenaCarryYaw;
        Vector2 look = InjectedLook;
        InjectedLook = Vector2.Zero;
        aim.Aiming = InjectedAds ?? (inGame && InputActions.IsDown(GameAction.AimDownSights) && !InputActions.IsDown(GameAction.Interact));
        HasCursorTarget = false;

        // The operating camera is fitted to the screen's shape.
        var screen = Input.FramebufferSize;
        if (screen.X > 0 && screen.Y > 0) Player.Get<CharacterRigComponent>().ViewAspect = (float)screen.X / screen.Y;

        // At a machine the mouse belongs to the panel: no look, no aim. It stays locked. Alt frees it to leave, but while a hand
        // holds a control it zooms out instead (MachineLeaveSystem), and then the look is as anywhere else.
        bool operating = MachineInteraction.Operating(Core.World, Player) != Entity.Null, away = operating && Player.Get<MachineOperatorComponent>().Away;
        if (away) aim.Aiming = false;
        if (operating && !away)
        {
            aim.Aiming = false;
            bool holds = MachineKeys.Holds(in Player.Get<MachineOperatorComponent>());
            var cursor = InputActions.IsDown(GameAction.Interact) && !holds ? EngineCursorMode.Normal : EngineCursorMode.Raw;
            // Only on a change: setting the mode drops the frame's mouse movement.
            if (inGame && Input.CursorMode != cursor) Input.SetCursorMode(cursor);
            return;
        }

        // At a machine's board, or with an item up to the eyes, the pointer is free to work on it.
        if (Player.Has<BoardWorkerComponent>() || CloseLookView.Active(Player))
        {
            aim.Aiming = false;
            if (inGame && Input.CursorMode == EngineCursorMode.Raw) Input.SetCursorMode(EngineCursorMode.Normal);
            return;
        }

        if (LaneMode)
        {
            // Side view: the cursor is free and the aim goes where it meets the lane's combat plane.
            if (inGame && Input.CursorMode == EngineCursorMode.Raw) Input.SetCursorMode(EngineCursorMode.Normal);
            CursorAim(Player, rig, ref aim);
            return;
        }

        // Mouse look, only while the game has the mouse. Holding Alt hands the mouse to the player as a pointer
        // (AltClickSystem): the cursor is freed and the view stops turning until Alt is let go.
        bool altFree = inGame && InputActions.IsDown(GameAction.Interact);
        if (altFree)
        {
            if (Input.CursorMode == EngineCursorMode.Raw) Input.SetCursorMode(EngineCursorMode.Normal);
            return;
        }
        if (inGame && Input.CursorMode != EngineCursorMode.Raw) Input.SetCursorMode(EngineCursorMode.Raw);
        if (inGame && Input.CursorMode == EngineCursorMode.Raw) look += Input.MouseDelta;
        float sens = rig.LookSensitivity * (aim.Aiming ? 0.6f : 1f);
        aim.Yaw -= look.X * sens;
        aim.Pitch -= look.Y * sens;

        // Tank turning (A/D) carries the look round with the body, so the camera stays behind it (only with tank controls:
        // over the shoulder A/D strafe and the camera stays where the mouse put it).
        if (inGame && !Input.IsKeyboardCapturedByUi && move.InFreeZone && !move.CameraRelativeMove && !move.VelocityFacing && move.ArenaCarry == 0 && move.Maneuver == Maneuver.None)
            aim.Yaw -= InputActions.Axis(GameAction.MoveLeft, GameAction.MoveRight) * move.TurnRate * (MathF.PI / 180f) * Math.Clamp(deltaTime, 0f, 0.05f);
    }

    /// <summary>
    /// Lane mode: casts the cursor from the camera being shown onto the combat plane (the vertical plane along the lane,
    /// through the shoulder) and aims the shoulder at that point.
    /// </summary>
    private void CursorAim(Entity player, in CharacterRigComponent rig, ref AimComponent aim)
    {
        var body = player.Get<TransformComponent>();
        if (!_lanes.TryGetTrackFrame(body.Position, out var frame, out _)) return;
        if (!SkeletonHierarchy.IsAlive(rig.Camera) || !rig.Camera.Has<CameraComponent>()) return;
        var ct = rig.Camera.Get<TransformComponent>();
        float fov = rig.Camera.Get<CameraComponent>().FieldOfView * MathF.PI / 180f;
        var size = Input.FramebufferSize;
        float aspect = size.X > 0 && size.Y > 0 ? (float)size.X / size.Y : 16f / 9f;

        Vector3 camPos = new((float)ct.Position.X, (float)ct.Position.Y, (float)ct.Position.Z);
        Vector3 fwd = Vector3.Transform(-Vector3.UnitZ, ct.Rotation);
        Vector3 camUp = Vector3.Transform(Vector3.UnitY, ct.Rotation);
        Vector3 camRight = Vector3.Transform(Vector3.UnitX, ct.Rotation);
        float tanHalf = MathF.Tan(fov * 0.5f);
        Vector2 ndc = Input.NormalizedMouseNDC;
        Vector3 ray = Vector3.Normalize(fwd + camRight * (ndc.X * tanHalf * aspect) + camUp * (ndc.Y * tanHalf));

        Vector3 up = Vector3.Transform(Vector3.UnitY, body.Rotation);
        Vector3 shoulder = new Vector3((float)body.Position.X, (float)body.Position.Y, (float)body.Position.Z) + up * rig.ShoulderHeight;
        Vector3 n = frame.Across;
        float denom = Vector3.Dot(ray, n);
        if (MathF.Abs(denom) < 1e-4f) return;
        float t = Vector3.Dot(shoulder - camPos, n) / denom;
        if (t <= 0f) return;
        Vector3 hit = camPos + ray * t;
        Vector3 to = hit - shoulder;
        float len = to.Length();
        CursorTarget = hit;
        HasCursorTarget = true;
        if (len < 0.25f) return;
        aim.Yaw = Asswipe.Shared.Systems.Movement.CombatMovementSystem.YawOf(up, to);
        aim.Pitch = MathF.Asin(Math.Clamp(Vector3.Dot(to / len, up), -1f, 1f));
        aim.Initialized = true;
    }

    private void Activate(Entity camera)
    {
        if (Active && camera.Get<CameraComponent>().IsActive) return;
        if (_combatCamera.IsActive) _combatCamera.Deactivate();
        _suspended.Clear();
        Core.World.Query(in Cameras, (Entity e, ref CameraComponent c) =>
        {
            if (e == camera || !c.IsActive) return;
            c.IsActive = false;
            _suspended.Add(e);
        });
        camera.Get<CameraComponent>().IsActive = true;
        Active = true;
    }

    private void Deactivate()
    {
        if (!Active) return;
        Active = false;
        if (SkeletonHierarchy.IsAlive(Player) && Player.Has<CharacterRigComponent>())
        {
            var cam = Player.Get<CharacterRigComponent>().Camera;
            if (SkeletonHierarchy.IsAlive(cam) && cam.Has<CameraComponent>()) cam.Get<CameraComponent>().IsActive = false;
        }
        foreach (var e in _suspended)
            if (SkeletonHierarchy.IsAlive(e) && e.Has<CameraComponent>()) e.Get<CameraComponent>().IsActive = true;
        _suspended.Clear();
        if (Input.CursorMode == EngineCursorMode.Raw) Input.SetCursorMode(EngineCursorMode.Normal);
    }
}
