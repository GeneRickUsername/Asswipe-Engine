using System.Numerics;
using Arch.Core;

namespace Asswipe.Shared.Components.Bones;

public enum IKConstraintType
{
    None,
    Hinge, // Revolute joint (e.g., Knee / Elbow)
    Cone   // Ball-and-socket constraint (e.g., Shoulder / Hip)
}

