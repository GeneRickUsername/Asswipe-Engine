using System.Numerics;
using Asswipe.Shared.Network;
using Asswipe.Shared.Prototypes.Economy;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Components.Machines;

/// <summary>One thing a vending machine sells, by its number or what its board's actuator drops, and how many are left.</summary>
public sealed class VendingSlot
{
    /// <summary>The number people type for it, 0 for none.</summary>
    public int Code;
    /// <summary>What it costs, in the machine's money. 0: what the item is worth.</summary>
    public float Price;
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
    /// <summary>The money its prices are in.</summary>
    public ProtoId<MoneyPrototype> Money;
    /// <summary>The <see cref="MachineHooksComponent"/> nets for a chip: the number it asks about, that item's price and how many are left, and the number to sell.</summary>
    public string Pick = "pick", Price = "price", Left = "left", Vend = "vend";
    /// <summary>The number it was told to sell last: it has to go away before it counts again.</summary>
    [YamlDotNet.Serialization.YamlIgnore] public int Asked { get; set; }
    /// <summary>Items sold so far, to set them side by side.</summary>
    [YamlDotNet.Serialization.YamlIgnore] public int Sold { get; set; }

    public VendingComponent() { }
}
