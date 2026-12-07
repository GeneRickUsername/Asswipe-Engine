using System.Numerics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Components.IK;

public enum IKConstraintType
{
    None,
    Hinge, // Revolute joint (e.g., Knee / Elbow)
    Cone   // Ball-and-socket constraint (e.g., Shoulder / Hip)
}

