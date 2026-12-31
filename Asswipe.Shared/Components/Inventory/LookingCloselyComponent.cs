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

    /// <summary>Fallback framing when looking down at an empty hand or an item without a CloseLookComponent.</summary>
    public CloseLookComponent FallbackLook;

    public static readonly CloseLookComponent DefaultEmptyHandLook = new()
    {
        Size = new(0.28f, 0.24f),
        Distance = 0.38f,
        TiltDegrees = 14f,
        Hand = new(0f, -0.06f, -0.04f),
        SocketRadius = 0.06f
    };

    public LookingCloselyComponent()
    {
        Item = Hand = Entity.Null;
        HeldRotation = Quaternion.Identity;
        FallbackLook = DefaultEmptyHandLook;
    }

    public readonly float Weight => Raised * Raised * (3f - 2f * Raised);
}
