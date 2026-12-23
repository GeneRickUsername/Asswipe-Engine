using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Machines;

/// <summary>
/// On a small device (<c>- type: ChipSocket</c>): a holder for one chip, wired pin by pin. Any chip of its size fits, and
/// what its pins don't match stays dead.
/// </summary>
[NotReplicated]
public struct ChipSocketComponent : IComponent
{
    /// <summary>What the chip in it is called on the device's board.</summary>
    public string Part = "chip";
    public int Width = 4, Height = 3;
    /// <summary>The net on each pin, clockwise from the notch.</summary>
    public List<string> Nets = new();

    public ChipSocketComponent() { }
}
