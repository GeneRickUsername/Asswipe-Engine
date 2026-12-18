using Asswipe.Shared.Items;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Handling times, interaction rules and the item grid: pure rules, no game needed.</summary>
public sealed class ItemRulesTests
{
    [Fact]
    public void HandlingAndBagTimesFollowTheDesign()
    {
        Assert.Equal(0.5f, ItemRules.HandlingSeconds(ItemSize.Small));
        Assert.Equal(1f, ItemRules.HandlingSeconds(ItemSize.Medium));
        Assert.True(ItemRules.HandlingSeconds(ItemSize.Large) >= 2f);
        Assert.True(ItemRules.HandlingSeconds(ItemSize.Huge) >= ItemRules.HandlingSeconds(ItemSize.Large));
        foreach (var s in Enum.GetValues<ItemSize>()) Assert.InRange(ItemRules.BagOpenSeconds(s), 1f, 2f);
        // The only cost of keeping an item in a bag is opening the bag.
        Assert.Equal(ItemRules.HandlingSeconds(ItemSize.Small), ItemRules.RetrieveSeconds(ItemSize.Small, null));
        Assert.Equal(ItemRules.HandlingSeconds(ItemSize.Small) + ItemRules.BagOpenSeconds(ItemSize.Medium), ItemRules.RetrieveSeconds(ItemSize.Small, ItemSize.Medium));
    }

    [Fact]
    public void InteractionNeedsFreeHandsAndArmsLength()
    {
        Assert.True(ItemRules.CanInteract(handsFull: false, distance: 0.6f, armLength: 0.7f));
        Assert.False(ItemRules.CanInteract(handsFull: true, distance: 0.6f, armLength: 0.7f));
        Assert.False(ItemRules.CanInteract(handsFull: false, distance: 1.2f, armLength: 0.7f));
    }

    [Fact]
    public void TheGridPlacesRefusesAndFreesCells()
    {
        var grid = new ItemGrid(4, 2);
        Assert.True(grid.TryPlace(2, 2, out int x, out int y)); // a sword-sized item
        Assert.Equal((0, 0), (x, y));
        Assert.True(grid.TryPlace(1, 1, out x, out y));
        Assert.Equal((2, 0), (x, y));
        Assert.True(grid.TryPlace(2, 1, out x, out y));
        Assert.Equal((2, 1), (x, y));
        Assert.False(grid.TryPlace(3, 1, out _, out _)); // full enough: the insertion fails
        Assert.False(grid.Fits(0, 0, 5, 1));
        Assert.Equal(1, grid.FreeCells());
        grid.Remove(0, 0, 2, 2);
        Assert.True(grid.TryPlace(2, 2, out x, out y));
        Assert.Equal((0, 0), (x, y));
    }
}
