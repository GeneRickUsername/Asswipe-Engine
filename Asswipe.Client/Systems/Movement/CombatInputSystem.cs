using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Engine.Actions;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Client.Systems.Combat;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Body;

namespace Asswipe.Client.Systems.Movement;

/// <summary>
/// Input actions (<see cref="InputActions"/>, rebindable in Options > Controls) to <see cref="MovementIntent"/> for characters with <see cref="CombatMovementComponent.PlayerControlled"/>, while a
/// <see cref="CombatCameraComponent"/> camera is active (console: <c>combat on</c>).
///
/// <para>Overgrowth-style controls for the unarmed player: WASD push the body relative to the camera, Shift runs (the
/// speed builds from the walk to the run), Space jumps (near a wall: wall run / climb; on a wall: wall jump), Ctrl
/// crouches when slow, rolls when running and flips in the air, toward the keys held; C crouches too. Keys are ignored
/// while UI has the keyboard (console, text fields). The keys named here are the defaults; every one is a
/// <see cref="GameAction"/>, and nothing in this system reads a raw key.</para>
///
/// Runs at Main / -75, before CombatMovementSystem.
/// </summary>
public sealed class CombatInputSystem : EntitySystem
{
    [Dependency] private AimCameraSystem _aimCamera = default!;
    [Dependency] private HitReactionSystem _hitReactions = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -75;


    private readonly QueryDescription _query = new QueryDescription().WithAll<CombatMovementComponent>();
    private readonly QueryDescription _combatCameras = new QueryDescription().WithAll<CameraComponent, CombatCameraComponent>();

    /// <summary>Read the keyboard even without an active combat camera (tests, custom cameras).</summary>
    public bool AlwaysRead;

    public override void Update(float deltaTime)
    {
        bool combatCamera = AlwaysRead;
        Core.World.Query(in _combatCameras, (ref CameraComponent c) => combatCamera |= c.IsActive);
        combatCamera |= _aimCamera.Active;
        if (!combatCamera) return; // the dev fly camera owns WASD
        bool ragdollKey = !Input.IsKeyboardCapturedByUi && InputActions.IsPressed(GameAction.Ragdoll);
        bool pressKey = !Input.IsKeyboardCapturedByUi && InputActions.IsDown(GameAction.PressWound);
        _ragdollToggles.Clear();
        Core.World.Query(in _query, (Entity e, ref CombatMovementComponent move) =>
        {
            if (!move.PlayerControlled) return;
            if (ragdollKey) _ragdollToggles.Add(e);
            Read(ref move);
            if (e.Has<CombatActionComponent>())
            {
                ReadCombat(ref e.Get<CombatActionComponent>());
                // On a wall the block button is the grip: no guard (or swing) while climbing.
                if (move.Mode is MovementMode.Climb or MovementMode.LedgeHang or MovementMode.LedgeClimb)
                {
                    ref var ci = ref e.Get<CombatActionComponent>().Intent;
                    ci.Block = false; ci.Attack = false; ci.AttackHeld = false; ci.Heavy = false;
                }
            }
            if (e.Has<FirearmComponent>()) ReadFirearm(e);
            if (pressKey && e.Has<CirculationComponent>())
            {
                // A hand on the wound: it cannot swing or guard at the same time.
                Asswipe.Client.Systems.Body.CirculationSystem.PressWound(e);
                if (e.Has<CombatActionComponent>())
                {
                    ref var ci = ref e.Get<CombatActionComponent>().Intent;
                    ci.Block = false; ci.Attack = false; ci.AttackHeld = false; ci.Heavy = false;
                }
            }
        });
        // After the query: going limp adds components (structural change).
        foreach (var e in _ragdollToggles) _hitReactions.ToggleRagdoll(e);
    }

    private readonly List<Arch.Core.Entity> _ragdollToggles = new();

    private void Read(ref CombatMovementComponent move)
    {
        var intent = move.Intent;
        float x = InputActions.Axis(GameAction.MoveLeft, GameAction.MoveRight);
        float y = InputActions.Axis(GameAction.MoveBack, GameAction.MoveForward);
        intent.Move = new Vector2(x, y);
        intent.Run = InputActions.IsDown(GameAction.Run);
        intent.Duck = InputActions.IsDown(GameAction.Crouch);
        intent.Roll = InputActions.IsDown(GameAction.Roll);
        // The right mouse button grabs walls as it always did: it is the heavy attack now, and block moved to F / L.
        intent.Grip = InputActions.IsDown(GameAction.Block) || InputActions.IsDown(GameAction.HeavyAttack);
        if (InputActions.IsPressed(GameAction.Jump)) intent.Jump = true;
        move.Intent = intent;
    }

