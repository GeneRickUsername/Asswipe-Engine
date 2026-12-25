using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Machines;

/// <summary>On a chip's mind (<c>- type: VendingChip</c>): sells what a number stands for, if there is enough money.</summary>
[NotReplicated]
public struct VendingChipComponent : IComponent
{
    /// <summary>The pages it shows (their numbers): waiting, a number nothing is sold under (yet), one that something is, and after a sale.</summary>
    public int IdlePage, TypePage, PickPage, SoldPage;
    /// <summary>What is wrong: nothing has that number, it is sold out, or it costs more than the money there is.</summary>
    public int WrongPage, EmptyPage, ShortPage;
    public int MostDigits = 2;

    /// <summary>The number that is typed, 0 for none.</summary>
    [YamlIgnore] public int Typed { get; set; }
    /// <summary>The page that answers the last OK, or 0 while a number is typed.</summary>
    [YamlIgnore] public int Answer { get; set; }

    public VendingChipComponent() { }
}
