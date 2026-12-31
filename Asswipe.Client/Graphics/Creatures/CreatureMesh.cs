using System.Numerics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.YAML;

namespace Asswipe.Client.Graphics.Creatures;

/// <summary>Puts the parts of a creature together into one mesh with one skeleton and one UV map (<see cref="PartJoin"/>, <see cref="UvAreas"/>).</summary>
public sealed class CreatureMesh
{
    /// <summary>What a mesh path starts with when it names a creature instead of a file.</summary>
    public const string Prefix = "creature:";
    /// <summary>Share of the map between two areas: three pixels of the damage map.</summary>
    private const float Gap = 3f / BodyDamageTextures.Size;

    private readonly PartSkin _start;
    private PartSkin _skin;
    private readonly AssimpSkeletonData _skeleton;
    private readonly List<string> _names;
    private readonly List<Matrix4x4> _inverseBinds;
    private readonly List<BoneSource> _sources;
    /// <summary>The joint whose skin is in each UV area: -1 the body, null new skin between two parts.</summary>
    private readonly List<int?> _areaOf = [-1];
    private int _areas = 1;
    /// <summary>All skin is still in its own place on one UV map.</summary>
    private bool _oneMap = true;

    private CreatureMesh(string id, MeshData body)
    {
        if (body.Skeleton is not { } bones) throw new InvalidOperationException("The body has no skeleton.");
        _skin = _start = PartSkin.From(body.Vertices, body.Indices, 0);
        _names = bones.BoneNames.ToList();
        _inverseBinds = _names.Select(n => bones.BoneInfo[n].InvBindPose).ToList();
        _skeleton = new AssimpSkeletonData { RootNode = Copy(bones.RootNode, m => m, n => n) };
        _sources = _names.Select(n => new BoneSource(-1, id, n, false)).ToList();
    }

    /// <summary>The creature that a mesh path names, or null for a file.</summary>
    public static string? IdIn(string path) => path.StartsWith(Prefix, StringComparison.Ordinal) ? path[Prefix.Length..] : null;

    /// <param name="read">Reads the model of a part that isn't clay.</param>
    public static MeshData Build(string id, PrototypeManager protos, Func<string, MeshData> read)
    {
        var creature = protos.TryIndex<CreaturePrototype>(id) ?? throw new InvalidOperationException($"There is no creature '{id}'.");
        return Build(creature, protos, read, out _);
    }

    public static MeshData Build(CreaturePrototype creature, PrototypeManager protos, Func<string, MeshData> read, out BoneSource[] sources) =>
        Build(creature, (part, shape) => PartOf(part, shape, protos, read), out sources);

    public static MeshData PartOf(string id, List<ClayBall> shape, PrototypeManager protos, Func<string, MeshData> read)
    {
        var proto = protos.TryIndex<CreaturePartPrototype>(id) ?? throw new InvalidOperationException($"There is no creature part '{id}'.");
        return proto.Mesh.Length > 0 ? read(proto.Mesh) : ClayMesh.Build(proto, shape);
    }

    /// <param name="sources">For each bone, where it came from.</param>
    /// <param name="problems">Gets what is wrong with a joint, which is then left out. Without it a bad joint throws.</param>
    public static MeshData Build(CreaturePrototype creature, Func<string, List<ClayBall>, MeshData> partOf, out BoneSource[] sources, IDictionary<int, string>? problems = null)
    {
        var made = new CreatureMesh(creature.Body.Id ?? string.Empty, partOf(creature.Body.Id ?? string.Empty, creature.Shape));
        for (int i = 0; i < creature.Parts.Count; i++)
        {
            int at = i;
            var joint = creature.Parts[i];
            try
            {
                var part = partOf(joint.Part.Id ?? string.Empty, joint.Shape);
                if (joint.Fits)
                {
                    if (!InPlace(joint)) throw new InvalidOperationException("It was cut to fit where it is, and can't go elsewhere.");
                    made.Sew(part, joint.Bone, n => new BoneSource(at, joint.Part.Id!, n, false));
                    if (!joint.Mirror) continue;
                    made.Sew(Mirrored(part), OtherSide(joint.Bone), n => new BoneSource(at, joint.Part.Id!, OtherSide(n), true));
                    made._oneMap = false; // both sides are in the same place on it
                    continue;
                }
                var place = made.PlaceOf(joint);
                made.Put(part, joint.Bone, place, joint.Blend, n => new BoneSource(at, joint.Part.Id!, n, false));
                if (joint.Mirror) made.Put(Mirrored(part), OtherSide(joint.Bone), Flip(place), joint.Blend, n => new BoneSource(at, joint.Part.Id!, OtherSide(n), true));
            }
            catch (InvalidOperationException ex)
            {
                if (problems == null) throw new InvalidOperationException($"Part '{joint.Part.Id}' on '{joint.Bone}': {ex.Message}", ex);
                problems[i] = ex.Message;
            }
        }
        sources = made._sources.ToArray();
        return made.Finish(creature);
    }

