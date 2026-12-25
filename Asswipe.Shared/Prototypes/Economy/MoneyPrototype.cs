using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Economy;

/// <summary>One coin or note of a money: the entity it is, and what one is worth in that money.</summary>
public sealed class MoneyCoin
{
    /// <summary>Entity prototype.</summary>
    public string Coin = string.Empty;
    public float Worth;
}

/// <summary>A unit an amount is written in: "{0}s" for shillings.</summary>
public sealed class MoneyMark
{
    public string Text = "{0}";
    public float Worth = 1f;
}

/// <summary>A currency (<c>- type: money</c>).</summary>
public sealed class MoneyPrototype : IPrototype
{
    [YamlMember(Alias = "id")] public string ID { get; set; } = string.Empty;

    public string Name = string.Empty;
    /// <summary>What 1 of it is worth next to 1 of the others. Only WorthSystem.Rate reads this, so that a market can move it later.</summary>
    public float Rate = 1f;
    /// <summary>The smallest amount there is. Every coin and price is a whole number of these.</summary>
    public float Least = 0.01f;
    /// <summary>Written in front of an amount that has no <see cref="Marks"/>.</summary>
    public string Symbol = string.Empty;
    /// <summary>The units an amount is written in, largest first. Quarters of the last one are written as fractions.</summary>
    public List<MoneyMark> Marks = new();
    public List<MoneyCoin> Coins = new();
}
