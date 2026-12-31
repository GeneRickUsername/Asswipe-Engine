using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Maths;

namespace Asswipe.Shared.Items;

/// <summary>Questions about <see cref="ItemPlacementComponent"/>s, and what a character may do with an item. No skeletons needed.</summary>
public static class ItemPlacements
{
    private const int MaxDepth = 8;
    /// <summary>Extra reach (m) the server allows: both sides move while a message travels.</summary>
    public const double ReachSlack = 1.5;
    private static readonly QueryDescription Items = new QueryDescription().WithAll<ItemPlacementComponent>();

    // ------------------------------------------------------------------ hands

    private static HandRigComponent Rig(Entity body) => body.Has<HandRigComponent>() ? body.Get<HandRigComponent>() : new HandRigComponent();
    public static int HandCount(Entity body) => Rig(body).Bones is { Length: > 0 } bones ? bones.Length : 2;

    /// <summary>A hand's number: its bone's place in the body's HandRig, the same on every machine and after losing an arm.</summary>
    public static int HandIndex(Entity body, Entity hand)
    {
        int index = hand.Has<BoneComponent>() ? Array.IndexOf(Rig(body).Bones ?? [], hand.Get<BoneComponent>().BoneName) : -1;
        return index >= 0 ? index : Array.IndexOf(body.Has<HandsComponent>() ? body.Get<HandsComponent>().Hands ?? [] : [], hand);
    }

    /// <summary>The active hand's number: the reported one, else the first that isn't a left hand.</summary>
    public static int ActiveHand(Entity body)
    {
        if (body.Has<ActiveHandStateComponent>()) return body.Get<ActiveHandStateComponent>().Index;
        var rig = Rig(body);
        return Math.Max(0, Array.FindIndex(rig.Bones ?? [], bone => rig.Left?.Contains(bone) != true));
    }

    public static uint HandsUsed(World world, Entity body, Entity except = default)
    {
        uint used = 0;
        foreach (var item in In(world, body))
            if (item != except && item.Get<ItemPlacementComponent>() is { Kind: PlacementKind.Hand } placement) used |= placement.Hands;
        return used;
    }

    /// <summary>Whether that (or nothing, for none) is what a body has in its active hand.</summary>
    public static bool InActiveHand(World world, Entity body, Entity held)
    {
        uint active = 1u << ActiveHand(body);
        return held == Entity.Null ? (HandsUsed(world, body) & active) == 0
            : held.Has<ItemPlacementComponent>() && held.Get<ItemPlacementComponent>() is { Kind: PlacementKind.Hand } at && at.Holder == body && (at.Hands & active) != 0;
    }

    /// <summary>How far (m) a point is from a body's torso, where it reaches from, rather than from its feet.</summary>
    public static double TorsoDistance(Entity body, Vector3D<double> point)
    {
        var delta = point - body.Get<TransformComponent>().Position;
        var up = CombatMovementSystem.UpOf(body).ToDouble();
        delta -= up * Math.Clamp(Vector3D.Dot(delta, up), 0, 1.4);
        return delta.Length;
    }

    /// <summary>How far a body reaches (m), with what the server allows on top.</summary>
    public static double ReachOf(Entity body) => Rig(body).Reach + ReachSlack;

    // ------------------------------------------------------------------ where things are

    /// <summary>What is directly in or on <paramref name="holder"/>.</summary>
    public static List<Entity> In(World world, Entity holder)
    {
        var found = new List<Entity>();
        world.Query(in Items, (Entity item, ref ItemPlacementComponent placement) =>
        {
            if (placement.Kind != PlacementKind.Floor && placement.Holder == holder) found.Add(item);
        });
        return found;
    }

    /// <summary>The body carrying the item, however deep in its bags, or the outermost item when nobody is.</summary>
    public static Entity Root(Entity item)
    {
        for (int depth = 0; depth < MaxDepth && item.Has<ItemPlacementComponent>(); depth++)
        {
            var placement = item.Get<ItemPlacementComponent>();
            if (placement.Kind == PlacementKind.Floor || !SkeletonHierarchy.IsAlive(placement.Holder)) break;
            item = placement.Holder;
        }
        return item;
    }

    /// <summary>The body carrying the item; none when it (or the bag it is in) lies on the floor.</summary>
    public static Entity Carrier(Entity item) => Root(item) is var root && root.Has<ItemPlacementComponent>() ? Entity.Null : root;

