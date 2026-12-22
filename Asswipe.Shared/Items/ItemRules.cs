namespace Asswipe.Shared.Items;

/// <summary>Handling times and interaction rules from the Items and inventory design.</summary>
public static class ItemRules
{
    /// <summary>Drawing or stowing by pickpocketing takes this many times as long.</summary>
    public const float PickpocketTimeScale = 2f;

    /// <summary>Seconds to draw or stow an item: 0.5 small (pistol, knife), 1 medium, 2 large, more for bigger.</summary>
    public static float HandlingSeconds(ItemSize size) => size switch
    {
        ItemSize.Small => 0.5f,
        ItemSize.Medium => 1f,
        ItemSize.Large => 2f,
        _ => 3f,
    };

    /// <summary>Seconds to open a bag: 1 to 2, by the bag's size.</summary>
    public static float BagOpenSeconds(ItemSize bagSize) => bagSize switch
    {
        ItemSize.Small => 1f,
        ItemSize.Medium => 1.5f,
        _ => 2f,
    };

    /// <summary>Time to get an item: its own handling time, plus opening the bag when it is inside one (the only cost of
    /// keeping it there).</summary>
    public static float RetrieveSeconds(ItemSize item, ItemSize? inBag) =>
        HandlingSeconds(item) + (inBag is ItemSize bag ? BagOpenSeconds(bag) : 0f);

    /// <summary>Alt interaction needs free hands and, for something in the world, an arm's length.</summary>
    public static bool CanInteract(bool handsFull, float distance, float armLength) => !handsFull && distance <= armLength;

    /// <summary>A weapon in hand has to be stowed before a bag can be opened: the time that costs.</summary>
    public static float StowFirstSeconds(ItemSize held) => HandlingSeconds(held);
}