    /// <summary>The character's held weapon is a firearm and it is not mid-swap.</summary>
    public bool FirearmInHand(Entity e)
    {
        if (!e.Has<NaturalWeaponsComponent>()) return true; // a standalone firearm is always in hand
        var l = new WeaponView(e);
        if (l.Current < 0 || l.Current >= l.Count) return false;
        if (e.Has<CombatActionComponent>() && e.Get<CombatActionComponent>().State == CombatActionState.Swapping) return false;
        var id = l.IdAt(l.Current);
        return id != null && Proto.TryIndex<CombatWeaponPrototype>(id)?.Kind == WeaponKind.Firearm;
    }

    /// <summary>
    /// Receiver-style handling while the firearm is in hand (default keys; all are actions): left mouse / J pulls the trigger (one press, one hammer fall),
    /// G drops the magazine into the pouch, Z seats the fullest one, R racks the slide, B works the slide stop (release a
    /// locked slide, or lock it open), N toggles the safety, H press-checks the chamber, Y thumbs the hammer back. The
    /// combat layer's own attack and reload are taken off those inputs meanwhile.
    /// </summary>
    private void ReadFirearm(Entity e)
    {
        ref var f = ref e.Get<FirearmComponent>();
        var intent = f.Intent;
        intent.Drawn = FirearmInHand(e);
        // A firearm only fires zoomed in: right mouse (aim down sights) held, then the attack button pulls the trigger.
        bool zoomed = e.Has<AimComponent>() && e.Get<AimComponent>().Aiming;
        intent.Trigger = intent.Drawn && zoomed && InputActions.IsDown(GameAction.Attack);
        if (intent.Drawn && zoomed && InputActions.IsPressed(GameAction.Attack)) intent.Pull = true;
        if (intent.Drawn)
        {
            foreach (var (action, step) in HandlingActions)
                if (InputActions.IsPressed(action)) intent.Step = step;
        }
        f.Intent = intent;

        if (intent.Drawn && e.Has<CombatActionComponent>())
        {
            ref var a = ref e.Get<CombatActionComponent>().Intent;
            a.Attack = a.AttackHeld = a.Reload = a.Grab = false;
        }
    }

    public static readonly (GameAction Action, FirearmStep Step)[] HandlingActions =
    {
        (GameAction.EjectMagazine, FirearmStep.EjectMagazine),
        (GameAction.InsertMagazine, FirearmStep.InsertMagazine),
        (GameAction.RackSlide, FirearmStep.RackSlide),
        (GameAction.SlideStop, FirearmStep.SlideStop),
        (GameAction.ToggleSafety, FirearmStep.ToggleSafety),
        (GameAction.PressCheck, FirearmStep.PressCheck),
        (GameAction.CockHammer, FirearmStep.CockHammer),
    };

    /// <summary>J / left mouse attack (hold to strike and keep striking, let go early to feint; hold to draw a bow), T throw (during a swing's recovery: cut-to-throw),
    /// F / L block (middle mouse too while the aim camera is off: that button is aim-down-sights otherwise), C duck, R reload,
    /// G grab (with a firearm in hand G drops its magazine instead),
    /// Alt opens the item menu (draw and stow). Default keys; all are actions.</summary>
    private void ReadCombat(ref CombatActionComponent a)
    {
        var intent = a.Intent;
        // With the aim camera, aim-down-sights is its own thing (AimCameraSystem); without it, that button blocks.
        bool adsBlocks = !_aimCamera.Active && InputActions.IsDown(GameAction.AimDownSights);
        if (InputActions.IsPressed(GameAction.Attack)) intent.Attack = intent.HoldToStrike = true;
        intent.AttackHeld = InputActions.IsDown(GameAction.Attack);
        // The direction held picks among the move map's moves (forward and back win over the sides).
        intent.Direction = InputActions.IsDown(GameAction.MoveForward) ? MoveDirection.Forward
            : InputActions.IsDown(GameAction.MoveBack) ? MoveDirection.Back
            : InputActions.IsDown(GameAction.MoveLeft) ? MoveDirection.Left
            : InputActions.IsDown(GameAction.MoveRight) ? MoveDirection.Right
            : MoveDirection.Neutral;
        if (InputActions.IsPressed(GameAction.Throw)) intent.Throw = true;
        intent.Block = InputActions.IsDown(GameAction.Block) || adsBlocks;
        intent.Duck = InputActions.IsDown(GameAction.Crouch);
        if (InputActions.IsPressed(GameAction.Reload)) intent.Reload = true;
        if (InputActions.IsPressed(GameAction.Grab)) intent.Grab = true;
        // Alt takes the mouse: a click is an interaction (AltClickSystem), not an attack.
        if (InputActions.IsDown(GameAction.Interact)) { intent.Attack = intent.AttackHeld = intent.Heavy = false; }
        a.Intent = intent;
    }

}