    // ------------------------------------------------------------------ what is allowed

    public static bool InGrabRange(Entity actor, Vector3D<double> point, out double radial, out double height, double slack = 0)
    {
        radial = height = 0;
        if (!actor.Has<TransformComponent>()) return false;
        var rig = Rig(actor);
        var delta = point - actor.Get<TransformComponent>().Position;
        var up = CombatMovementSystem.UpOf(actor).ToDouble();
        height = Vector3D.Dot(delta, up);
        radial = (delta - up * height).Length;
        return radial <= rig.Reach + slack && height >= -rig.ReachBelow - slack && height <= rig.ReachHeight + slack;
    }

    private static bool Within(Entity actor, Vector3D<double> point) =>
        actor.Has<TransformComponent>() && (point - actor.Get<TransformComponent>().Position).Length <= Rig(actor).Reach + ReachSlack;

    /// <summary>
    /// Whether <paramref name="actor"/> can take the item from where it is to <paramref name="to"/>. Who wins a contested or
    /// pickpocketed item is not decided here. <paramref name="handsNeeded"/>: 2 for a two-handed weapon.
    /// <paramref name="drawn"/>: an item leaving the slot in the same movement (the two trade places).
    /// </summary>
    public static bool Allowed(World world, Entity actor, Entity item, in ItemPlacementComponent to, int handsNeeded, Entity drawn, out string reason)
    {
        reason = string.Empty;
        if (!SkeletonHierarchy.IsAlive(actor) || actor.Has<DeadComponent>()) reason = "You can't act.";
        else if (item == actor || !item.Has<ItemPlacementComponent>()) reason = "That can't be picked up.";
        else if (Carrier(item) != actor && !InGrabRange(actor, Root(item).Get<TransformComponent>().Position, out _, out _, ReachSlack)) reason = "Too far away.";
        else reason = to.Kind switch
        {
            PlacementKind.Hand => ToHand(world, actor, item, to, handsNeeded),
            PlacementKind.Floor => InHandOf(actor, item) && Falls(actor, to) && Within(actor, to.Position) ? "" : "That can't go there.",
            PlacementKind.Slot => InHandOf(actor, item) && ToSlot(world, actor, to, drawn) ? "" : "That can't go there.",
            PlacementKind.Holster => InHandOf(actor, item) && to.Holder == actor && Free(world, to, drawn) ? "" : "That can't go there.",
            PlacementKind.Grid => InHandOf(actor, item) && ToGrid(world, actor, item, to) ? "" : "It doesn't fit there.",
            PlacementKind.Worn => InHandOf(actor, item) && ToBody(world, actor, item, to) ? "" : "You can't wear that.",
            PlacementKind.Gone => InHandOf(actor, item) ? "" : "You aren't holding that.",
            _ => "That can't go there."
        };
        return reason.Length == 0;
    }

    private static bool InHandOf(Entity actor, Entity item) =>
        item.Get<ItemPlacementComponent>() is { Kind: PlacementKind.Hand } placement && placement.Holder == actor;

    /// <summary>It comes to lie straight below where it was let go, going by what is down for whoever lets go of it.</summary>
    private static bool Falls(Entity actor, in ItemPlacementComponent to)
    {
        const double aside = 0.05;
        double above = to.Landing.Above(to.Position);
        return double.IsFinite((to.Position - to.Rest).LengthSquared) && MathF.Abs(to.Up.LengthSquared() - 1f) < 0.01f && above >= -aside
               && (to.Position - to.Rest - (to.Up * (float)above).ToDouble()).Length <= aside
               && Vector3.Dot(to.Up, CombatMovementSystem.UpOf(actor)) > 0.5f;
    }

    private static string ToHand(World world, Entity actor, Entity item, in ItemPlacementComponent to, int handsNeeded)
    {
        int count = Math.Min(HandCount(actor), 32);
        if (to.Holder != actor || BitOperations.PopCount(to.Hands) != handsNeeded || count < 32 && to.Hands >> count != 0) return "That takes other hands.";
        if ((HandsUsed(world, actor, item) & to.Hands) != 0) return "Your hands are full.";
        // Your own belt comes off with all that is on it. Someone else's has to be empty, as on the client.
        return item.Get<ItemPlacementComponent>().Kind == PlacementKind.Worn && Carrier(item) != actor && item.Has<ContainerComponent>() &&
            In(world, item).Any(content => content.Get<ItemPlacementComponent>().Kind == PlacementKind.Slot) ? "It isn't empty." : "";
    }

