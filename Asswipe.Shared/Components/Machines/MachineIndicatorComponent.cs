using System.Numerics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Machines;

public enum IndicatorKind : byte { Lamp, Needle, Screen, Page }

/// <summary>
/// An output a player reads (<c>- type: MachineIndicator</c>): a lamp, a needle gauge or a text screen showing one net of its machine's
/// board. Spawned with the machine (<see cref="MachineComponent.Indicators"/>); never picked by the hand.
/// </summary>
public struct MachineIndicatorComponent : IComponent
{
    public IndicatorKind Kind;
    public string Net;
    /// <summary>Where it sits, machine-local (m); a needle turns about this point.</summary>
    public Vector3 Pivot;
    /// <summary>A needle's middle from its pivot at angle 0, machine-local, and the axis it turns about.</summary>
    public Vector3 Offset, Axis;
    public Vector3 MountDegrees;
    /// <summary>Needle: the levels at the ends of the scale, and the angles (degrees about <see cref="Axis"/>) there.</summary>
    public float MinLevel, MaxLevel, MinAngle, MaxAngle;
    /// <summary>Needle swing (1/s^2 and 1/s).</summary>
    public float Spring, Damping;
    /// <summary>Lamp: on at or above this level, and its colours (linear RGB).</summary>
    public float Threshold;
    public Vector3 OffColor, OnColor;
    /// <summary>Lamp: how brightly it shines while on, as <c>GlowComponent.Strength</c>.</summary>
    public float Glow;

    /// <summary>Screen: what it says at or above <see cref="Threshold"/> and below it; {0} is the level, and {0:0} the level without decimals.</summary>
    public string OnText, OffText;
    /// <summary>Screen: its width, height and depth (m). Its face is +Z.</summary>
    public Vector3 Size;

    [YamlIgnore] public Entity Machine;
    [YamlIgnore] public int Index;
    [YamlIgnore] public float Angle, Velocity;
    /// <summary>Lamp: 0 not yet coloured, 1 off, 2 on.</summary>
    [YamlIgnore] public byte Shown;

    public MachineIndicatorComponent()
    {
        Kind = IndicatorKind.Lamp; Net = string.Empty;
        Pivot = Offset = MountDegrees = default; Axis = Vector3.UnitZ;
        MinLevel = 0f; MaxLevel = 3f; MinAngle = 60f; MaxAngle = -60f;
        Spring = 120f; Damping = 12f; Threshold = 1f;
        Glow = 8f;
        OffColor = new Vector3(0.04f); OnColor = new Vector3(0.1f, 1f, 0.15f);
        OnText = OffText = string.Empty;
        Machine = Entity.Null; Index = 0; Angle = 0f; Velocity = 0f; Shown = 0;
    }
}
