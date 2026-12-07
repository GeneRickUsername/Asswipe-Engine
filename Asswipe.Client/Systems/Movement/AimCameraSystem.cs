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

namespace Asswipe.Client.Systems.Movement;

/// <summary>
/// The local player's over-the-shoulder aim camera: makes the camera at the end of the player's
/// <see cref="CharacterRigComponent"/> pole the active camera, locks the cursor while no menu or console is up, and turns
/// mouse motion into <see cref="AimComponent"/> yaw/pitch (world space, so it never touches the body's tank-control yaw).
/// The AimDownSights action (right mouse) aims down sights. ToggleCamera (V) swaps between this camera and the side-view combat camera.
///
/// <para>The local player is the player-controlled rigged character: in single player the one Single Player spawned, when
/// connected the one the server assigned (<see cref="PredictedLocallyComponent"/>). While this camera is on, the player
/// uses tank controls on lanes too (<see cref="CombatMovementComponent.TankLaneControls"/>).</para>
///
/// Runs at Main / -77, before CombatInputSystem (-75) reads the keyboard.
/// </summary>
public sealed class AimCameraSystem : EntitySystem
{
    [Dependency] private UiScreenSystem _screens = default!;
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private CombatCameraSystem _combatCamera = default!;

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
        bool inGame = _screens.CurrentScreen.Length == 0 && !_console.IsOpen;
        if (Enabled && inGame && !Input.IsKeyboardCapturedByUi && InputActions.IsPressed(GameAction.ToggleCamera))
        {
            if (Active) { Deactivate(); if (!_combatCamera.IsActive) _combatCamera.Activate(out _); Enabled = false; }
            return;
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
        ref var move = ref Player.Get<CombatMovementComponent>();
        move.TankLaneControls = true;

        // Mouse look, only while the game has the mouse.
        if (inGame && Input.CursorMode != EngineCursorMode.Raw) Input.SetCursorMode(EngineCursorMode.Raw);
        ref var aim = ref Player.Get<AimComponent>();
        Vector2 look = InjectedLook;
        InjectedLook = Vector2.Zero;
        if (inGame && Input.CursorMode == EngineCursorMode.Raw) look += Input.MouseDelta;
        float sens = rig.LookSensitivity * (aim.Aiming ? 0.6f : 1f);
        aim.Yaw -= look.X * sens;
        aim.Pitch -= look.Y * sens;
        aim.Aiming = InjectedAds ?? (inGame && InputActions.IsDown(GameAction.AimDownSights));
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
