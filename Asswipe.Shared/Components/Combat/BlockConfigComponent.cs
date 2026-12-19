namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// The heights a defender sorts blows into when picking a block (authored in the entity prototype,
/// <c>- type: BlockConfig</c>). The values written here are the fallbacks when a prototype leaves a field out; BlockSystem
/// reads everything from the component.
/// </summary>
public struct BlockConfigComponent : IComponent
{
    /// <summary>Height (m, above the feet) under which a blow is met with the leg (the shin out across it) rather than the forearm.</summary>
    public float LegBlockHeight = 0.9f;
    /// <summary>Height (m above the feet) from which a blow is high (head) for picking a block.</summary>
    public float HighBlockHeight = 1.4f;

    public BlockConfigComponent() { }
}
