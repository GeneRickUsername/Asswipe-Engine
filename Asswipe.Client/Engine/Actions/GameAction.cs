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
    /// <summary>Hold: hang on to a ledge, or to anything in reach while floating. Blocking has no button: it is automatic.</summary>
    HoldOn,
    // StanceDown, (unarmed movement rework: no side/back leaps, duck or prone)

    // Combat
    Attack,
    Throw,
    /// <summary>Takes hold of the opponent with a free hand, or lets go; with back held, breaks free of a hold.</summary>
    Grab,
    Reload,
    /// <summary>Hold to interact: while held the mouse interacts with the world (click to grab, or stow what is in hand).</summary>
    Interact,
    /// <summary>Switches which hand is active (the one that grabs first).</summary>
    SwitchHand,
    /// <summary>With Interact held: turns the part in hand from flat to upright, or back.</summary>
    TurnPart,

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

    // Voice
    /// <summary>Hold to talk, when voice chat is set to push to talk.</summary>
    Talk,
    MuteVoice,
    /// <summary>The next channel of the comm unit you wear; after the last it is off.</summary>
    CommChannel,

    // Interface
    /// <summary>Opens and closes the panel with what one's character is good at.</summary>
    CharacterPanel,
    /// <summary>Looks at the screen of the device in one's hand, and stops looking.</summary>
    UseDevice,
    /// <summary>Brings the item in one's hand up to one's eyes, and lowers it.</summary>
    LookClosely,
}


