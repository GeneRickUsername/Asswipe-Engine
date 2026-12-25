namespace Asswipe.Shared.Network.Messages;

[Flags]
public enum PlayerButtons : uint
{
    None = 0,
    Run = 1 << 0,
    Duck = 1 << 1,
    Jump = 1 << 2,         // edge
    QuickDuck = 1 << 3,    // edge
    Backstep = 1 << 4,     // edge (back leap)
    DodgeLeft = 1 << 5,    // edge
    DodgeRight = 1 << 6,   // edge
    Aiming = 1 << 7,
    Attack = 1 << 8,       // edge
    AttackHeld = 1 << 9,
    Heavy = 1 << 10,       // edge
    Throw = 1 << 11,       // edge
    Reload = 1 << 13,      // edge
    SwapNext = 1 << 14,    // edge
    FirearmDrawn = 1 << 15,
    Trigger = 1 << 16,
    TriggerPull = 1 << 17, // edge
    FollowLook = 1 << 18,  // the body follows the aim (aim camera on)
    CameraRelative = 1 << 20, // free movement relative to the camera (over the shoulder); off = tank controls
    Roll = 1 << 21,        // held: ball roll (starts on the press)
    StanceDown = 1 << 22,  // edge: one stance tier down (crawl, prone)
    Grip = 1 << 23,        // held: hold on to an edge, or to anything while floating
    FaceLook = 1 << 24,    // held: the body turns to where it looks, not where it goes
    LaneControls = 1 << 19, // side-view lane controls (the camera frames the lane from the side); off = tank controls
}