    /// <summary>The name of the same bone on the other side, or the same name for one in the middle.</summary>
    public static string OtherSide(string bone) =>
        bone.EndsWith(".L", StringComparison.Ordinal) ? bone[..^1] + 'R' : bone.EndsWith(".R", StringComparison.Ordinal) ? bone[..^1] + 'L' : bone;

    private static readonly Matrix4x4 Across = Matrix4x4.CreateScale(-1f, 1f, 1f);

    private static Matrix4x4 Flip(Matrix4x4 m) => Across * m * Across;

    private static MeshData Mirrored(MeshData part)
    {
        var bones = part.Skeleton ?? throw new InvalidOperationException("It has no skeleton.");
        var vertices = part.Vertices.ToArray();
        for (int i = 0; i < vertices.Length; i++)
        {
            vertices[i].Position.X *= -1f;
            vertices[i].Normal.X *= -1f;
        }
        var indices = part.Indices.ToArray();
        for (int i = 0; i + 2 < indices.Length; i += 3) (indices[i + 1], indices[i + 2]) = (indices[i + 2], indices[i + 1]);
        return new MeshData(vertices, indices, new AssimpSkeletonData
        {
            BoneCount = bones.BoneCount,
            BoneNames = bones.BoneNames.Select(OtherSide).ToArray(),
            BoneInfo = bones.BoneInfo.ToDictionary(b => OtherSide(b.Key), b => (b.Value.Index, Flip(b.Value.InvBindPose))),
            RootNode = Copy(bones.RootNode, Flip, OtherSide),
        });
    }

    /// <summary>From a part's own space to the creature's.</summary>
    private Matrix4x4 PlaceOf(CreatureJoint joint)
    {
        var turn = joint.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(joint.Rotation) : Quaternion.Identity;
        return Matrix4x4.CreateScale(joint.Scale) * Matrix4x4.CreateFromQuaternion(turn) * Matrix4x4.CreateTranslation(joint.Offset) * BoneAt(joint.Bone);
    }

    private Matrix4x4 BoneAt(string bone)
    {
        int slot = _names.IndexOf(bone);
        if (slot < 0) throw new InvalidOperationException($"There is no bone '{bone}'.");
        return Matrix4x4.Invert(_inverseBinds[slot], out var at) ? at : throw new InvalidOperationException($"The bone '{bone}' has no place.");
    }

    private void Put(MeshData part, string bone, Matrix4x4 place, float blend, Func<string, BoneSource> source)
    {
        var bones = part.Skeleton ?? throw new InvalidOperationException("It has no skeleton.");
        var on = Find(_skeleton.RootNode, bone) ?? throw new InvalidOperationException($"There is no bone '{bone}'.");
        if (!Matrix4x4.Invert(place, out var back) || !Matrix4x4.Invert(BoneAt(bone), out var toBone)) throw new InvalidOperationException("It has no size.");

        var skin = PartSkin.From(part.Vertices, part.Indices, _areas);
        for (int i = 0; i < skin.Points.Count; i++)
        {
            skin.Points[i] = Vector3.Transform(skin.Points[i], place);
            skin.Bones[i] = skin.Bones[i].From((uint)_names.Count);
        }
        for (int i = 0; i < skin.Corners.Count; i++)
        {
            var c = skin.Corners[i];
            skin.Corners[i] = c with { Normal = Vector3.Normalize(Vector3.TransformNormal(c.Normal, place)) };
        }
        _skin = PartJoin.Join(_skin, skin, blend, _areas + 1);
        _oneMap = false;
        _areas += 2;
        _areaOf.AddRange([source(string.Empty).Joint, null]);

        // The part's bones hang from the bone it is on. A name that is taken gets a number.
        var names = new Dictionary<string, string>();
        foreach (string name in bones.BoneNames) names[name] = Free(name, names.Values);
        var root = Copy(bones.RootNode, m => m, n => names.GetValueOrDefault(n, n));
        root.Transformation = place * toBone;
        if (!bones.BoneInfo.ContainsKey(bones.RootNode.Name)) root.Name = $"{bone} joint {_areas}";
        on.Children.Add(root);
        foreach (string name in bones.BoneNames)
        {
            _names.Add(names[name]);
            _sources.Add(source(name));
            _inverseBinds.Add(back * bones.BoneInfo[name].InvBindPose);
        }
    }

    private static bool InPlace(CreatureJoint joint) =>
        joint.Offset == Vector3.Zero && joint.Scale == 1f && (joint.Rotation.LengthSquared() < 1e-8f || MathF.Abs(Quaternion.Normalize(joint.Rotation).W) > 0.999999f);

