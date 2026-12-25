using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Economy;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Building;
using Asswipe.Shared.Systems.Building;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Economy;

/// <summary>Stacks of coins: putting them together, taking some off, and letting them go.</summary>
public sealed class CoinStackSystem : EntitySystem
{
    [Dependency] private BuildStockSystem _stock = default!;
    [Dependency] private WorthSystem _worth = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    private static readonly QueryDescription Stacks = new QueryDescription().WithAll<CoinComponent, WorthComponent, TransformComponent>().WithNone<ParentComponent>();

    public static bool IsCoin(Entity item) => SkeletonHierarchy.IsAlive(item) && item.Has<CoinComponent>() && item.Has<WorthComponent>();

    public static bool IsCoin(Entity item, string? money) => IsCoin(item) && item.Get<WorthComponent>().Money == money;

    /// <summary>Coins are the same when they are the same money and worth as much.</summary>
    public static bool Same(Entity a, Entity b) => IsCoin(a) && IsCoin(b) && a.Get<WorthComponent>().Equals(b.Get<WorthComponent>());

    /// <summary>Puts one stack on another of the same coin. Returns how many went over.</summary>
    public int Merge(Entity actor, Entity from, Entity into)
    {
        if (from == into || !Same(from, into)) return 0;
        var (a, b) = (from.Get<CoinComponent>(), into.Get<CoinComponent>());
        int more = Math.Min(a.Count, b.Stack - b.Count);
        if (more <= 0) return 0;
        Change(into, more);
        if (more < a.Count) Change(from, -more);
        else _stock.Take(actor, from, 1); // the whole item, out of whoever's hand it is in
        return more;
    }

    /// <summary>Takes some coins off a stack as a stack of their own.</summary>
    public Entity Split(Entity stack, int count)
    {
        if (!IsCoin(stack) || count <= 0 || count >= stack.Get<CoinComponent>().Count) return Entity.Null;
        var worth = stack.Get<WorthComponent>();
        if (_worth.Money(worth.Money)?.Coins.FirstOrDefault(c => c.Worth == worth.Amount) is not { } kind) return Entity.Null;
        var made = Make(kind.Coin, count);
        if (made != Entity.Null) Change(stack, -count);
        return made;
    }

    public Entity Make(string prototype, int count)
    {
        var made = Proto.SpawnFromPrototype(prototype);
        if (!IsCoin(made)) { LogWarning($"'{prototype}' is not a coin."); return Entity.Null; }
        made.Get<CoinComponent>().Count = count;
        return made;
    }

    /// <summary>Lets coins fall, onto a stack of the same if one lies near.</summary>
    public void Drop(Entity coins, Vector3D<double> at)
    {
        var near = new List<Entity>();
        float reach = _worth.Rules.StackReach;
        Core.World.Query(in Stacks, (Entity e, ref TransformComponent t) =>
        {
            if (e != coins && (t.Position - at).Length <= reach && Same(e, coins)) near.Add(e);
        });
        foreach (var stack in near)
        {
            if (!SkeletonHierarchy.IsAlive(coins)) return;
            if (_stock.Loose(stack)) Merge(Entity.Null, coins, stack);
        }
        if (!SkeletonHierarchy.IsAlive(coins)) return;
        ref var transform = ref coins.Get<TransformComponent>();
        (transform.Position, transform.Rotation) = (at, Quaternion.Identity);
        transform.WorldMatrix = transform.LocalMatrix;
        var ev = new BuildMadeEvent(coins, Grid: false);
        RaiseLocalEvent(ref ev);
    }

    private void Change(Entity stack, int by)
    {
        var coins = stack.Get<CoinComponent>();
        coins.Count += by;
        stack.Set(coins);
        DirtyReliable<CoinComponent>(stack);
    }
}
