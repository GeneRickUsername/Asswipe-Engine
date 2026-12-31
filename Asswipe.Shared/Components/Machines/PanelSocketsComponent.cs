using System.Numerics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Machines;

/// <summary>
/// The places on a machine where its wiring panel (<see cref="BoardBayComponent"/>) can go (<c>- type: PanelSockets</c>). Machines
/// get it by themselves, from the empties called <c>PanelSocket</c> in their model (<see cref="Asswipe.Shared.Machines.ModelPanelSockets"/>);
/// one that is written down (Collider Editor) counts instead of the model's of the same name.
/// </summary>
public struct PanelSocketsComponent : IComponent
{
    /// <summary>What build steps know a machine with sockets by, unless it is a part of something else (<see cref="Asswipe.Shared.Systems.Building.BuildStockSystem.IdOf"/>).</summary>
    public const string BuildId = "PanelMachine";

    /// <summary>A panel that comes with the machine is in the first, unless its bay names another.</summary>
    public List<PanelSocket> Sockets = new();

    // A property, not a field: replication sends every public field, and this belongs to whoever decides.
    /// <summary>The panel that came with the machine has been put in its socket.</summary>
    [YamlIgnore] public bool Placed { get; set; }

    public PanelSocketsComponent() { }
}

/// <summary>One place for a panel, in the machine's space (m): the middle of the panel's back, the way it faces, and its top.</summary>
public struct PanelSocket
{
    /// <summary>What comes after "PanelSocket" in the model, such as "left".</summary>
    public string Name = string.Empty;
    public Vector3 Center, Normal = Vector3.UnitZ, Up = Vector3.UnitY;

    public PanelSocket() { }
}
