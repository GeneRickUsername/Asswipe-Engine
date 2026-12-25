using Asswipe.Shared.Data.Blocks;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Which places blocks shut in.</summary>
public sealed class ShelterTests
{
    private static readonly BlockCell Inside = new(2, 2, 2);

    private static bool Shut(BlockGrid grid, BlockCell cell) => new Shelter(grid, Blocks.Catalog()).Shut(cell);

    [Fact]
    public void ABoxIsShutAndWhatIsAroundItIsNot()
    {
        var grid = Blocks.Grid(Blocks.Box(3, 3, 3));
        Assert.True(Shut(grid, Inside));
        Assert.False(Shut(grid, new BlockCell(6, 2, 2)));
        Assert.False(Shut(grid, new BlockCell(-100, 2, 2)));
        // Asked again, and about another place in it, it says the same.
        var shelter = new Shelter(grid, Blocks.Catalog());
        Assert.True(shelter.Shut(Inside) && shelter.Shut(Inside) && shelter.Shut(new BlockCell(1, 1, 1)));
    }

    [Fact]
    public void AHoleOpensAllOfIt()
    {
        var grid = Blocks.Grid(Blocks.Box(3, 3, 3));
        grid[new BlockCell(2, 4, 2)] = Block.Empty;
        Assert.False(Shut(grid, Inside));
        Assert.False(Shut(grid, new BlockCell(1, 1, 1)));
    }

    [Fact]
    public void ADoorShutsOnlyWhileItIsShut()
    {
        bool Shuts(bool open)
        {
            var grid = Blocks.Grid(Blocks.Box(3, 3, 3));
            grid[new BlockCell(0, 1, 2)] = new Block(grid.TypeOf("Door"), BlockSide.West, open);
            return Shut(grid, Inside);
        }
        Assert.True(Shuts(open: false));
        Assert.False(Shuts(open: true));
    }

    [Fact]
    public void TheOpenFrameOfABuggyShutsNothingIn() => Assert.False(Shut(CarTests.Buggy(), new BlockCell(0, 0, 1)));
}