    /// <summary>A container the actor has, or one lying within reach.</summary>
    private static bool ToSlot(World world, Entity actor, in ItemPlacementComponent to, Entity drawn) =>
        SkeletonHierarchy.IsAlive(to.Holder) && to.Holder.Has<ContainerComponent>() && Free(world, to, drawn) &&
        (Carrier(to.Holder) is var carrier && carrier == actor ||
         carrier == Entity.Null && Root(to.Holder) == to.Holder && InGrabRange(actor, to.Holder.Get<TransformComponent>().Position, out _, out _, ReachSlack));

    /// <summary>The actor's body has the socket the piece is made for, with nothing worn there.</summary>
    private static bool ToBody(World world, Entity actor, Entity item, ItemPlacementComponent to) =>
        to.Holder == actor && item.Has<ArmorPieceComponent>() && item.Get<ArmorPieceComponent>().Socket == to.Slot &&
        actor.Has<ArmorSocketsComponent>() && actor.Get<ArmorSocketsComponent>().Find(to.Slot) != null &&
        !In(world, actor).Any(other => other.Get<ItemPlacementComponent>().Kind == PlacementKind.Worn &&
            other.Has<ArmorPieceComponent>() && other.Get<ArmorPieceComponent>().Socket == to.Slot);

    /// <summary>The first slot that takes the item and isn't <paramref name="taken"/>, or null.</summary>
    public static ContainerSlot? FreeSlot(Entity container, Entity item, CombatWeaponPrototype? weapon, Func<ContainerSlot, bool> taken) =>
        container.Has<ContainerComponent>() ? container.Get<ContainerComponent>().Slots?.FirstOrDefault(slot => !taken(slot) && slot.Takes(item, weapon)) : null;

    /// <summary>The holder has a slot of that name and it is free.</summary>
    private static bool Free(World world, ItemPlacementComponent to, Entity drawn)
    {
        bool exists = to.Kind == PlacementKind.Slot
            ? to.Holder.Get<ContainerComponent>().Slots?.Any(slot => slot.Name == to.Slot) == true
            : to.Holder.Has<HolsterComponent>() && to.Holder.Get<HolsterComponent>().Slots?.Any(slot => slot.Name == to.Slot) == true;
        return exists && !In(world, to.Holder).Any(item => item != drawn && item.Get<ItemPlacementComponent>() is var p && p.Kind == to.Kind && p.Slot == to.Slot);
    }

    private static bool IsAdminGhost(Entity actor) =>
        actor.Has<AdminGhostComponent>() || (actor.Has<GhostBodyComponent>() && actor.Get<GhostBodyComponent>().Admin);

    private static bool ToGrid(World world, Entity actor, Entity item, in ItemPlacementComponent to)
    {
        if (!SkeletonHierarchy.IsAlive(to.Holder) || !to.Holder.Has<InventoryGridComponent>() || Carrier(to.Holder) != actor || item == to.Holder) return false;
        if (!IsAdminGhost(actor) && (item.Has<InventoryGridComponent>() || item.Has<ContainerComponent>() || item.Has<ArmorPieceComponent>())) return false;
        var size = Size(item);
        return GridOf(world, to.Holder, item).Fits(to.X, to.Y, size.CellsWide, size.CellsHigh);
    }

    public static ItemComponent Size(Entity item) => item.Has<ItemComponent>() ? item.Get<ItemComponent>() : new ItemComponent();

    /// <summary>A bag's cells as its contents' placements fill them.</summary>
    public static ItemGrid GridOf(World world, Entity bag, Entity except = default)
    {
        var data = bag.Get<InventoryGridComponent>();
        var grid = new ItemGrid(data.Width, data.Height);
        foreach (var content in In(world, bag))
        {
            var placement = content.Get<ItemPlacementComponent>();
            var size = Size(content);
            if (content != except && placement.Kind == PlacementKind.Grid && grid.Fits(placement.X, placement.Y, size.CellsWide, size.CellsHigh))
                grid.Fill(placement.X, placement.Y, size.CellsWide, size.CellsHigh, true);
        }
        return grid;
    }
}
