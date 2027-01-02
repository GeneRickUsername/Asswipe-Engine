using Silk.NET.Maths;
using System.Numerics;
using Asswipe.Client.Audio.Acoustics;
using Asswipe.Client.Audio.Mixing;
using Asswipe.Client.Audio.Synth;
using Asswipe.Shared.Prototypes.Audio;

namespace Asswipe.Client.Systems.Audio;

/// <summary>A sound playing in the world.</summary>
public sealed class ActiveSound
{
    public required SoundPrototype Sound { get; init; }
    /// <summary>A player talking, which has a volume of its own in the options.</summary>
    public bool IsSpeech { get; init; }
    /// <summary>Logical mix bus for this sound.</summary>
    public AudioBus Bus { get; init; } = AudioBus.Sfx;
    /// <summary>True when this voice is within the top-N Acoustic LOD budget for full multi-bounce raytracing.</summary>
    internal bool FullAcoustics;
    /// <summary>Outdoor ambient/surf emitters that always use fast 1-ray occlusion instead of full multi-bounce room raytracing.</summary>
    public bool LightAcoustics { get; init; }
    /// <summary>It comes through what the player stands on or sits in, which takes no air.</summary>
    public bool ThroughSolid { get; init; }
    public VoiceHandle Voice { get; internal set; }
    public Vector3D<double> Position { get; internal set; }
    /// <summary>The entity it moves with, or <see cref="Entity.Null"/>.</summary>
    public Entity Follow { get; internal set; } = Entity.Null;
    /// <summary>Where on that entity (world axes).</summary>
    public Vector3 Offset { get; internal set; }
    public SourceAcoustics Acoustics { get; } = new();
    /// <summary>How loud it is now against how it was started. For sounds that swell while they go on.</summary>
    public float Level { get; internal set; } = 1f;
    /// <summary>Sets how fast it plays. Null for a sound that plays as it was started.</summary>
    internal RateGenerator? Rate { get; init; }
    internal double StartedAt, SolvedAt;
}
