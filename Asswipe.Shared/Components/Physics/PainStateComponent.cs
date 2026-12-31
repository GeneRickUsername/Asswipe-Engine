using System.Numerics;
using Silk.NET.Maths;
using BepuPhysics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Physics;

/// <summary>Where a character was last hit and how much it still hurts (ImpactComplianceSystem). Added at runtime.</summary>
public struct PainStateComponent : IComponent
{
    /// <summary>The struck body (valid while the rig has bodies) and the hit point in that body's frame.</summary>
    [YamlIgnore] public BodyHandle InjuredBody;
    [YamlIgnore] public bool HasInjuredBody;
    [YamlIgnore] public Vector3 LocalHitPoint;
    /// <summary>0..1, decays over time.</summary>
    [YamlIgnore] public float PainIntensity;
    /// <summary>The struck bone: what a free hand clutches (the wound-pressing IK) and what the spine curls toward.</summary>
    [YamlIgnore] public string ClutchingPart;
    /// <summary>The struck joint and its parents up to the pelvis: the joints that go compliant.</summary>
    [YamlIgnore] public ulong InjuredJoints;
    /// <summary>World hit point when the hit landed (before the bodies existed).</summary>
    [YamlIgnore] public Vector3D<double> WorldHitPoint;
}

