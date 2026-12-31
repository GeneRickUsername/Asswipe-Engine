using Arch.Core.Extensions;
using Asswipe.Shared.Components.Building;
using Asswipe.Shared.Components.Economy;
using Asswipe.Shared.Data.Economy;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Economy;

namespace Asswipe.Shared.Systems.Economy;

/// <summary>What anything is worth, in any money.</summary>
public sealed class WorthSystem : EntitySystem
{
    /// <summary>What a prototype is worth never changes while the game runs.</summary>
    private readonly Dictionary<string, WorthComponent> _prototypes = new();

    public EconomyPrototype Rules => Proto.TryIndex<EconomyPrototype>(EconomyPrototype.DefaultId) ?? new EconomyPrototype();

    public MoneyPrototype? Money(string? id) => id == null ? null : Proto.TryIndex<MoneyPrototype>(id);

    /// <summary>What 1 of a money is worth next to the others. Fixed for now: the one place a market has to change.</summary>
    public float Rate(string? money) => Money(money)?.Rate ?? 0f;

    public float Convert(float amount, string? from, string? to) =>
        from == to ? amount : Rate(to) is var rate && rate > 0f ? amount * Rate(from) / rate : 0f;

    public float Convert(WorthComponent worth, string? to) => Convert(worth.Amount, worth.Money, to);

    /// <summary>What a thing is worth in its own money, all of the stack.</summary>
    public WorthComponent Of(Entity thing)
    {
        if (!thing.IsAlive()) return default;
        var worth = thing.Has<WorthComponent>() ? thing.Get<WorthComponent>() : Rules.Unpriced;
        worth.Amount *= CountOf(thing);
        return worth;
    }

    /// <summary>What a thing is worth in a money, all of the stack.</summary>
    public float In(Entity thing, string? money) => Convert(Of(thing), money);

    /// <summary>What something newly made of a prototype is worth in a money.</summary>
    public float In(string prototype, string? money)
    {
        if (!_prototypes.TryGetValue(prototype, out var worth)) _prototypes[prototype] = worth = OfPrototype(prototype);
        return Convert(worth, money);
    }

    /// <summary>An amount as people write it in that money.</summary>
    public string Write(float amount, string? money) => Money(money) is { } of ? MoneyMath.Write(of, amount) : "?";

    private static int CountOf(Entity thing) =>
        thing.Has<CoinComponent>() ? thing.Get<CoinComponent>().Count : thing.Has<BuildMaterialComponent>() ? thing.Get<BuildMaterialComponent>().Count : 1;

    private WorthComponent OfPrototype(string id)
    {
        if (Proto.TryGetEntityPrototype(id) is not { } made) return default;
        T? Part<T>(string name) where T : struct =>
            made.Components.TryGetValue(name, out var fields) && Proto.TryCreateComponent(name, fields, id, out var part) ? (T)part! : null;
        var worth = Part<WorthComponent>("Worth") ?? Rules.Unpriced;
        worth.Amount *= Part<CoinComponent>("Coin")?.Count ?? Part<BuildMaterialComponent>("BuildMaterial")?.Count ?? 1;
        return worth;
    }
}
