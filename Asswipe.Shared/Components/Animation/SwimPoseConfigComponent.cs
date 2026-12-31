using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Components.Animation;

/// <summary>How a rig looks in deep water (<c>- type: SwimPoseConfig</c>). The values written here are the fallbacks when a prototype leaves a field out.</summary>
public struct SwimPoseConfigComponent : IComponent
{
    /// <summary>The strokes for staying where one is, for going ahead and for going sideways, and what it does when it goes under.</summary>
    public ProtoId<SwimStrokePrototype> Tread = "Tread", Breast = "Breast", Side = "Side", Flail = "Flail";
    /// <summary>How fast one stroke gives way to another, and how fast the body turns the way it goes (Hz).</summary>
    public float Frequency = 1.6f, TurnFrequency = 1.2f;
    /// <summary>Slower than this through the water (m/s) it treads water, and at this speed (m/s) it is all stroke.</summary>
    public float Still = 0.25f, Swims = 0.8f;

    public SwimPoseConfigComponent() { }
}