    /// <summary>Puts on a part that was cut to fit (<see cref="CreatureJoint.Fits"/>).</summary>
    private void Sew(MeshData part, string bone, Func<string, BoneSource> source)
    {
        var bones = part.Skeleton ?? throw new InvalidOperationException("It has no skeleton.");
        if (!_names.Contains(bone)) throw new InvalidOperationException($"There is no bone '{bone}'.");

        // Its new bones go after those that are there.
        var slots = new uint[bones.BoneNames.Length];
        var fresh = new List<string>();
        for (int i = 0; i < slots.Length; i++)
        {
            int known = _names.IndexOf(bones.BoneNames[i]);
            slots[i] = (uint)(known >= 0 ? known : _names.Count + fresh.Count);
            if (known < 0) fresh.Add(bones.BoneNames[i]);
        }
        var skin = PartSkin.From(part.Vertices, part.Indices, _areas);
        for (int i = 0; i < skin.Bones.Count; i++) skin.Bones[i] = skin.Bones[i].To(slots);

        var sewn = new PartSkin();
        sewn.Points.AddRange(_skin.Points);
        sewn.Bones.AddRange(_skin.Bones);
        sewn.Corners.AddRange(_skin.Corners);
        if (!sewn.Sew(skin)) throw new InvalidOperationException("Its edge is not the edge of the body.");
        _skin = sewn;
        _areas++;
        _areaOf.Add(source(string.Empty).Joint);

        Graft(_skeleton.RootNode, bones.RootNode);
        foreach (string name in fresh)
        {
            _names.Add(name);
            _sources.Add(source(name));
            _inverseBinds.Add(bones.BoneInfo[name].InvBindPose);
        }
    }

    /// <summary>Adds what a skeleton has more than another that is the same otherwise.</summary>
    private static void Graft(AssimpNodeData onto, AssimpNodeData from)
    {
        foreach (var child in from.Children)
        {
            if (onto.Children.Find(c => c.Name == child.Name) is { } same) Graft(same, child);
            else onto.Children.Add(Copy(child, m => m, n => n));
        }
    }

    private string Free(string name, IEnumerable<string> also)
    {
        if (!_names.Contains(name) && !also.Contains(name)) return name;
        // The side stays last, where it is looked for.
        string side = name.EndsWith(".L", StringComparison.Ordinal) || name.EndsWith(".R", StringComparison.Ordinal) ? name[^2..] : string.Empty;
        for (int n = 2; ; n++)
        {
            string next = $"{name[..^side.Length]}_{n}{side}";
            if (!_names.Contains(next) && !also.Contains(next)) return next;
        }
    }

    private static AssimpNodeData? Find(AssimpNodeData node, string name)
    {
        if (node.Name == name) return node;
        foreach (var child in node.Children) if (Find(child, name) is { } found) return found;
        return null;
    }

    private static AssimpNodeData Copy(AssimpNodeData node, Func<Matrix4x4, Matrix4x4> move, Func<string, string> name) => new()
    {
        Name = name(node.Name), Transformation = move(node.Transformation), Children = node.Children.Select(c => Copy(c, move, name)).ToList(),
    };

    private MeshData Finish(CreaturePrototype creature)
    {
        CreaturePaint? body = creature.Paint ?? (creature.Parts.Any(p => p.Paint != null) ? new CreaturePaint() : null);
        CreaturePaint PaintOf(int joint) => (joint < 0 ? null : creature.Parts[joint].Paint) ?? body!;
        var patterns = _areaOf.Select(joint => body == null ? 0f : joint is { } j ? PaintCode.Of(PaintOf(j)) : PaintCode.Plain).ToArray();
        if (_skin != _start && !_oneMap) UvAreas.Pack(_skin, _areas, Gap);
        var known = new Dictionary<PartCorner, uint>();
        var vertices = new List<Vertex>();
        var indices = new uint[_skin.Corners.Count];
        for (int i = 0; i < indices.Length; i++)
        {
            var c = _skin.Corners[i];
            if (!known.TryGetValue(c, out indices[i]))
            {
                known[c] = indices[i] = (uint)vertices.Count;
                var bones = _skin.Bones[c.Point];
                vertices.Add(new Vertex { Position = _skin.Points[c.Point], Normal = c.Normal, 
                    Color = body == null ? Vector4.One : PaintCode.At(bones, b => (_sources[b].Joint, PaintOf(_sources[b].Joint))),
                    UV0 = c.Uv, UV1 = body == null ? c.Slot : c.Slot with { Y = patterns[c.Area] }, UV2 = c.Detail, BoneIndices = bones.Bones, BoneWeights = bones.Weights });
            }
        }
        _skeleton.BoneCount = (uint)_names.Count;
        _skeleton.BoneNames = _names.ToArray();
        for (int i = 0; i < _names.Count; i++) _skeleton.BoneInfo[_names[i]] = ((uint)i, _inverseBinds[i]);
        return new MeshData(vertices.ToArray(), indices, _skeleton);
    }
}
