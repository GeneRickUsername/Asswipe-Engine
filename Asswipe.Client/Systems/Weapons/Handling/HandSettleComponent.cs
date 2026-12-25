using System.Numerics;
using Asswipe.Shared.Network;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Weapons.Handling;

/// <summary>On a character whose hands are to be exactly on something: how far past their targets the arms have to go for that.</summary>
[NotReplicated]
public struct HandSettleComponent : IComponent
{
    public Hold Right, Left;

    /// <summary>One hand: the socket of it that goes to a place, and what is added to the target so that it gets there.</summary>
    public struct Hold
    {
        public string? Bone, Socket;
        public Vector3D<double> Wanted;
        public Vector3 Add;
        /// <summary>It was asked for in the last frame too, so <see cref="Add"/> still holds.</summary>
        public bool Kept;
    }
}
