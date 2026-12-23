using System.Numerics;
using Asswipe.Shared.Data.Machines;
using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Machines;

/// <summary>
/// Beside a <see cref="MachineIndicatorComponent"/> (<c>- type: PageScreen</c>): a touch screen that shows whichever page is
/// asked for on its indicator's net, and knows nothing else.
/// </summary>
[NotReplicated]
public struct PageScreenComponent : IComponent
{
    /// <summary>Nets with the numbers a page can fill in, and the ones it puts touches and typed letters on. Empty = it has none.</summary>
    public List<string> Values = new();
    public string Touch = string.Empty, Keys = string.Empty;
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
