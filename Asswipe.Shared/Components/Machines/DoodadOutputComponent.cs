using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Machines;

/// <summary>One point of a level map: the control's position (0 = its Min or released, 1 = its Max or pressed) and the level there.</summary>
public sealed class LevelPoint
{
    public float At;
    public float Level;
}

/// <summary>
/// On a control (<c>- type: DoodadOutput</c>): turns its position into a level on one net of its machine's
/// <see cref="BoardComponent"/>. Points are listed by rising <see cref="LevelPoint.At"/> and joined by straight lines.
/// </summary>
[NotReplicated]
public struct DoodadOutputComponent : IComponent
{
    public string Pin;
    public List<LevelPoint>? Map;
}
