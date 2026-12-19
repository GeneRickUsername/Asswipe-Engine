using System.Numerics;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Animation;

/// <summary>
/// A rig's bone list as the pose baker sees it: names, parents (index into the same arrays, -1 for a top bone), the rest
/// pose and, for top bones, the character-space matrix of whatever non-bone node they hang from (an armature node).
/// Character space is the rig root's local frame (+Z forward, +X left, +Y up), in the rig's own units.
/// </summary>
public sealed class RigSkeleton
{
    public string[] Names = Array.Empty<string>();
    public int[] Parents = Array.Empty<int>();
    public BonePoseSample[] Rest = Array.Empty<BonePoseSample>();
    /// <summary>Top bones only: character-space matrix (row vectors) of the bone's non-bone parent; identity otherwise.</summary>
    public Matrix4x4[] TopParent = Array.Empty<Matrix4x4>();
    /// <summary>The rig root's scale (effector targets are stored in metres, character space is in rig units).</summary>
    public Vector3 RootScale = Vector3.One;
    /// <summary>Joint limits by bone name (the rig's IK constraints), used when an authored pose is solved to its effectors.</summary>
    public readonly Dictionary<string, IKJointConstraintComponent> Constraints = new(StringComparer.Ordinal);

    private readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);

    public int Count => Names.Length;

    public void Build(IReadOnlyList<string> names, IReadOnlyList<int> parents, IReadOnlyList<BonePoseSample> rest, IReadOnlyList<Matrix4x4> topParent)
    {
        int n = names.Count;
        Names = new string[n];
        Parents = new int[n];
        Rest = new BonePoseSample[n];
        TopParent = new Matrix4x4[n];
        _index.Clear();
        for (int i = 0; i < n; i++)
        {
            Names[i] = names[i];
            Parents[i] = parents[i];
            Rest[i] = rest[i];
            TopParent[i] = topParent[i];
            _index.TryAdd(names[i], i);
        }
    }

    public bool TryFind(string bone, out int index) => _index.TryGetValue(bone, out index);

    public static Matrix4x4 Local(in BonePoseSample s) =>
        Matrix4x4.CreateScale(s.Scale) * Matrix4x4.CreateFromQuaternion(SafeNormalize(s.Rotation)) * Matrix4x4.CreateTranslation(s.Position);

    /// <summary>Character-space matrices of every bone for the given locals (parents always come before children).</summary>
    public void Forward(ReadOnlySpan<BonePoseSample> locals, Span<Matrix4x4> into)
    {
        for (int i = 0; i < Count; i++)
        {
            int p = Parents[i];
            into[i] = Local(locals[i]) * (p >= 0 ? into[p] : TopParent[i]);
        }
    }

    /// <summary>Character-space rotation of every bone (rotations only, so it is exact even under non-uniform scale).</summary>
    public void ForwardRotations(ReadOnlySpan<BonePoseSample> locals, Span<Quaternion> into)
    {
        for (int i = 0; i < Count; i++)
        {
            int p = Parents[i];
            Quaternion parent = p >= 0 ? into[p] : TopRotation(i);
            into[i] = SafeNormalize(Quaternion.Concatenate(SafeNormalize(locals[i].Rotation), parent));
        }
    }

    private Quaternion TopRotation(int i) =>
        Matrix4x4.Decompose(TopParent[i], out _, out Quaternion r, out _) ? SafeNormalize(r) : Quaternion.Identity;

    internal static Quaternion SafeNormalize(Quaternion q)
    {
        float l = q.LengthSquared();
        return l > 1e-12f && float.IsFinite(l) ? Quaternion.Normalize(q) : Quaternion.Identity;
    }
}

