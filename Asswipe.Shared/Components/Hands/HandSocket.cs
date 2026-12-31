using System.Numerics;

namespace Asswipe.Shared.Components.Hands;

/// <summary>A place on a hand's skin that holds things (see <see cref="HandSocketsComponent"/>).</summary>
public sealed class HandSocket
{
    /// <summary>What weapon sockets call it; the two hands have the same names.</summary>
    public string Name = "Palm";
    public string Bone = "hand.R";
    /// <summary>In the bone's axes (m).</summary>
    public Vector3 Position;
    /// <summary>+Z out of the skin, +Y the way the fingers point there.</summary>
    public Quaternion Rotation = Quaternion.Identity;
}
