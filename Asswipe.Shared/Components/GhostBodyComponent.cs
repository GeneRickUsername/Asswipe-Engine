using System.Numerics;
using Asswipe.Engine.Extensions;
using Silk.NET.Maths;

namespace Asswipe.Shared.Components;

/// <summary>
/// A player's ghost as the server has it, sent only to those who can see ghosts (GhostSight). The ghost's own player has a
/// local one instead (<see cref="GhostComponent"/>) under the same network id.
/// </summary>
public struct GhostBodyComponent : IComponent
{
    /// <summary>An admin's ghost: it has two hands and can move things.</summary>
    public bool Admin;

    public const int HandCount = 2;

    /// <summary>Where a ghost's hand floats: low in front of its eyes, which look down -Z. Hand 0 is the right one.</summary>
    public static Vector3D<double> HandAt(in TransformComponent eyes, int hand) =>
        eyes.Position + Vector3.Transform(new Vector3(hand == 0 ? 0.28f : -0.28f, -0.22f, -0.6f), eyes.Rotation).ToDouble();
}

/// <summary>Lets the player in this body see ghosts, as other ghosts do.</summary>
public struct GhostSightComponent : IComponent;
