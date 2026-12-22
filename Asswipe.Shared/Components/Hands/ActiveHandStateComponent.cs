namespace Asswipe.Shared.Components.Hands;

/// <summary>The hand a player's body has active, by hand index, as its client reported it to the server.</summary>
public struct ActiveHandStateComponent : IComponent
{
    public int Index;
}
