using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Machines;

/// <summary>On a chip's mind (<c>- type: PrinterChip</c>): lets someone pick a chip and tells a printer to make it.</summary>
[NotReplicated]
public struct PrinterChipComponent : IComponent
{
    /// <summary>The pages it shows (their numbers): to pick a chip, while one is printed, and when there is too little metal.</summary>
    public int PickPage, BusyPage, ShortPage;
    /// <summary>The number of the picked chip.</summary>
    [YamlIgnore] public int Picked { get; set; }

    public PrinterChipComponent() { }
}
