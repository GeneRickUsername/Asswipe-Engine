using Asswipe.Shared.Data.Tools;
using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Tools;

/// <summary>On an item: what it is good for, 1 to 5 (<c>- type: Tool</c>). ToolSystem says what it comes to with everything on it.</summary>
[NotReplicated]
public struct ToolComponent : IComponent
{
    public Dictionary<ToolRating, int> Ratings = new();

    public ToolComponent() { }
}
