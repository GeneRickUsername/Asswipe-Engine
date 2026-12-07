using System.Numerics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Components.IK;

public struct FabrikChainSpec
{
    /// <summary>Topmost bone of the chain. Empty = walk up <see cref="MaxChainLength"/> parents from the effector.</summary>
    public string SourceBone;
    public string EndEffectorBone;

    /// <summary>Most parent hops from the effector when resolving the chain (0 = up to 16, or until <see cref="SourceBone"/>).</summary>
    public int MaxChainLength;

    /// <summary>Joints in the resolved chain (0 until resolved).</summary>
    public readonly int ChainLength => ResolvedEntities?.Count ?? 0;

    /// <summary>
    /// Direction the chain's middle joints bend toward, in the rig entity's local space (e.g. [0, 0, -1] so elbows point
    /// back on a +Z-facing character, [0, 0, 1] so knees point forward). Zero keeps whatever bend plane the pose has.
    /// </summary>
    public Vector3 PoleDirection;

    public int Iterations;
    public float Tolerance;

    // Target transform data in world space
    public Vector3D<double> TargetPosition;

    /// <summary>World rotation for the end effector when <see cref="HasTargetRotation"/>; otherwise it keeps its local rotation.</summary>
    public Quaternion TargetRotation;
    public bool HasTargetRotation;

    // Cached chain entities from Source/Root (0) to End-Effector (N-1), linked by ParentComponent.
    [YamlDotNet.Serialization.YamlIgnore] public bool IsResolved;
    [YamlDotNet.Serialization.YamlIgnore] public List<Entity> ResolvedEntities;
}

