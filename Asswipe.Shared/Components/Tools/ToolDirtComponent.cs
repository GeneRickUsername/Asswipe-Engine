using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Tools;

/// <summary>On a tool that has been in a wound: how dirty it is, 0 to 1.</summary>
[NotReplicated]
public struct ToolDirtComponent : IComponent
{
    public float Dirt;
    /// <summary>Whose blood is on it. It only makes the wounds of others dirty.</summary>
    public Entity Of;
}
