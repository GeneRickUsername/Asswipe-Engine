using System.Numerics;
using Asswipe.Shared.Data.Machines;
using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Machines;

/// <summary>
/// Beside a <see cref="MachineIndicatorComponent"/> (<c>- type: PageScreen</c>): a touch screen. Its indicator's net is its in
/// pin: it shows the picture of the chip whose screen pin is wired there (<see cref="ChipDisplayComponent"/>), and knows nothing else.
/// </summary>
[NotReplicated]
public struct PageScreenComponent : IComponent
{
    /// <summary>Nets it puts touches (the number of the touched button) and typed letters on. Empty = it has none. Only a device
    /// that is held types on its screen; a machine has a <see cref="KeyboardComponent"/>.</summary>
    public string Mouse = string.Empty, Keys = string.Empty;
    /// <summary>Its size (m), and how much text fits on it.</summary>
    public Vector2 Size = new(0.3f, 0.2f);
    public int Columns = 20, Rows = 9;

    /// <summary>What a fitted screen's hooks have behind their names. Null while it is loose.</summary>
    [YamlIgnore] public string? Hook { get; set; } = string.Empty;
    [YamlIgnore] public CodeQueue Touched { get; set; } = new();
    [YamlIgnore] public CodeQueue Typed { get; set; } = new();
    /// <summary>What it shows. Nothing while it is dark.</summary>
    [YamlIgnore] public List<ScreenRow> Shown { get; set; } = new();
    [YamlIgnore] public bool Typing { get; set; }
    /// <summary>The row a machine's cursor is on, or -1.</summary>
    [YamlIgnore] public int Pointed { get; set; } = -1;

    public PageScreenComponent() { }

    /// <summary>The hook one of its nets is on, or nothing.</summary>
    public readonly string On(string net) => Hook == null || net.Length == 0 ? string.Empty : net + Hook;

    /// <summary>Touches one of its rows. False if there is nothing to touch.</summary>
    public readonly bool Press(int row)
    {
        if (row < 0 || row >= Shown.Count || Shown[row].Button == 0) return false;
        Touched.Send(Shown[row].Button);
        return true;
    }
}
