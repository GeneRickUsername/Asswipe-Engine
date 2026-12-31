using Silk.NET.Maths;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Building;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Building;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Prototypes.Building;

namespace Asswipe.Shared.Systems.Building;

/// <summary>Stacks of material: what is taken from them, and what building leaves.</summary>
public sealed class BuildStockSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;

    private static readonly QueryDescription Stacks = new QueryDescription().WithAll<BuildMaterialComponent, TransformComponent>().WithNone<ParentComponent>();

    private BuildRulesPrototype? _rules;
    private BuildRulesPrototype Rules => _rules ??= Proto.TryIndex<BuildRulesPrototype>(BuildRulesPrototype.DefaultId) ?? new BuildRulesPrototype();

    /// <summary>What steps know an item by: its material, or the step it is at.</summary>
    public static string IdOf(Entity item) =>
        !SkeletonHierarchy.IsAlive(item) ? string.Empty
        : item.Has<BuildMaterialComponent>() ? item.Get<BuildMaterialComponent>().Material
        : item.Has<BuildPartComponent>() ? item.Get<BuildPartComponent>().Id
        : PanelSockets.Of(item).Count > 0 ? PanelSocketsComponent.BuildId : string.Empty;

    /// <summary>Whether something lies around, rather than being held, worn or put away.</summary>
    public bool Loose(Entity item)
    {
        if (!SkeletonHierarchy.IsAlive(item) || !item.Has<TransformComponent>() ||
            item.Has<ItemPlacementComponent>() && item.Get<ItemPlacementComponent>().Kind != PlacementKind.Floor) return false;
        var ev = new BuildReachForEvent(item);
        RaiseLocalEvent(ref ev);
        return !ev.Cancelled;
    }

    public static bool Holds(Entity stack, IReadOnlyDictionary<string, int> uses) =>
        SkeletonHierarchy.IsAlive(stack) && stack.Has<BuildMaterialComponent>() && stack.Get<BuildMaterialComponent>() is var held &&
        uses.TryGetValue(held.Material, out int count) && held.Count >= count;

    /// <summary>Takes from a stack, or all of something that is no stack. The last one takes the item with it.</summary>
    public void Take(Entity actor, Entity item, int count)
    {
        if (!SkeletonHierarchy.IsAlive(item)) return;
        if (item.Has<BuildMaterialComponent>() && item.Get<BuildMaterialComponent>().Count > count)
        {
            Change(item, -count);
            return;
        }
        var ev = new BuildUsedUpEvent(actor, item);
        RaiseLocalEvent(ref ev);
        if (SkeletonHierarchy.IsAlive(item)) DespawnEntity(item);
    }

    /// <summary>Leaves material: on the stack in hand or one lying near if there is room, else as new stacks.</summary>
    public void Give(Entity actor, string material, int count, Vector3D<double> at)
    {
        if (Proto.TryIndex<BuildMaterialPrototype>(material) is not { } kind) { LogWarning($"No build material '{material}'."); return; }
        var near = new List<Entity>();
        float reach = Rules.StackReach;
        Core.World.Query(in Stacks, (Entity e, ref BuildMaterialComponent stack, ref TransformComponent t) =>
        {
            if (stack.Material == material && stack.Count < kind.Stack && (t.Position - at).Length <= reach) near.Add(e);
        });
        foreach (var stack in near)
        {
            if (!Loose(stack)) continue;
            int more = Math.Min(count, kind.Stack - stack.Get<BuildMaterialComponent>().Count);
            if (more <= 0) continue;
            Change(stack, more);
            count -= more;
        }
        while (count > 0)
        {
            int more = Math.Min(count, Math.Max(1, kind.Stack));
            var stack = Make(kind.Item, at, item =>
            {
                if (item.Has<BuildMaterialComponent>()) item.Get<BuildMaterialComponent>().Count = more;
            });
            if (stack == Entity.Null) return;
            count -= more;
        }
    }

    /// <summary>What ruined material leaves: as much scrap as it weighs, if there is a scrap of what it is made of.</summary>
    public void Scrap(Entity actor, string material, int count, Vector3D<double> at)
    {
        if (Proto.TryIndex<BuildMaterialPrototype>(material) is { ScrapsTo.Length: > 0 } kind && Proto.TryIndex<BuildMaterialPrototype>(kind.ScrapsTo) is { } scrap)
            Give(actor, scrap.ID, (int)MathF.Round(kind.Kg * count / MathF.Max(scrap.Kg, 0.01f)), at);
    }

    /// <summary>Puts one stack on another of the same thing. Returns whether any of it fit.</summary>
    public bool Merge(Entity actor, Entity from, Entity into)
    {
        if (from == into || !SkeletonHierarchy.IsAlive(from) || !SkeletonHierarchy.IsAlive(into) || !from.Has<BuildMaterialComponent>() || !into.Has<BuildMaterialComponent>()) return false;
        var (a, b) = (from.Get<BuildMaterialComponent>(), into.Get<BuildMaterialComponent>());
        if (a.Material != b.Material || Proto.TryIndex<BuildMaterialPrototype>(a.Material) is not { } kind) return false;
        int more = Math.Min(a.Count, kind.Stack - b.Count);
        if (more <= 0) return false;
        Change(into, more);
        Take(actor, from, more);
        return true;
    }

    public Entity Make(string prototype, Vector3D<double> at, Action<Entity>? with = null)
    {
        var item = Proto.SpawnFromPrototype(prototype);
        if (!SkeletonHierarchy.IsAlive(item)) return Entity.Null;
        if (!item.Has<TransformComponent>()) AddComponent(item, new TransformComponent { Rotation = Quaternion.Identity, Scale = Vector3.One });
        ref var t = ref item.Get<TransformComponent>();
        t.Position = at;
        t.WorldMatrix = t.LocalMatrix;
        with?.Invoke(item);
        var ev = new BuildMadeEvent(item, Grid: false);
        RaiseLocalEvent(ref ev);
        return item;
    }

    private void Change(Entity stack, int by)
    {
        var held = stack.Get<BuildMaterialComponent>();
        held.Count += by;
        stack.Set(held);
        DirtyReliable<BuildMaterialComponent>(stack);
    }
}
