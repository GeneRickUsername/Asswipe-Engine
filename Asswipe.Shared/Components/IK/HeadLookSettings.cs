using System.Numerics;
using Asswipe.Shared.Animation;

namespace Asswipe.Shared.Components.IK;

/// <summary>
/// Head look (<c>look:</c> on <c>ProceduralLocomotion</c>). Drives the IK chain that ends at <see cref="Bone"/> (for
/// example spine -> head), which nothing else targets. Every frame the target is placed where the animated pose already has
/// the head, moved by up to <see cref="Lean"/> toward where the character looks, with the head turned to face that way.
/// The look direction is the aim (AimComponent.Direction) when there is one, else the body's forward, limited to
/// <see cref="MaxYaw"/> / <see cref="MaxPitchUp"/> / <see cref="MaxPitchDown"/> off the body. A rig without such a chain
/// is left alone.
/// </summary>
public sealed class HeadLookSettings
{
    public bool Enabled = true;
    /// <summary>Effector bone of the chain to drive.</summary>
    public string Bone = "head";
    /// <summary>Furthest the head turns left or right of the body (degrees).</summary>
    public float MaxYaw = 70f;
    public float MaxPitchUp = 40f;
    public float MaxPitchDown = 50f;
    /// <summary>How far (m) the head moves toward the look direction, at full turn; the spine bends to carry it.</summary>
    public float Lean = 0.05f;
    /// <summary>How quickly the look follows the aim (1/s).</summary>
    public float Smoothing = 10f;
}

