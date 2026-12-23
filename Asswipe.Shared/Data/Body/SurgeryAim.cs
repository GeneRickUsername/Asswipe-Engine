using Silk.NET.Maths;
using System.Numerics;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Shared.Data.Body;

/// <summary>What someone would do where they point.</summary>
/// <param name="Wound">What it is done to, or null for whole skin.</param>
/// <param name="Point">In the world, and which way the skin faces there.</param>
public readonly record struct SurgeryAim(Entity Patient, string Bone, Vector3D<double> Point, Vector3 Normal, Wound? Wound, SurgeryStepPrototype Step);
