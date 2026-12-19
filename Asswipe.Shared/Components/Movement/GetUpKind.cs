using System.Numerics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Movement;

/// <summary>Which way a ragdoll came to rest, which picks the get-up key (<see cref="CombatMovementComponent.GetUpKind"/>).</summary>
public enum GetUpKind : byte
{
    None = 0,
    /// <summary>Hips facing the floor: up from hands and knees.</summary>
    FaceDown,
    /// <summary>Hips facing the sky: sit up, then up onto the feet.</summary>
    FaceUp
}

