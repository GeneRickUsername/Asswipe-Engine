namespace Asswipe.Client.Components;

/// <summary>The visible cloth on a body. It has no skeleton of its own, and is posed with the bones of its wearer.</summary>
[Asswipe.Shared.Network.NotReplicated]
public struct WornClothComponent : IComponent
{
    /// <summary>The wearer's skin entity whose animation cadence and smoothed palette this cloth shares.</summary>
    public Entity Skin;
    /// <summary>It goes over the hair.</summary>
    public bool OverHair;
}
