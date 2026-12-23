using System.Numerics;

namespace Asswipe.Shared.Components.Physics;

/// <summary>A planted or swinging foot of the balance (metres, places as <see cref="BalanceMetricsComponent"/> counts them).</summary>
public struct BalanceFoot
{
    /// <summary>Touching the ground this step.</summary>
    public bool Contact;
    /// <summary>Where it stands (held there while it bears weight).</summary>
    public Vector3 Planted;
    /// <summary>Body position this step.</summary>
    public Vector3 Position;
    /// <summary>Seconds since it last landed.</summary>
    public float SinceLanding;
    /// <summary>Seconds since it last touched anything.</summary>
    public float AirTime;
    /// <summary>Left the ground at some point of the current swing (a dragged foot's contact isn't a landing).</summary>
    public bool Lifted;

    public void Move(Vector3 by)
    {
        if (Planted != Vector3.Zero) Planted += by;
        Position += by;
    }
}

