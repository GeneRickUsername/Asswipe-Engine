using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Machines;

/// <summary>
/// One 1-DOF input of a machine (<c>- type: MachineControl</c>): a button, switch, lever, rotary or slider. It is a damped
/// spring integrated analytically (<see cref="Asswipe.Shared.Machines.MachineJoint"/>), not a physics joint, so the same
/// code runs on the server (which has no Bepu) and the client. Units: degrees for levers and rotaries, meters for
/// buttons and sliders. See machine-interaction/DESIGN.md sections 4 and 9.
/// </summary>
public struct MachineControlComponent : IComponent
{
    /// <summary>Stable name inside its machine ("coin_lever", "key_A").</summary>
    public string Id;
    public ControlKind Kind;

    /// <summary>Geometry, in the machine's space (m). <see cref="Pivot"/> is where the control sits at value 0;
    /// <see cref="Axis"/> is the press or travel direction (button, slider) or the turning axis (lever, rotary);
    /// <see cref="Handle"/> is where the hand takes hold at value 0, and <see cref="Radius"/> how near the cursor must be.</summary>
    public System.Numerics.Vector3 Pivot, Axis, Handle;
    public float Radius;
    /// <summary>How the control's model is turned on the machine: [pitch, yaw, roll] in degrees.</summary>
    public System.Numerics.Vector3 MountDegrees;
    /// <summary>The machine it belongs to (set when the machine spawns it).</summary>
    [YamlIgnore] public Entity Machine;
    /// <summary>Its place in the machine's control list: how both sides of a connection name it.</summary>
    [YamlIgnore] public int Index;

    /// <summary>Travel limits. A multiturn rotary ignores them.</summary>
    public float Min, Max;
    /// <summary>The value it springs back to (and starts at).</summary>
    public float Rest;
    /// <summary>Return spring (1/s^2 per unit of travel). 0 = it stays where it is left.</summary>
    public float Spring;
    /// <summary>Friction (1/s): gives wheels and levers weight.</summary>
    public float Damping;
    /// <summary>Mass of the control: higher is slower to move and keeps moving longer (flywheels).</summary>
    public float Inertia;
    /// <summary>Values it clicks into when let go near them (selectors, gear levers).</summary>
    public float[] Detents;
    /// <summary>Pull toward a detent (same units as <see cref="Spring"/>); the pull acts within <see cref="DetentBand"/>.</summary>
    public float DetentStrength;
    /// <summary>Half width of a detent's catch, in value units. 0 = a twentieth of the travel.</summary>
    public float DetentBand;
    /// <summary>Button or switch: stays pressed until pressed again.</summary>
    public bool Latching;
    /// <summary>Rotary or slider: quantised to this many steps over Min..Max (0 = continuous).</summary>
    public int Steps;
    /// <summary>Rotary: not clamped, wheels and cranks turn forever.</summary>
    public bool Multiturn;
    /// <summary>How hard a grabbing hand pulls the control to its target (same units as <see cref="Spring"/>).</summary>
    public float GrabStiffness;

    /// <summary>Secondary roll &amp; yaw-twist limits (degrees) and optional extra board pins for a 3-axis <see cref="ControlKind.Joystick"/>.</summary>
    public float RollMin, RollMax, TwistMin, TwistMax;
    public string? RollPin, TwistPin;

    // Runtime state
    [YamlIgnore] public float Value, Velocity;
    /// <summary>Where the operator's hand wants it while grabbed.</summary>
    [YamlIgnore] public float Target;
    [YamlIgnore] public float RollValue, RollVelocity, RollTarget;
    [YamlIgnore] public float TwistValue, TwistVelocity, TwistTarget;
    [YamlIgnore] public bool Grabbed;
    /// <summary>Button or switch is considered pressed (hysteresis applied).</summary>
    [YamlIgnore] public bool Pressed;
    /// <summary>Latching button or switch: its cap is currently down (so one push toggles once).</summary>
    [YamlIgnore] public bool CapDown;
    /// <summary>Last reported step (<see cref="Steps"/> or detent index), so changes raise one event.</summary>
    [YamlIgnore] public int StepIndex;
    [YamlIgnore] public bool Initialized;

    public MachineControlComponent()
    {
        Id = string.Empty;
        Kind = ControlKind.Lever;
        Min = 0f; Max = 1f; Rest = 0f;
        Spring = 0f; Damping = 4f; Inertia = 1f;
        Detents = Array.Empty<float>();
        DetentStrength = 60f; DetentBand = 0f;
        Latching = false; Steps = 0; Multiturn = false;
        GrabStiffness = 400f;
        RollMin = -28f; RollMax = 28f; TwistMin = -28f; TwistMax = 28f;
        RollPin = null; TwistPin = null;
        Pivot = default; Axis = System.Numerics.Vector3.UnitX; Handle = default; Radius = 0.04f; MountDegrees = default;
        Machine = Entity.Null;
        Value = 0f; Velocity = 0f; Target = 0f;
        RollValue = 0f; RollVelocity = 0f; RollTarget = 0f;
        TwistValue = 0f; TwistVelocity = 0f; TwistTarget = 0f;
        Grabbed = false; Pressed = false; CapDown = false; StepIndex = 0; Initialized = false;
    }
}

