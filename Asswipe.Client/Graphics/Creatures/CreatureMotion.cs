using System.Numerics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Client.Graphics.Creatures;

/// <summary>How a joined creature moves, worked out from its parts: how high it stands, how its legs take turns, and what it strikes with.</summary>
/// <param name="Lift">How far up (m) the mesh goes so that it stands on the ground.</param>
/// <param name="Spine">The bones of the body.</param>
/// <param name="AttackRange">From how far (m, middle to middle) its shortest blow gets there. 0: it has none.</param>
public sealed record CreatureMotion(float Lift, List<ProceduralGaitLimbData> Legs, List<FabrikChainSpec> Chains, List<CreatureBlow> Blows, float AttackRange, string[] Spine)
{
    private readonly record struct Leg(string Foot, Vector3 At, float Sole, float Length, int Bones, PartStep Step);

    public static CreatureMotion Of(MeshData mesh, BoneSource[] sources, Func<string, CreaturePartPrototype?> partOf)
    {
        var names = mesh.Skeleton!.BoneNames;
        var at = names.Select(n => Matrix4x4.Invert(mesh.Skeleton.BoneInfo[n].InvBindPose, out var m) ? m.Translation : default).ToArray();
        var made = new CreatureMotion(0f, new(), new(), new(), 0f, names.Where((_, i) => sources[i].Joint < 0).ToArray());

        var legs = new List<Leg>();
        for (int first = 0; first < sources.Length;)
        {
            int next = first + 1;
            while (next < sources.Length && sources[next].Joint == sources[first].Joint && sources[next].Mirrored == sources[first].Mirrored) next++;
            if (sources[first].Joint >= 0 && partOf(sources[first].Part) is { Kind: PartKind.Leg } part && next - first > 1)
            {
                float length = 0f;
                for (int i = first + 1; i < next; i++) length += Vector3.Distance(at[i], at[i - 1]);
                legs.Add(new Leg(names[next - 1], at[next - 1], SoleOf(mesh, first, next), length, next - first, part.Step));
            }
            first = next;
        }
        float lift = legs.Count == 0 ? 0f : -legs.Min(l => l.Sole + l.Length * l.Step.Crouch);
        // Neighbours on a side and the two of a pair step at different times.
        foreach (int side in new[] { 1, -1, 0 })
        {
            int k = 0;
            foreach (var leg in legs.Where(l => SideOf(l.At) == side).OrderByDescending(l => l.At.Z))
            {
                made.Legs.Add(new ProceduralGaitLimbData
                {
                    Role = side < 0 ? GaitLimbRole.RightFoot : GaitLimbRole.LeftFoot, EndEffectorBone = leg.Foot, PhaseOffset = (k++ + (side < 0 ? 1 : 0)) % 2 * 0.5f,
                    StrideLength = leg.Length * leg.Step.Length, StrideHeight = leg.Length * leg.Step.Height,
                    // The sole is on the ground, and the bone as far over it as it was made.
                    RestLocalOffset = leg.At with { Y = leg.At.Y - leg.Sole },
                });
                made.Chains.Add(Chain(leg.Foot, leg.Bones - 1, false));
            }
        }

        for (int i = 0; i < sources.Length; i++)
        {
            if (partOf(sources[i].Part)?.Bones.Find(b => b.Bone == sources[i].Bone)?.Blow is not { } blow) continue;
            int from = i;
            float reach = 0f;
            for (int k = 0; k < blow.Bones && from > 0 && sources[from - 1].Joint == sources[i].Joint && sources[from - 1].Mirrored == sources[i].Mirrored; k++, from--) reach += Vector3.Distance(at[from], at[from - 1]);
            if (from == i) continue;
            made.Blows.Add(new CreatureBlow(names[i], names[from], reach, blow));
            // Before the legs, so that feet stay on the ground when a bite pulls the chest along.
            if (!made.Chains.Exists(c => c.EndEffectorBone == names[i])) made.Chains.Insert(0, Chain(names[i], i - from, true));
        }
        float range = made.Blows.Count == 0 ? 0f : made.Blows.Min(b => MathF.Max(0f, at[Array.IndexOf(names, b.From)].Z) + b.Reach);
        return made with { Lift = lift, AttackRange = range };
    }

    private static int SideOf(Vector3 p) => MathF.Abs(p.X) < 0.02f ? 0 : MathF.Sign(p.X);

    /// <summary>The lowest skin of some bones.</summary>
    private static float SoleOf(MeshData mesh, int from, int to)
    {
        float low = float.MaxValue;
        foreach (ref readonly var v in mesh.Vertices.AsSpan())
            if (v.BoneIndices.X >= from && v.BoneIndices.X < to && v.BoneWeights.X >= 0.5f) low = MathF.Min(low, v.Position.Y);
        return low == float.MaxValue ? 0f : low;
    }

    private static FabrikChainSpec Chain(string bone, int hops, bool poseOnly) => new()
    {
        EndEffectorBone = bone, MaxChainLength = hops, PoseOnly = poseOnly, Iterations = 10, Tolerance = 0.001f, SoftReach = 0.02f,
        TargetRotation = Quaternion.Identity, ResolvedEntities = new(hops + 1),
    };

    /// <summary>The mesh and its bones, moved up.</summary>
    public static MeshData Lifted(MeshData mesh, float by)
    {
        if (by == 0f || mesh.Skeleton is not { } bones) return mesh;
        var vertices = mesh.Vertices.ToArray();
        for (int i = 0; i < vertices.Length; i++) vertices[i].Position.Y += by;
        var down = Matrix4x4.CreateTranslation(0f, -by, 0f);
        return new MeshData(vertices, mesh.Indices, new AssimpSkeletonData
        {
            BoneCount = bones.BoneCount, BoneNames = bones.BoneNames,
            BoneInfo = bones.BoneInfo.ToDictionary(b => b.Key, b => (b.Value.Index, down * b.Value.InvBindPose)),
            RootNode = new AssimpNodeData { Name = bones.RootNode.Name, Transformation = bones.RootNode.Transformation * Matrix4x4.CreateTranslation(0f, by, 0f), Children = bones.RootNode.Children },
        });
    }
}
