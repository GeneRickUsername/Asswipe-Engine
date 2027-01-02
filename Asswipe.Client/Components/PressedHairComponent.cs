namespace Asswipe.Client.Components;

/// <summary>The hair of someone who wears something over it.</summary>
[Asswipe.Shared.Network.NotReplicated]
public struct PressedHairComponent : IComponent
{
    /// <summary>The mesh of their hair as it is without that, and the one that is shown instead.</summary>
    public uint Loose, Pressed;
    /// <summary>Which hair it is and what is over it.</summary>
    public int Made;
}
