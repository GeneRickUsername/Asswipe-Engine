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

