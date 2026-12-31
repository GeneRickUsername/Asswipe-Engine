using System.Numerics;
using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Weapons;

/// <summary>On a character whose gun is pulled about by its parts: how far it has given way in the hand that holds it, in the gun's own frame.</summary>
[NotReplicated]
public struct WeaponTugComponent : IComponent
{
    /// <summary>Metres, and metres a second.</summary>
    public Vector3 Offset, Velocity;
    /// <summary>About the grip: axis times angle (radians), and its rate.</summary>
    public Vector3 Turn, Spin;
    /// <summary>What the sliding parts had a frame ago (kg m/s): whatever they gain or lose, the gun gets the other way round.</summary>
    public Vector3 Momentum;
}
