using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Systems.Body;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>The organs that the Creature Editor works on, in the creature on its stage: where they are, their other halves, and what they clip.</summary>
public sealed class CreatureOrgans
{
    private readonly Dictionary<string, Entity> _bones = new(StringComparer.Ordinal);
    private readonly List<OrganClip> _clips = new();
    private Entity _rig = Entity.Null;

    public readonly List<OrganDefinition> All = new();
    public IReadOnlyDictionary<string, Entity> Bones => _bones;
    public IReadOnlyList<OrganClip> Clips => _clips;

    public void Clear()
    {
        All.Clear();
        _clips.Clear();
        _bones.Clear();
        _rig = Entity.Null;
    }

    public bool Stand(Entity rig)
    {
        _rig = rig;
        SkeletonHierarchy.BuildBoneNameMap(rig, _bones);
        return _bones.Count > 0;
    }

    public bool TryPose(OrganDefinition organ, out ColliderPose pose)
    {
        pose = default;
        if (!TryBone(organ.Bone, out var bone)) return false;
        pose = OrganShape.Pose(organ, bone);
        return true;
    }

    private bool TryBone(string name, out Matrix4X4<double> world)
    {
        world = default;
        if (!_bones.TryGetValue(name, out var bone) || !SkeletonHierarchy.IsAlive(bone)) return false;
        world = SkeletonHierarchy.ComputeWorldMatrix(bone);
        return true;
    }

    /// <summary>Puts an organ somewhere in the world, on the bone it is on or another. With <paramref name="mirror"/> its other half goes along.</summary>
    public bool Place(OrganDefinition organ, in ColliderPose pose, bool mirror, string? bone = null)
    {
        if (!TryBone(bone ?? organ.Bone, out var world)) return false;
        organ.Bone = bone ?? organ.Bone;
        OrganShape.Place(organ, world, pose);
        if (mirror) Follow(organ);
        return true;
    }

    /// <summary>Gives the other half of an organ the same size, on the other side.</summary>
    public void Follow(OrganDefinition organ)
    {
        if (OtherSide(organ.Id) is not { } id || All.Find(o => o != organ && o.Id == id) is not { } other || !TryPose(organ, out var pose)) return;
        string bone = OtherSide(organ.Bone) is { } across && _bones.ContainsKey(across) ? across : organ.Bone;
        if (!TryBone(bone, out var world)) return;
        var rig = PoseAuthoring.GetRigFrame(_rig);
        other.Bone = bone;
        other.HalfExtents = organ.HalfExtents;
        OrganShape.Place(other, world, OrganShape.Mirror(pose, rig.Origin, rig.Rotation));
    }

    /// <summary>The name of the same thing on the other side: LungL and LungR, hand.L and hand.R. Null: it has no side.</summary>
    public static string? OtherSide(string name) => name.Length < 2 ? null : name[^1] switch
    {
        'L' => name[..^1] + 'R',
        'R' => name[..^1] + 'L',
        _ => null,
    };

    /// <summary>Makes an organ into a left and a right one. Null: it already is one of two, or a name is taken.</summary>
    public OrganDefinition? Pair(OrganDefinition organ)
    {
        if (!TryPose(organ, out var pose)) return null;
        if (OtherSide(organ.Id) is not { } id)
        {
            var rig = PoseAuthoring.GetRigFrame(_rig);
            // Left is +X on a rig.
            bool left = Vector3.Dot((pose.Center - rig.Origin).ToFloat(), Vector3.Transform(Vector3.UnitX, rig.Rotation)) >= 0f;
            string mine = organ.Id + (left ? 'L' : 'R');
            id = organ.Id + (left ? 'R' : 'L');
            if (Taken(mine) || Taken(id)) return null;
            organ.Id = mine;
        }
        else if (Taken(id)) return null;
        var other = OrganAuthoring.Clone(organ);
        other.Id = id;
        All.Insert(All.IndexOf(organ) + 1, other);
        Follow(organ);
        return other;
    }

    public bool Taken(string id) => All.Exists(o => string.Equals(o.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>A name that no organ has yet.</summary>
    public string Free(string name)
    {
        if (!Taken(name)) return name;
        int n = 2;
        while (Taken(name + n)) n++;
        return name + n;
    }

    /// <summary>The organs that a path goes through, nearest first.</summary>
    public List<int> OnPath(Vector3D<double> from, Vector3 direction, float depth)
    {
        var found = new List<(float At, int Index)>();
        for (int i = 0; i < All.Count; i++)
            if (TryPose(All[i], out var pose) && OrganShape.PathHits(from, direction, depth, pose, All[i].HalfExtents))
                found.Add((Vector3.Dot((pose.Center - from).ToFloat(), direction), i));
        return found.OrderBy(f => f.At).Select(f => f.Index).ToList();
    }

    /// <summary>Looks again at what every organ clips. Less than <paramref name="allowed"/> metres doesn't count.</summary>
    public void FindClips(CreatureSkin skin, float allowed)
    {
        _clips.Clear();
        foreach (var organ in All)
        {
            if (!TryPose(organ, out var pose)) { _clips.Add(new OrganClip(0f, false, string.Empty, 0f)); continue; }
            float comesOut = skin.Ready ? skin.ComesOut(pose, organ.HalfExtents) : 0f;
            bool outside = skin.Ready && !skin.Holds(pose.Center);
            (string into, float deepest) = (string.Empty, allowed);
            foreach (var other in All)
                if (other != organ && TryPose(other, out var there) && OrganShape.Overlap(pose, organ.HalfExtents, there, other.HalfExtents) is var depth && depth > deepest)
                    (into, deepest) = (other.Id, depth);
            _clips.Add(new OrganClip(comesOut > allowed ? comesOut : 0f, outside, into, into.Length > 0 ? deepest : 0f));
        }
    }
}
