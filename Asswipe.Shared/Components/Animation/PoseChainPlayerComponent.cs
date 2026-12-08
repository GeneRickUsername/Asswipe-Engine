using Asswipe.Shared.Animation;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Animation;

/// <summary>
/// Plays a <see cref="PoseChainPrototype"/> on a rig (<c>- type: PoseChainPlayer</c>) as an Overlay layer: each step blends
/// in over its own duration, holds, and the chain blends back out (or loops). <see cref="Reverse"/> plays the same timeline
/// backwards (a step-forward chain becomes the backstep). The Animation Editor's sequencer previews chains through this,
/// and gameplay can start one by setting <see cref="Chain"/> and <see cref="Playing"/>.
/// </summary>
public struct PoseChainPlayerComponent : IComponent
{
    public ProtoId<PoseChainPrototype> Chain;
    /// <summary>Playback rate (1 = as authored).</summary>
    public float Speed;
    /// <summary>Read the chain's timeline from its end.</summary>
    public bool Reverse;
    /// <summary>Loop even if the chain itself does not.</summary>
    public bool Loop;
    public bool Playing;
    /// <summary>Overall weight of the layer.</summary>
    public float Weight;

    /// <summary>Seconds into the chain.</summary>
    [YamlIgnore] public float Time;
    /// <summary>Set once a non-looping chain has played through (Playing goes false).</summary>
    [YamlIgnore] public bool Finished;
    /// <summary>A chain that is not registered (the editor's unsaved sequence). Wins over <see cref="Chain"/> when set.</summary>
    [YamlIgnore] public PoseChainPrototype? Inline;

    public PoseChainPlayerComponent()
    {
        Chain = default; Speed = 1f; Reverse = false; Loop = false; Playing = true; Weight = 1f;
        Time = 0f; Finished = false; Inline = null;
    }
}
