using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Silk.NET.Input;

namespace Asswipe.Client.Systems.Movement;

/// <summary>
/// Keyboard to <see cref="MovementIntent"/> for characters with <see cref="CombatMovementComponent.PlayerControlled"/>, while a
/// <see cref="CombatCameraComponent"/> camera is active (console: <c>combat on</c>).
///
/// <para>Lane mode (side camera): A/D run along the track, W/S hop a lane away/toward the camera. With the aim camera
/// (<see cref="AimCameraSystem"/>) lanes use tank controls too: W/S drive along the facing, A/D turn round, Q/E hop to the lane
/// on the body's left/right. Free-roam zones (tank controls):
/// W/S forward/back, A/D turn. Both: Shift run, Space jump (near a wall in the air: wall run / climb; on a wall: wall
/// jump), Q/E sidestep (lane hop or strafe, with evasion frames), Alt (or double-tapping S in tank mode): backdash, F dash,
/// C duck. Keys are ignored while UI has the keyboard (console, text fields).</para>
///
/// Runs at Main / -75, before CombatMovementSystem.
/// </summary>
public sealed class CombatInputSystem : EntitySystem
{
    [Dependency] private AimCameraSystem _aimCamera = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -75;

    /// <summary>Seconds between two "back" taps that count as a backdash.</summary>
    public float DoubleTapWindow = 0.25f;

    private readonly QueryDescription _query = new QueryDescription().WithAll<CombatMovementComponent>();
    private readonly QueryDescription _combatCameras = new QueryDescription().WithAll<Asswipe.Shared.Components.Graphics.CameraComponent, CombatCameraComponent>();

    /// <summary>Read the keyboard even without an active combat camera (tests, custom cameras).</summary>
    public bool AlwaysRead;
    private float _sinceBackTap = 10f;
    private Key _lastBackKey;

    public override void Update(float deltaTime)
    {
        _sinceBackTap += deltaTime;
        bool combatCamera = AlwaysRead;
        Core.World.Query(in _combatCameras, (ref Asswipe.Shared.Components.Graphics.CameraComponent c) => combatCamera |= c.IsActive);
        combatCamera |= _aimCamera.Active;
        if (!combatCamera) return; // the dev fly camera owns WASD
        Core.World.Query(in _query, (Entity e, ref CombatMovementComponent move) =>
        {
            if (!move.PlayerControlled) return;
            Read(ref move);
            if (e.Has<CombatActionComponent>()) ReadCombat(ref e.Get<CombatActionComponent>());
        });
    }

    private void Read(ref CombatMovementComponent move)
    {
        var intent = move.Intent;
        float x = (Input.IsKeyDown(Key.D) ? 1f : 0f) - (Input.IsKeyDown(Key.A) ? 1f : 0f);
        float y = (Input.IsKeyDown(Key.W) ? 1f : 0f) - (Input.IsKeyDown(Key.S) ? 1f : 0f);
        intent.Move = new Vector2(x, y);
        intent.Run = Input.IsKeyDown(Key.ShiftLeft) || Input.IsKeyDown(Key.ShiftRight);
        intent.Duck = Input.IsKeyDown(Key.C);
        if (Input.IsKeyPressed(Key.Space)) intent.Jump = true;
        if (Input.IsKeyPressed(Key.Q)) intent.Sidestep = -1;
        if (Input.IsKeyPressed(Key.E)) intent.Sidestep = 1;
        if (Input.IsKeyPressed(Key.F)) intent.Dash = true;
        if (Input.IsKeyPressed(Key.AltLeft) || Input.IsKeyPressed(Key.AltRight)) intent.Backdash = true;

        // Double-tap back (S) in tank mode. In lane mode A/D turn the character around, so backdash is Alt there.
        Key back = Key.S;
        if (move.InFreeZone && Input.IsKeyPressed(back))
        {
            if (_sinceBackTap < DoubleTapWindow && _lastBackKey == back) { intent.Backdash = true; _sinceBackTap = 10f; }
            else { _sinceBackTap = 0f; _lastBackKey = back; }
        }
        move.Intent = intent;
    }

    private static readonly Key[] SlotKeys = { Key.Number1, Key.Number2, Key.Number3, Key.Number4, Key.Number5 };

    /// <summary>J / left mouse attack (hold to draw a bow), K heavy, T throw (during a swing's recovery: cut-to-throw),
    /// L / right mouse block, C duck, R reload, 1-5 pick a slot, 0 unarmed, X next weapon.</summary>
    private void ReadCombat(ref CombatActionComponent a)
    {
        var intent = a.Intent;
        bool mouse = !Input.IsMouseCapturedByUi;
        bool lmb = mouse && Input.IsMouseButtonDown(MouseButton.Left);
        // With the aim camera the right mouse aims down sights (AimCameraSystem); block stays on L.
        bool rmb = mouse && !_aimCamera.Active && Input.IsMouseButtonDown(MouseButton.Right);
        if (Input.IsKeyPressed(Key.J) || (mouse && Input.IsMouseButtonPressed(MouseButton.Left))) intent.Attack = true;
        intent.AttackHeld = Input.IsKeyDown(Key.J) || lmb;
        if (Input.IsKeyPressed(Key.K)) intent.Heavy = true;
        if (Input.IsKeyPressed(Key.T)) intent.Throw = true;
        intent.Block = Input.IsKeyDown(Key.L) || rmb;
        intent.Duck = Input.IsKeyDown(Key.C);
        if (Input.IsKeyPressed(Key.R)) intent.Reload = true;
        for (int i = 0; i < SlotKeys.Length; i++) if (Input.IsKeyPressed(SlotKeys[i])) intent.SwapTo = i;
        if (Input.IsKeyPressed(Key.Number0)) intent.SwapTo = -1;
        if (Input.IsKeyPressed(Key.X)) intent.SwapStep = 1;
        a.Intent = intent;
    }

}
