using System.Numerics;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Prototypes.Physics;
using Asswipe.Shared.Systems.Body;
using Asswipe.Shared.YAML;

namespace Asswipe.Client.Graphics.Creatures;

/// <summary>What a joined creature has besides its skin, put together from its parts: hit shapes, layers and organs.</summary>
public sealed record CreatureBody(RagdollProfilePrototype Profile, Dictionary<string, ProtoId<BodyPartPrototype>> Layers, List<OrganDefinition> Organs)
{
    /// <summary>Bodies are about as heavy as water (kg/m³).</summary>
    private const float Density = 1000f;

    /// <param name="id">What the hit shapes are called.</param>
    public static CreatureBody Of(string id, MeshData mesh, BoneSource[] sources, Func<string, CreaturePartPrototype?> partOf)
    {
        var skeleton = mesh.Skeleton!;
        var made = new CreatureBody(new RagdollProfilePrototype { ID = id }, new(StringComparer.Ordinal), new());
        var shapes = HitShapeFit.Of(mesh);
        for (int i = 0; i < sources.Length; i++)
        {
            string name = skeleton.BoneNames[i];
            var part = partOf(sources[i].Part);
            var known = part?.Bones.Find(b => b.Bone == sources[i].Bone);
            if (known?.Layers.IsValid == true) made.Layers[LimbConditionComponent.WithoutSide(name)] = known.Layers;
            if (shapes[i] is { } shape)
            {
                var usual = RagdollAuthoring.UsualFor(sources[i].Bone);
                shape.Zone = known?.Zone ?? usual?.Zone ?? HitZone.Appendage;
                shape.Joint = Joint(known?.Joint ?? usual?.Joint ?? new BoneJointDefinition(), sources[i].Mirrored);
                shape.MassFraction = BoneColliderMath.Volume(shape);
                made.Profile.Bodies.Add(shape);
            }

            Matrix4x4.Invert(skeleton.BoneInfo[name].InvBindPose, out var bone);
            float size = new Vector3(bone.M11, bone.M12, bone.M13).Length();
            foreach (var organ in part?.Organs ?? [])
                if (organ.Bone == sources[i].Bone) made.Organs.Add(made.Put(organ, name, size, sources[i].Mirrored));
        }

        float total = made.Profile.Bodies.Sum(b => b.MassFraction);
        foreach (var body in made.Profile.Bodies) body.MassFraction /= total;
        made.Profile.TotalMass = Volume(mesh) * Density;
        return made;
    }

    private static BoneJointDefinition Joint(BoneJointDefinition joint, bool mirrored) => new()
    {
        Kind = joint.Kind, SwingLimitDegrees = joint.SwingLimitDegrees, Strength = joint.Strength,
        HingeAxis = mirrored ? new Vector3(joint.HingeAxis.X, -joint.HingeAxis.Y, -joint.HingeAxis.Z) : joint.HingeAxis,
        HingeMinDegrees = joint.HingeMinDegrees, HingeMaxDegrees = joint.HingeMaxDegrees,
        TwistMinDegrees = mirrored ? -joint.TwistMaxDegrees : joint.TwistMinDegrees, TwistMaxDegrees = mirrored ? -joint.TwistMinDegrees : joint.TwistMaxDegrees,
    };

    private OrganDefinition Put(OrganDefinition organ, string bone, float size, bool mirrored)
    {
        var mine = OrganAuthoring.Clone(organ);
        (mine.Bone, mine.Offset, mine.HalfExtents) = (bone, organ.Offset * size, organ.HalfExtents * size);
        (mine.ShowsAt, mine.ShowsSize) = (organ.ShowsAt * size, organ.ShowsSize * size);
        if (mine.Id.Length == 0) mine.Id = mine.Kind.ToString();
        if (mirrored)
        {
            mine.Offset = mine.Offset with { X = -mine.Offset.X };
            mine.ShowsAt = mine.ShowsAt with { X = -mine.ShowsAt.X };
            mine.Rotation = new Quaternion(mine.Rotation.X, -mine.Rotation.Y, -mine.Rotation.Z, mine.Rotation.W);
            if (mine.Id[^1] is 'L' or 'R') mine.Id = mine.Id[..^1] + (mine.Id[^1] == 'L' ? 'R' : 'L');
        }
        string name = mine.Id;
        for (int n = 2; Organs.Exists(o => o.Id == mine.Id); n++) mine.Id = name + n;
        return mine;
    }

    /// <summary>The room (m³) inside a closed mesh.</summary>
    private static float Volume(MeshData mesh)
    {
        float six = 0f;
        for (int i = 0; i < mesh.Indices.Length; i += 3)
            six += Vector3.Dot(mesh.Vertices[mesh.Indices[i]].Position, Vector3.Cross(mesh.Vertices[mesh.Indices[i + 1]].Position, mesh.Vertices[mesh.Indices[i + 2]].Position));
        return MathF.Abs(six) / 6f;
    }
}
