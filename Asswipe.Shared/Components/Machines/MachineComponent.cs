using System.Numerics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Machines;

/// <summary>
/// A machine a character can operate (<c>- type: Machine</c>): a console, a vending machine, a winch. Alt-click starts
/// operating it (see <see cref="Asswipe.Shared.Machines.MachineInteraction"/>); its controls are child entities with
/// <see cref="MachineControlComponent"/>. See machine-interaction/DESIGN.md sections 4 and 7.
/// </summary>
public struct MachineComponent : IComponent
{
    /// <summary>How near (m) the operator must stay to the machine to keep operating it.</summary>
    public float InteractRange;
    /// <summary>The box nothing walks or falls through: its full size and its middle, machine-local (m). No size, no box.</summary>
    public Vector3 SolidSize, SolidCenter;
    /// <summary>Where Alt-click aims, machine-local (the middle of the control panel), and how near (m) the cursor's line must pass.</summary>
    public Vector3 PickCenter;
    public float PickRadius;
    /// <summary>Operating camera: the way the panel faces (machine-local, towards the player) and half its width and height (m).
    /// The panel is centred on <see cref="PickCenter"/>.</summary>
    public Vector3 PanelNormal;
    public Vector2 PanelHalfSize;
    /// <summary>Operating camera: vertical field of view (degrees) and the air left around the panel (1.15 = 15 percent).</summary>
    public float ViewFov, FrameMargin;
    /// <summary>Entity prototypes of its controls (each has a <see cref="MachineControlComponent"/>), spawned with it.</summary>
    public List<string> Controls;
    /// <summary>Entity prototypes of its lamps and gauges (each has a <see cref="MachineIndicatorComponent"/>).</summary>
    public List<string> Indicators;
    // Properties, not fields: replication sends every public field, and these belong to each side.
    [YamlIgnore] public bool ControlsSpawned { get; set; }
    /// <summary>One operator at a time.</summary>
    public bool Exclusive;

    /// <summary>The character operating it, or <see cref="Entity.Null"/>.</summary>
    [YamlIgnore]
    public Entity Operator
    {
        readonly get => _operated ? _operator : Entity.Null;
        set { _operator = value; _operated = value != Entity.Null; }
    }
    // A replicated copy is built without the constructor: a default Entity is a real one, so "none" is a flag.
    private Entity _operator;
    private bool _operated;

    public MachineComponent()
    {
        InteractRange = 1.8f;
        PickCenter = new Vector3(0f, 1.2f, 0f);
        PickRadius = 0.6f;
        PanelNormal = Vector3.UnitZ;
        PanelHalfSize = new Vector2(0.45f, 0.4f);
        ViewFov = 48f;
        FrameMargin = 1.15f;
        Controls = new List<string>();
        Indicators = new List<string>();
        ControlsSpawned = false;
        Exclusive = true;
        Operator = Entity.Null;
    }
}


