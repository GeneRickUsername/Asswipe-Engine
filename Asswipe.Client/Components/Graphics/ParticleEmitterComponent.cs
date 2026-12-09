using System.Numerics;
using Asswipe.Engine;

namespace Asswipe.Client.Components.Graphics;

public enum ParticleEmitterKind
{
    /// <summary>Streaks falling through a box above the emitter (or the camera), splashing where they land.</summary>
    Rain,

    /// <summary>A continuous spray of blood droplets from the emitter along <see cref="ParticleEmitterComponent.Direction"/>.</summary>
    Blood,
}

/// <summary>
/// A continuous particle source, simulated by <c>ParticleSystem</c>. One-off bursts (blood from a hit) do not need an
/// entity: call <c>ParticleSystem.EmitBlood</c>, or let it react to <c>CharacterHitEvent</c> on its own.
/// </summary>
public struct ParticleEmitterComponent : IComponent
{
    public ParticleEmitterKind Kind;
    public bool Enabled;

    /// <summary>Particles per second.</summary>
    public float Rate;

    /// <summary>Rain: the box is centred on the camera instead of the entity, so it rains wherever you look.</summary>
    public bool FollowCamera;

    /// <summary>Rain: half size of the spawn box in X/Z (metres).</summary>
    public Vector2 AreaHalfExtents;

    /// <summary>Rain: how far above the centre drops spawn (metres).</summary>
    public float Height;

    /// <summary>Rain: fall speed (m/s). Blood: initial spray speed (m/s).</summary>
    public float Speed;

    /// <summary>Rain: sideways wind added to every drop (m/s).</summary>
    public Vector3 Wind;

    /// <summary>Blood: spray direction in world space. Rain ignores it.</summary>
    public Vector3 Direction;

    /// <summary>Particle size in metres (rain: streak width; blood: droplet diameter). 0 = the kind's default.</summary>
    public float Size;

    /// <summary>Linear RGBA. All zero = the kind's default colour.</summary>
    public Vector4 Color;
}
