using System.Numerics;
using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Machines;

public enum PedalKind : byte { Gas, Brake }

/// <summary>On a machine's control (<c>- type: Pedal</c>): a foot of whoever sits at the machine presses it. See <see cref="Asswipe.Shared.Machines.Pedals"/>.</summary>
[NotReplicated]
public struct PedalComponent : IComponent
{
    public PedalKind Kind;
    /// <summary>Where the ankle is from the tread while a foot is on it (m), in the axes of whoever sits there.</summary>
    public Vector3 Ankle = new(0f, 0.11f, -0.11f);

    public PedalComponent() { }
}

/// <summary>On a machine's control (<c>- type: SteeringControl</c>): while someone holds it, the keys to move left and right turn it.</summary>
[NotReplicated]
public struct SteeringControlComponent : IComponent
{
    /// <summary>How fast hands turn it with the keys (degrees a second).</summary>
    public float Rate = 260f;
    /// <summary>Where the keys have it now (degrees).</summary>
    [YamlIgnore] public float Turned;

    /// <summary>Where a wheel goes from here: all the way to the side of the key (-1..1), or back to the middle at 0.</summary>
    public static float Toward(float now, float side, float min, float max, float most)
    {
        float to = side < 0f ? -side * min : side * max;
        return now + Math.Clamp(to - now, -most, most);
    }

    public SteeringControlComponent() { }
}
