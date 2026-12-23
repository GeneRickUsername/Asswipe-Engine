using Silk.NET.Maths;

namespace Asswipe.Shared.Components.Wormholes;

/// <summary>The space inside a wormhole, on the entity that stands for it. Knows where it leads, for whoever asks what the air in it
/// is like.</summary>
public struct WormholeThroatComponent : IComponent
{
    /// <summary>Right outside the mouth at its +Z end, and the one at its -Z end.</summary>
    public Vector3D<double> Front, Back;
}
