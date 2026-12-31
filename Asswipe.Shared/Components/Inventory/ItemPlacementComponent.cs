using System.Numerics;
using Asswipe.Shared.Data.Gravity;
using Silk.NET.Maths;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Inventory;

public enum PlacementKind : byte
{
    Floor,
    /// <summary>In the hands <see cref="ItemPlacementComponent.Hands"/> of a body.</summary>
    Hand,
    /// <summary>In a bag's grid, top-left at <see cref="ItemPlacementComponent.X"/>, <see cref="ItemPlacementComponent.Y"/>.</summary>
    Grid,
    /// <summary>In the named slot of a container (a scabbard on a belt).</summary>
    Slot,
    /// <summary>In one of a body's own holster slots, by name.</summary>
    Holster,
    /// <summary>Worn at the named armor socket of a body.</summary>
    Worn,
    /// <summary>Used up (only ever asked for: the server deletes the item).</summary>
    Gone
}

/// <summary>
/// Where an item is, decided by the server: one component says it all, so moving an item is one change. Clients arrange
/// their own hand bones, slots, grids and meshes to match (ItemSyncSystem). Offline nothing has it.
/// </summary>
public struct ItemPlacementComponent : IComponent
{
    [YamlIgnore] public PlacementKind Kind;
    /// <summary>The body, bag or container it is in; none on the floor.</summary>
    [YamlIgnore] public Entity Holder;
    [YamlIgnore] public string Slot;
    /// <summary>One bit per hand (see <see cref="Asswipe.Shared.Items.ItemPlacements.HandIndex"/>).</summary>
    [YamlIgnore] public uint Hands;
    [YamlIgnore] public int X, Y;
    /// <summary>Floor: where it was let go, where it comes to lie, and which way is up there.</summary>
    [YamlIgnore] public Vector3D<double> Position, Rest;
    [YamlIgnore] public Vector3 Up;
    /// <summary>Floor: how fast it went up at first (m/s), when it was knocked there and didn't just drop.</summary>
    [YamlIgnore] public float Rise;
    /// <summary>Goes up by one with every change the server makes.</summary>
    [YamlIgnore] public uint Revision;

    public static ItemPlacementComponent OnFloor(Vector3D<double> from, Landing to) => new() { Kind = PlacementKind.Floor, Position = from, Rest = to.Rest, Up = to.Up };

    public readonly Landing Landing => new(Rest, Up);

    public ItemPlacementComponent()
    {
        Holder = Entity.Null;
        Slot = string.Empty;
        Up = Vector3.UnitY;
    }

    /// <summary>The same place (where on the floor doesn't matter).</summary>
    public readonly bool Same(in ItemPlacementComponent other) => Kind == other.Kind && Holder == other.Holder && Kind switch
    {
        PlacementKind.Hand => Hands == other.Hands,
        PlacementKind.Grid => X == other.X && Y == other.Y,
        PlacementKind.Slot or PlacementKind.Holster => string.Equals(Slot, other.Slot, StringComparison.Ordinal),
        _ => true
    };
}
