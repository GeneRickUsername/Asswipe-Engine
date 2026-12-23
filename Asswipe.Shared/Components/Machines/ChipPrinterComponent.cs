using System.Numerics;
using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Machines;

/// <summary>On a machine (<c>- type: ChipPrinter</c>): makes the chip whose number its board puts on a net, out of metal.</summary>
[NotReplicated]
public struct ChipPrinterComponent : IComponent
{
    /// <summary>The <see cref="MachineHooksComponent"/> nets: which chip to print, how much metal is in it, and how far (percent) it is.</summary>
    public string Print = "print", Stock = "metal", Progress = "progress";
    /// <summary>The build material it is fed, how much it holds, and how much is in it.</summary>
    public string Material = "MetalScrap";
    public int Most = 100, Metal;
    /// <summary>Where a chip comes out, in the machine's space (m).</summary>
    public Vector3 Tray;

    /// <summary>The number of the chip being printed, 0 for none, and the seconds spent on it.</summary>
    [YamlIgnore] public int Printing { get; set; }
    [YamlIgnore] public float Spent { get; set; }
    /// <summary>What was asked for last: a number has to go away before it counts again.</summary>
    [YamlIgnore] public int Asked { get; set; }

    public ChipPrinterComponent() { }
}

/// <summary>On a button control (<c>- type: Hopper</c>): pressing it feeds what is in the operator's hands to the <see cref="ChipPrinterComponent"/>.</summary>
[NotReplicated]
public struct HopperComponent : IComponent { }
