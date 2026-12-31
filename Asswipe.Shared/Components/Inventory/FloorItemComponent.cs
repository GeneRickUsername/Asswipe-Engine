using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Gravity;
using Silk.NET.Maths;

namespace Asswipe.Shared.Components.Inventory;

/// <summary>An item entity lying in the world (<c>- type: FloorItem</c>) that a character can pick up by interacting with it.</summary>
public struct FloorItemComponent : IComponent
{
    [YamlDotNet.Serialization.YamlIgnore] public bool Falling;
    [YamlDotNet.Serialization.YamlIgnore] public Landing To;
    /// <summary>Speed is downward (m/s), below 0 while it still goes up.</summary>
    [YamlDotNet.Serialization.YamlIgnore] public double Gravity, Speed;
    /// <summary>What it does beside falling (m/s).</summary>
    [YamlDotNet.Serialization.YamlIgnore] public Vector3D<double> Along;
    /// <summary>Target flat resting orientation on the ground so dropped items lie naturally with unique yaw.</summary>
    [YamlDotNet.Serialization.YamlIgnore] public Quaternion RestRotation;
    [YamlDotNet.Serialization.YamlIgnore] public bool HasRestRotation;
    [YamlDotNet.Serialization.YamlIgnore] public Vector3 TumbleAxis;
    [YamlDotNet.Serialization.YamlIgnore] public float TumbleSpeed;

    /// <summary>Knocked away from somewhere, to land where it says.</summary>
    /// <param name="rise">How fast it goes up at first (m/s).</param>
    /// <param name="pull">How hard gravity pulls there, in g.</param>
    public static FloorItemComponent Tossed(in Vector3D<double> from, Landing to, float rise, double gravity, double pull)
    {
        double above = to.Above(from), falls = Math.Max(gravity * pull, 0.01);
        double seconds = (rise + Math.Sqrt(Math.Max(0.0, rise * rise + 2.0 * falls * above))) / falls;
        var level = to.Rest - from + to.Up.ToDouble() * above;
        return new FloorItemComponent { Falling = seconds > 0.0, To = to, Gravity = gravity, Speed = -rise, Along = seconds > 1e-3 ? level / seconds : default };
    }
}
