namespace Asswipe.Shared.Components;

/// <summary>The entity prototype an entity was spawned from (the inventory looks its icon up by this).</summary>
public struct SpawnedFromComponent : IComponent
{
    public string Prototype;
}
