using Asswipe.Shared.Data.Atmosphere;

namespace Asswipe.Shared.Components.Body;

/// <summary>
/// Air to breathe from something worn over the nose and mouth (<c>- type: AirTank</c>). An empty one lets in the air outside.
/// </summary>
public struct AirTankComponent : IComponent
{
    /// <summary>Gas to litres (at normal pressure). Never changed in place: the prototype may share it.</summary>
    public Dictionary<string, float> Holds = new();
    /// <summary>kPa it gives the wearer, or as much as there is outside if that is more.</summary>
    public float Pressure = 30f;
    /// <summary>Degrees Celsius of the air it gives.</summary>
    public float Temperature = 20f;

    public AirTankComponent() { }

    public readonly float Litres => Holds.Values.Sum();
    /// <summary>Less than this (litres) is empty.</summary>
    public const float Empty = 1e-3f;

    public readonly Air Gives(in Air outside) => Air.Of(MathF.Max(Pressure, outside.Pressure), Temperature, Holds);

    /// <summary>Lets out this share (0..1) of all it holds.</summary>
    public void Lose(float share)
    {
        float left = 1f - Math.Clamp(share, 0f, 1f);
        Holds = Holds.ToDictionary(gas => gas.Key, gas => gas.Value * left);
    }
}
