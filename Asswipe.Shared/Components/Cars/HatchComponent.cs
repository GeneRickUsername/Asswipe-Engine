using System.Numerics;
using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Components.Cars;

/// <summary>
/// Interactive vehicle or bunker hatch (e.g., tank cupola, APC rear ramp, spacecraft airlock).
/// When closed, acts as solid armor and seals atmosphere (<see cref="SealsAir"/>).
/// When opened via Alt-click, allows guided traversal between <see cref="OutsidePoint"/> and <see cref="InsidePoint"/>
/// (or seated cupola turned-out stance) without snagging character physics capsules on tight apertures.
/// </summary>
public struct HatchComponent : IComponent
{
    /// <summary>Local pivot point of the hinged hatch lid.</summary>
    public Vector3 LidPivot;
    /// <summary>Local hinge axis around which the lid rotates when opening.</summary>
    public Vector3 HingeAxis;
    /// <summary>Target opening angle in degrees when open (default 105 deg).</summary>
    public float OpenAngleDeg;
    /// <summary>Local point outside the hatch where players stand to enter or exit to.</summary>
    public Vector3 OutsidePoint;
    /// <summary>Local point inside the vehicle/hull where players are guided upon entering.</summary>
    public Vector3 InsidePoint;
    /// <summary>Local point for turned-out cupola stance when seated and open.</summary>
    public Vector3 TurnedOutPoint;
    /// <summary>True when the hatch is currently open.</summary>
    public bool IsOpen;
    /// <summary>Smooth 0..1 animation progress of the lid.</summary>
    public float OpenProgress;
    /// <summary>Animation speed in full-strokes per second.</summary>
    public float OpenSpeed;
    /// <summary>Armor thickness in mm when closed (0 when open).</summary>
    public float ArmorThicknessMm;
    /// <summary>Whether the closed hatch maintains an airtight BlockAir seal.</summary>
    public bool SealsAir;
    /// <summary>Whether seated crew can toggle turned-out mode through this hatch.</summary>
    public bool SupportsTurnedOut;
    /// <summary>A door: once it is open people walk through it by themselves, and a click shuts it.</summary>
    public bool IsDoor;
    /// <summary>True when a seated crew member is currently turned out above the cupola.</summary>
    public bool TurnedOut;
    /// <summary>When true, this hatch has an interior dogging/lock wheel that locks it from the inside.</summary>
    public bool HasLockWheel;
    /// <summary>Interior lock wheel rotation (0 = unlocked/undogged, 1 = fully dogged/locked from inside).</summary>
    public float LockWheelProgress;
    /// <summary>When true, external Alt-clicks/drags cannot open the hatch.</summary>
    public bool Locked;
    /// <summary>1D hinge angular velocity (normalized stroke/sec) for smooth Amnesia/Receiver-style swing &amp; inertia.</summary>
    public float HingeVelocity;
    /// <summary>True while a player is actively holding Alt+LMB to rotate the lid in 1D.</summary>
    public bool ManualDrag;
    /// <summary>Visual size (m) of the hinged lid plate for runtime lid rendering.</summary>
    public Vector3 LidSize;
    /// <summary>Optional tag for identifying the hatch (e.g., "CommanderCupola", "RearRamp").</summary>
    public string? Tag;

    public HatchComponent()
    {
        LidPivot = new Vector3(0f, 0.85f, -0.35f);
        HingeAxis = Vector3.UnitX;
        OpenAngleDeg = 105f;
        OutsidePoint = new Vector3(0f, 1.35f, -0.2f);
        InsidePoint = new Vector3(0f, -0.55f, 0f);
        TurnedOutPoint = new Vector3(0f, 0.95f, -0.15f);
        IsOpen = false;
        OpenProgress = 0f;
        OpenSpeed = 3.2f;
        ArmorThicknessMm = 40f;
        SealsAir = true;
        SupportsTurnedOut = true;
        TurnedOut = false;
        HasLockWheel = true;
        LockWheelProgress = 0f;
        Locked = false;
        HingeVelocity = 0f;
        ManualDrag = false;
        LidSize = new Vector3(0.68f, 0.06f, 0.68f);
        Tag = "Hatch";
    }
}

/// <summary>
/// Physical 1D hinged door (bunker door, bulkhead, vehicle door) that swings open smoothly via Alt-click-and-hold
/// 1D mouse rotation, with optional interior lock wheel/bolt.
/// </summary>
public struct HingedDoorComponent : IComponent
{
    public Vector3 HingePivot;
    public Vector3 HingeAxis;
    public float OpenAngleDeg;
    public float OpenProgress;
    public float HingeVelocity;
    public bool ManualDrag;
    public bool HasLockWheel;
    public float LockWheelProgress;
    public bool Locked;
    public Vector3 DoorSize;

    public HingedDoorComponent()
    {
        HingePivot = new Vector3(-0.45f, 0f, 0f);
        HingeAxis = Vector3.UnitY;
        OpenAngleDeg = 105f;
        OpenProgress = 0f;
        HingeVelocity = 0f;
        ManualDrag = false;
        HasLockWheel = false;
        LockWheelProgress = 0f;
        Locked = false;
        DoorSize = new Vector3(0.90f, 2.05f, 0.08f);
    }
}

/// <summary>
/// Diegetic in-world Factory Floor terminal: Alt-clicking opens the Factory Floor editor in-world.
/// </summary>
public struct FactoryTerminalComponent : IComponent
{
    public float InteractRange;
    public string? Label;

    public FactoryTerminalComponent()
    {
        InteractRange = 3.0f;
        Label = "Factory Floor Terminal";
    }
}

/// <summary>
/// Diegetic in-world Arms & Armor Workbench station: Alt-clicking opens the unified Workbench editor.
/// </summary>
public struct WorkbenchStationComponent : IComponent
{
    public float InteractRange;
    public string? DefaultTab;
    public string? Label;

    public WorkbenchStationComponent()
    {
        InteractRange = 2.8f;
        DefaultTab = "Arms";
        Label = "Arms & Armor Workbench";
    }
}
