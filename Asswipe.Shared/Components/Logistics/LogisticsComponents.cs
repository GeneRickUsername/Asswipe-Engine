using Asswipe.Shared.Data.Logistics;
using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Logistics;

/// <summary>High-throughput Factorio-style transport lane (<c>- type: BeltLane</c>).</summary>
[NotReplicated]
public struct BeltLaneComponent : IComponent
{
    public float Length = 4.0f;
    public float SpeedMps = 3.0f;
    public float ItemSpacing = 0.25f;
    /// <summary>Optional downstream lane entity to feed directly when items reach the front exit.</summary>
    [YamlIgnore] public Entity NextLane;
    [YamlIgnore] public BeltLane? Lane;

    public BeltLaneComponent() { }
}

public enum LoaderDirection : byte { IntoMachine, OutOfMachine }

/// <summary>
/// Full-throughput belt loader (<c>- type: BeltLoader</c>): directly loads/unloads items between a
/// <see cref="BeltLaneComponent"/> and a <see cref="FabricatorComponent"/> at full belt speed (no inserter delay).
/// </summary>
[NotReplicated]
public struct BeltLoaderComponent : IComponent
{
    public LoaderDirection Direction = LoaderDirection.IntoMachine;
    public string? FilterItem;
    [YamlIgnore] public Entity LaneEntity;
    [YamlIgnore] public Entity TargetMachine;

    public BeltLoaderComponent() { }
}

/// <summary>
/// Recipe-driven factory fabricator (<c>- type: Fabricator</c>): transforms input items into output items,
/// powered by PowerNet (or mechanical shaft torque) and controllable via PCB board hooks.
/// </summary>
[NotReplicated]
public struct FabricatorComponent : IComponent
{
    public Dictionary<string, int> Inputs = new();
    public Dictionary<string, int> Outputs = new();
    public float CraftSeconds = 2.0f;
    public int BufferCapacity = 32;
    public bool RequirePower = true;
    public string PowerNet = "power";

    [YamlIgnore] public Dictionary<string, int>? InputBuffer;
    [YamlIgnore] public Dictionary<string, int>? OutputBuffer;
    [YamlIgnore] public float Progress;
    [YamlIgnore] public bool Running;

    public FabricatorComponent() { }
}
