using Arch.Core.Extensions;
using Asswipe.Engine;
using Asswipe.Shared.Components.Economy;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Data.Economy;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Economy;
using Asswipe.Shared.Systems;
using Asswipe.Shared.Systems.Economy;
using Asswipe.Shared.YAML;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Coins, what things are worth, and one money in another.</summary>
[Collection("World")]
public sealed class MoneyTests
{
    private static readonly Lazy<PrototypeManager> Loaded = new(() =>
    {
        var prototypes = new PrototypeManager(Arch.Core.World.Create(), new ComponentRegistry());
        prototypes.LoadPrototypesFromDirectory(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes"));
        return prototypes;
    });

    private static readonly WorthSystem Worth = Bare(() => new WorthSystem { Proto = Loaded.Value });
    private static MoneyPrototype Old => Loaded.Value.Index<MoneyPrototype>("OldEnglish");

    /// <summary>A system without the rest of the game to inject.</summary>
    private static T Bare<T>(Func<T> make) where T : EntitySystem
    {
        InjectionContext.SuppressAutoInject = true;
        try { return make(); }
        finally { InjectionContext.SuppressAutoInject = false; }
    }

    [Theory]
    [InlineData("Farthing", 1)]
    [InlineData("Halfpenny", 2)]
    [InlineData("Penny", 4)]
    [InlineData("Threepence", 12)]
    [InlineData("Groat", 16)]
    [InlineData("Sixpence", 24)]
    [InlineData("Shilling", 48)]
    [InlineData("Florin", 96)]
    [InlineData("HalfCrown", 120)]
    [InlineData("Crown", 240)]
    [InlineData("HalfSovereign", 480)]
    [InlineData("Sovereign", 960)]
    public void ACoinIsWorthItsFarthings(string coin, int farthings) =>
        Assert.Equal(farthings, MoneyMath.Units(Old, Assert.Single(Old.Coins, c => c.Coin == coin + "Coin").Worth));

    [Fact]
    public void EveryMoneyKnowsItsCoinsAndTheyKnowIt()
    {
        var listed = new HashSet<string>();
        foreach (var money in Loaded.Value.EnumeratePrototypes<MoneyPrototype>())
        {
            Assert.True(money is { Rate: > 0f, Least: > 0f }, money.ID);
            foreach (var kind in money.Coins)
            {
                var coin = Loaded.Value.SpawnFromPrototype(kind.Coin);
                Assert.True(CoinStackSystem.IsCoin(coin, money.ID), kind.Coin);
                Assert.Equal(kind.Worth, coin.Get<WorthComponent>().Amount);
                Assert.Equal(kind.Worth, MoneyMath.Payable(money, kind.Worth), 0.0001f); // a whole number of the smallest amount
                Assert.True(listed.Add(kind.Coin), kind.Coin);
            }
            Assert.Equal(money.Coins.Count, money.Coins.Select(c => c.Worth).Distinct().Count());
        }
        Assert.Equal(12, Old.Coins.Count);
        Assert.Equal(listed.Order(), Loaded.Value.EntityPrototypeIds.Where(id => Loaded.Value.TryGetEntityPrototype(id)!.Components.ContainsKey("Coin")).Order());
    }

    [Fact]
    public void EveryThingHasAWorth()
    {
        var kinds = new[] { "Item", "BuildMaterial", "ArmorPiece", "Machine" };
        foreach (string id in Loaded.Value.EntityPrototypeIds)
        {
            Assert.True(Worth.In(id, "OldEnglish") > 0f, id);
            var made = Loaded.Value.TryGetEntityPrototype(id)!;
            if (!kinds.Any(made.Components.ContainsKey)) continue;
            Assert.True(made.Components.ContainsKey("Worth"), $"{id} needs a Worth");
            Assert.NotNull(Worth.Money(made.Components["Worth"]["money"].ToString()));
        }
        Assert.Equal(0.01f, Worth.Of(Loaded.Value.SpawnFromPrototype("Light")).Amount); // nobody priced it
    }

    [Fact]
    public void WorthIsConvertedAndCountsTheWholeStack()
    {
        Assert.Equal(4f, Worth.Convert(2f, "Dollar", "OldEnglish"), 0.0001f);
        Assert.Equal(2f, Worth.Convert(4f, "OldEnglish", "Dollar"), 0.0001f);
        var rods = Loaded.Value.SpawnFromPrototype("MetalRod");
        Assert.Equal(20f, Worth.In(rods, "Dollar"), 0.0001f);
        Assert.Equal(40f, Worth.In("MetalRod", "OldEnglish"), 0.0001f);
        var shillings = Loaded.Value.SpawnFromPrototype("ShillingCoin");
        shillings.Get<CoinComponent>().Count = 20;
        Assert.Equal("$4.80", Worth.Write(Worth.In(shillings, "Dollar"), "Dollar"));
    }

    [Fact]
    public void AVendingMachineChargesWhatAThingIsWorth()
    {
        var vending = Loaded.Value.SpawnFromPrototype("VendingMachine").Get<VendingComponent>();
        var system = Bare(() => new VendingSystem { Proto = Loaded.Value });
        typeof(VendingSystem).GetField("_worth", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(system, Worth);
        Assert.Equal(["8s 4d", "£1 10d"], vending.Slots!.Select(s => Worth.Write(system.PriceOf(in vending, s), vending.Money)));
        Assert.Equal(0.3f, system.PriceOf(in vending, new VendingSlot { Item = "VendedKnife", Price = 0.3f }), 0.0001f);
    }

    [Theory]
    [InlineData(0f, "0d")]
    [InlineData(0.01f, "¼d")]
    [InlineData(0.03f, "¾d")]
    [InlineData(0.06f, "1½d")]
    [InlineData(0.48f, "1s")]
    [InlineData(9.6f, "£1")]
    [InlineData(19.19f, "£1 19s 11¾d")]
    [InlineData(-0.5f, "-1s ½d")]
    public void AnAmountIsWrittenInPoundsShillingsAndPence(float amount, string text) => Assert.Equal(text, MoneyMath.Write(Old, amount));

    [Fact]
    public void ChangeIsExactWhenTheCoinsAllowIt()
    {
        // Taking the largest coin first fails here: 2s and 2s make 4s, but 2s 6d leaves 1s 6d that isn't there.
        Assert.Equal([0, 2], MoneyMath.Change([(120, 1), (96, 2)], 192));
        Assert.Equal([1, 0, 2], MoneyMath.Change([(48, 3), (24, 0), (16, 2)], 80));
        Assert.Equal([1, 1], MoneyMath.Change([(48, 1), (4, 1)], 60)); // as near as they go
        Assert.Equal([0], MoneyMath.Change([(48, 5)], 47));
        Assert.Equal([5], MoneyMath.Change([(48, 5)], 100_000));
        Assert.Equal([0], MoneyMath.Change([(48, 5)], 0));
        Assert.Empty(MoneyMath.Change([], 10));
    }
}
