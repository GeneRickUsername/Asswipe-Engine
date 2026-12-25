using System.Numerics;
using Asswipe.Shared.Network;
using Silk.NET.Maths;

namespace Asswipe.Shared.Components.Inventory;

/// <summary>On a character that has an item in hand up to its eyes, or is just lowering it.</summary>
[NotReplicated]
public struct LookingCloselyComponent : IComponent
{
    public Entity Item, Hand;
    /// <summary>It is going back down: the character is free again.</summary>
    public bool Leaving;
    /// <summary>The move keys have been up since it began, so pressing one means to stop.</summary>
    public bool KeysUp;
    /// <summary>How far up the item is, 0 to 1.</summary>
    public float Raised;
    /// <summary>The eyes, from the character's place in its own space.</summary>
    public Vector3 Eyes;
    /// <summary>Where the item is in the hand otherwise.</summary>
    public Vector3D<double> HeldPosition;
    public Quaternion HeldRotation;

    public LookingCloselyComponent()
    {
        Item = Hand = Entity.Null;
        HeldRotation = Quaternion.Identity;
    }

    public readonly float Weight => Raised * Raised * (3f - 2f * Raised);
}
