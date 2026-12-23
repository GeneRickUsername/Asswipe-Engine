namespace Asswipe.Shared.Components.Gravity;

/// <summary>
/// Something worn that holds the wearer to what is under their feet where nothing else pulls (<c>- type: MagneticBoot</c>). What
/// several of them pull adds up.
/// </summary>
public struct MagneticBootComponent : IComponent
{
    /// <summary>In g.</summary>
    public float Pull = 0.75f;
    /// <summary>How far under the feet it still pulls (m).</summary>
    public float Reach = 0.3f;

    public MagneticBootComponent() { }
}
