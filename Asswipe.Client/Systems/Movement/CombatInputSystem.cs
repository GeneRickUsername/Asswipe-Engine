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
            Read(e, ref move, e.Has<CharacterRigComponent>() && e.Get<CharacterRigComponent>().FirstPerson);
            if (e.Has<CombatActionComponent>())
            {
                ReadCombat(e, ref e.Get<CombatActionComponent>());
                if (Asswipe.Shared.Items.CloseLookView.Active(e) || Asswipe.Client.Systems.Hands.HandReachSystem.Busy(e))
                {
                    ref var input = ref e.Get<CombatActionComponent>().Intent;
                    input.Attack = input.AttackHeld = input.Heavy = input.HoldToStrike = input.Throw = input.Block = false;
                }
                // The hands are on the wall, or busy in the water: no swing while climbing or swimming. Nor from a chair.
                if (move.Mode is MovementMode.Swim or MovementMode.Sit or MovementMode.Climb or MovementMode.Scramble or MovementMode.LedgeHang or MovementMode.LedgeClimb)
                {
                    ref var ci = ref e.Get<CombatActionComponent>().Intent;
                    ci.Attack = false; ci.AttackHeld = false; ci.Heavy = false; ci.Block = false;
                }
            }
            if (e.Has<FirearmComponent>()) ReadFirearm(e);
            if (pressKey && e.Has<CirculationComponent>())
            {
                // A hand on the wound: it cannot swing at the same time.
                Asswipe.Client.Systems.Body.CirculationSystem.PressWound(e);
                if (e.Has<CombatActionComponent>())
                {
                    ref var ci = ref e.Get<CombatActionComponent>().Intent;
                    ci.Attack = false; ci.AttackHeld = false; ci.Heavy = false;
                }
            }
        });
        // After the query: going limp adds components (structural change).
        foreach (var e in _ragdollToggles) _hitReactions.ToggleRagdoll(e);
    }

    private readonly List<Arch.Core.Entity> _ragdollToggles = new();
    private readonly Dictionary<Entity, bool> _crouchToggled = new();
    private readonly Dictionary<Entity, bool> _slowWalkToggled = new();

    private void Read(Entity entity, ref CombatMovementComponent move, bool firstPerson)
    {
        var intent = move.Intent;
        float x = InputActions.Axis(GameAction.MoveLeft, GameAction.MoveRight);
        float y = InputActions.Axis(GameAction.MoveBack, GameAction.MoveForward);
        intent.Move = new Vector2(x, y);
        intent.Run = InputActions.IsDown(GameAction.Run);
        bool slowWalkCur = _slowWalkToggled.GetValueOrDefault(entity);
        if (InputActions.IsPressed(GameAction.SlowWalk)) slowWalkCur = !slowWalkCur;
        if (intent.Run) slowWalkCur = false; // Pressing Sprint cleanly exits SlowWalk!
        _slowWalkToggled[entity] = slowWalkCur;
        intent.SlowWalk = slowWalkCur;

        bool crouchPressed = InputActions.IsPressed(GameAction.Crouch);
        bool jumpPressed = InputActions.IsPressed(GameAction.Jump);
        if (crouchPressed) intent.DuckPressed = true;
        if (InputActions.CrouchToggle)
        {
            bool cur = _crouchToggled.GetValueOrDefault(entity);
            // Clear crouch toggle automatically if entering diving, rolling, or flipping;
            // Pressing Ctrl while prone/crawling rises straight into crouch and keeps crouch toggle ON through the rise!
            if (move.LocoAction == LocomotionAction.DolphinDive || move.Maneuver is Maneuver.Roll or Maneuver.AirFlip)
                cur = false;
            else if (move.CrawlHeld && move.PostureTransition == PostureTransition.None)
                cur = crouchPressed || intent.DuckPressed;
            else if (crouchPressed)
                cur = !cur;
            bool stoodFromCrouch = false;
            if (jumpPressed && cur)
            {
                cur = false;
                stoodFromCrouch = true;
            }
            _crouchToggled[entity] = cur;
            intent.Duck = cur;
            if (jumpPressed && !stoodFromCrouch) intent.Jump = true;
        }
        else
        {
            _crouchToggled.Remove(entity);
            intent.Duck = InputActions.IsDown(GameAction.Crouch);
            if (jumpPressed) intent.Jump = true;
        }

        if (InputActions.IsPressed(GameAction.Crawl)) intent.CrawlToggle = true;
        if (InputActions.IsPressed(GameAction.ProneHide)) intent.ProneHideToggle = true;
        if (InputActions.IsPressed(GameAction.Handstand)) intent.HandstandToggle = true;
        if (InputActions.IsPressed(GameAction.Roll)) intent.DiveTap = true;
        intent.Roll = InputActions.IsDown(GameAction.Roll);
        intent.Grip = InputActions.IsDown(GameAction.HoldOn);
        intent.Stoop = 0f;
        intent.FaceLook = firstPerson; // the body is under the eyes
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
    /// Attack fires while aiming and starts melee otherwise. Inspecting the weapon reserves input for its parts.
    /// </summary>
    private void ReadFirearm(Entity e)
    {
        ref var f = ref e.Get<FirearmComponent>();
        var intent = f.Intent;
        intent.Drawn = FirearmInHand(e);
        // Sights change the pose. A button operating a gun part cannot also pull the trigger.
        // If an opponent has gripped the weapon hand, it cannot aim or fire until freed.
        bool free = !Asswipe.Client.Systems.Hands.HandReachSystem.Busy(e) && !InputActions.IsDown(GameAction.Interact) &&
                    (!e.Has<HeldPartComponent>() || e.Get<HeldPartComponent>().ButtonUp) &&
                    FreeLimbStrikeSystem.WeaponFree(e);
        bool aiming = e.Has<AimComponent>() && e.Get<AimComponent>().Aiming;
        bool swinging = e.Has<CombatActionComponent>() && e.Get<CombatActionComponent>().State is
            CombatActionState.Windup or CombatActionState.Active or CombatActionState.Recovery;
        free &= !Asswipe.Shared.Items.CloseLookView.Active(e);
        intent.Trigger = intent.Drawn && free && aiming && !swinging && InputActions.IsDown(GameAction.Attack);
        if (intent.Drawn && free && aiming && !swinging && InputActions.IsPressed(GameAction.Attack)) intent.Pull = true;
        f.Intent = intent;

        if (intent.Drawn && e.Has<CombatActionComponent>())
        {
            ref var a = ref e.Get<CombatActionComponent>().Intent;
            a.Reload = false;
            if (aiming || !free || f.Busy) a.Attack = a.AttackHeld = a.HoldToStrike = a.Heavy = false;
        }
    }

    /// <summary>True when the currently equipped weapon is ranged (firearm or bow) and not mid-swap.</summary>
    private bool RangedInHand(Entity e)
    {
        if (!e.Has<NaturalWeaponsComponent>()) return e.Has<FirearmComponent>();
        var l = new WeaponView(e);
        if (l.Current < 0 || l.Current >= l.Count) return false;
        if (e.Has<CombatActionComponent>() && e.Get<CombatActionComponent>().State == CombatActionState.Swapping) return false;
        var id = l.IdAt(l.Current);
        return id != null && Proto.TryIndex<CombatWeaponPrototype>(id) is { IsRanged: true };
    }

    /// <summary>J / left mouse attack (hold to strike and keep striking, let go early to feint; Shift+attack for heavy; hold to draw a bow),
    /// right mouse active melee block/guard (when not holding a firearm/bow), T throw (during a swing's recovery: cut-to-throw),
    /// C duck, R reload, G grab, Alt opens the item menu (draw and stow).</summary>
    private void ReadCombat(Entity e, ref CombatActionComponent a)
    {
        var intent = a.Intent;
        bool interactDown = InputActions.IsDown(GameAction.Interact);
        if (InputActions.IsPressed(GameAction.Attack))
        {
            intent.Attack = intent.HoldToStrike = true;
            if (InputActions.IsDown(GameAction.Run)) intent.Heavy = true;
        }
        intent.AttackHeld = InputActions.IsDown(GameAction.Attack);
        intent.Block = !interactDown && !RangedInHand(e) && InputActions.IsDown(GameAction.AimDownSights);
        // The direction held picks among the move map's moves (forward and back win over the sides).
        intent.Direction = InputActions.IsDown(GameAction.MoveForward) ? MoveDirection.Forward
            : InputActions.IsDown(GameAction.MoveBack) ? MoveDirection.Back
            : InputActions.IsDown(GameAction.MoveLeft) ? MoveDirection.Left
            : InputActions.IsDown(GameAction.MoveRight) ? MoveDirection.Right
            : MoveDirection.Neutral;
        if (InputActions.IsPressed(GameAction.Throw)) intent.Throw = true;
        intent.Duck = InputActions.CrouchToggle ? InputActions.IsPressed(GameAction.Crouch) : InputActions.IsDown(GameAction.Crouch);
        if (InputActions.IsPressed(GameAction.Reload)) intent.Reload = true;
        if (InputActions.IsPressed(GameAction.Grab)) intent.Grab = true;
        // Alt takes the mouse: a click is an interaction (AltClickSystem), not an attack.
        if (interactDown) { intent.Attack = intent.AttackHeld = intent.Heavy = intent.Block = false; }
        a.Intent = intent;
    }

}
