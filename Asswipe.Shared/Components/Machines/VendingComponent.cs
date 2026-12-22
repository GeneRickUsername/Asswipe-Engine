using System.Numerics;
using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Machines;

/// <summary>One thing a vending machine sells: what its board's actuator drops, and how many are left.</summary>
public sealed class VendingSlot
{
    public string Actuator = string.Empty;
    /// <summary>Entity prototype of the item.</summary>
    public string Item = string.Empty;
    public int Stock;
}

/// <summary>A vending machine (<c>- type: Vending</c>). Its board decides when to sell; this only hands out the item.</summary>
[NotReplicated]
public struct VendingComponent : IComponent
{
    /// <summary>Where items land, machine-local (m).</summary>
    public Vector3 Tray;
    public List<VendingSlot>? Slots;
    /// <summary>Items sold so far, to set them side by side.</summary>
    [YamlDotNet.Serialization.YamlIgnore] public int Sold { get; set; }
}
