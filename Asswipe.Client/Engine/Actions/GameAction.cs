namespace Asswipe.Client.Engine.Actions;

/// <summary>
/// A logical thing the player can do. Gameplay systems ask <see cref="InputActions"/> about these instead of reading raw
/// keys, so every binding can be changed in Options > Controls (and is saved to the keybinds file).
/// </summary>
public enum GameAction
{
    // Movement
    MoveForward,
    MoveBack,
    MoveLeft,
    MoveRight,
    Run,
    Jump,
    Crouch,

    // Maneuvers
    // DodgeLeft, (unarmed movement rework: no side/back leaps, duck or prone)
    // DodgeRight, (unarmed movement rework: no side/back leaps, duck or prone)
    // QuickDuck, (unarmed movement rework: no side/back leaps, duck or prone)
    // Backstep, (unarmed movement rework: no side/back leaps, duck or prone)
    Roll,
    // StanceDown, (unarmed movement rework: no side/back leaps, duck or prone)

    // Combat
    Attack,
    HeavyAttack,
    Throw,
    Block,
    Reload,
    /// <summary>Hold to interact: while held the mouse interacts with the world (click to grab, or stow what is in hand).</summary>
    Interact,
    /// <summary>Switches which hand is active (the one that grabs first).</summary>
    SwitchHand,

    // Firearm handling (only while a firearm is in hand; the trigger is Attack)
    EjectMagazine,
    InsertMagazine,
    RackSlide,
    SlideStop,
    ToggleSafety,
    PressCheck,
    CockHammer,

    // Camera
    AimDownSights,
    ToggleCamera,
    FlyDown,

    // Body
    /// <summary>Go limp (ragdoll) on the spot; press again to get up.</summary>
    Ragdoll,
    /// <summary>Hold: press a hand on the worst wound (it bleeds less and clots faster; an artery only slows).</summary>
    PressWound,
}

/// <summary>
/// Which actions can be live at the same moment. Binding the same input to two actions of one context is a conflict
/// (rebinding takes it off the other action); across contexts it is allowed, e.g. R is both Reload and Rack Slide, because
/// the firearm handling keys replace the combat layer's while a firearm is in hand.
/// </summary>
public enum ActionContext
{
    Gameplay,
    Firearm,
    FlyCamera,
}

/// <summary>Display and default data for one <see cref="GameAction"/>.</summary>
public sealed record ActionInfo(GameAction Action, string Label, string Category, ActionContext Context, InputBinding[] Defaults);
