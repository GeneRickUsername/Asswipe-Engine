namespace Asswipe.Shared.Components.Items;

/// <summary>On an item: how well it is made, from -2 (shoddy) to 2 (masterwork) (<c>- type: ItemQuality</c>). Without it: normal.</summary>
public struct ItemQualityComponent : IComponent
{
    public int Quality;
}
