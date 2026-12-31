using System.Numerics;
using Asswipe.Shared.Components.Body;
using Silk.NET.Maths;

namespace Asswipe.Shared.Events.Body;

/// <summary>Raised on a body when a blow went through the last of what held an arm or leg on. It is still there.</summary>
/// <param name="Point">Where the blow landed (world), with the way out of the skin there.</param>
public record struct LimbSeveredEvent(Limb Limb, string Bone, Vector3D<double> Point, Vector3 Outward);
