using System.Numerics;

namespace Asswipe.Shared.Components.Space;

/// <summary>
/// Pushes or turns the ship it is aboard (<c>- type: ShipDrive</c>). Fitted into a machine it follows the level of its net, so a lever
/// is a throttle, and a level below 0 pushes backwards. Anywhere else it does nothing.
/// </summary>
[Asswipe.Shared.Network.NotReplicated]
public struct ShipDriveComponent : IComponent
{
    /// <summary>At full power, along the ship's axes: the push (m/s^2) and how fast it turns faster (degrees a second, each second).</summary>
    public Vector3 Push, Turn;
    /// <summary>The level that is full power, and the one up to which nothing happens, so that a lever has a middle that can be found.</summary>
    public float Full = 1.2f, Least = 0.25f;

    /// <summary>How much of its power a level gives, -1 to 1.</summary>
    public readonly float Share(float level) =>
        MathF.Abs(level) <= Least || Full <= Least ? 0f : MathF.CopySign(MathF.Min(1f, (MathF.Abs(level) - Least) / (Full - Least)), level);

    public ShipDriveComponent() { }
}
