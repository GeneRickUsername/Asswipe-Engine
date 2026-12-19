using Asswipe.Shared.Items;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Inventory;

/// <summary>
/// Fills a container with entities when its owner spawns (<c>- type: PopulateContainer</c>, <c>items: [Sword]</c>). The
/// base prototype stays empty and a filled prototype parents off it and adds this: a scabbard that holds a sword. An item
/// that does not fit (a full container) is not inserted; it stays spawned in the world.
/// </summary>
public struct PopulateContainerComponent : IComponent
{
    public List<string> Items;
    [YamlIgnore] public bool Done;

    public PopulateContainerComponent()
    {
        Items = new List<string>();
    }
}

