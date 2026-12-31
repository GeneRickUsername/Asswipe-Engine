using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Extensions;
using Silk.NET.Maths;

namespace Asswipe.Shared.Engine;

/// <summary>
/// Helpers for skeletons that are assembled purely from the entity hierarchy (<see cref="ParentComponent"/> /
/// <see cref="ChildrenComponent"/>). Everything that needs "the bones of this rig" (skinning, animation, IK, gait)
/// walks the hierarchy through here instead of trusting a flat array, so re-parented, despawned or rebuilt bones are
/// picked up without stale caches.
/// </summary>
public static class SkeletonHierarchy
{
    /// <summary>Guard against cycles or runaway hierarchies.</summary>
    public const int MaxDepth = 256;

    // Reused by every walk, which happen many times a frame.
    [ThreadStatic] private static HashSet<Entity>? _visited;
    [ThreadStatic] private static Stack<(Entity Entity, int Depth)>? _walk;
    [ThreadStatic] private static List<Entity>? _mapped;
    [ThreadStatic] private static Stack<(Entity Entity, Matrix4X4<double> ParentWorld, int Depth, bool IsHeld)>? _spread;

    /// <summary>
    /// Depth-first, pre-order walk of <paramref name="root"/>'s subtree (parents always before their children, siblings in
    /// <see cref="ChildrenComponent"/> order). <paramref name="root"/> itself is included when <paramref name="includeRoot"/>.
    /// Dead entities and cycles are skipped.
    /// </summary>
    public static void CollectSubtree(Entity root, List<Entity> output, bool includeRoot = true, bool bonesOnly = false)
    {
        if (!IsAlive(root)) return;

        var visited = _visited ??= new HashSet<Entity>();
        var stack = _walk ??= new Stack<(Entity Entity, int Depth)>();
        visited.Clear();
        stack.Clear();
        stack.Push((root, 0));

        while (stack.Count > 0)
        {
            var (entity, depth) = stack.Pop();
            if (!IsAlive(entity) || !visited.Add(entity) || depth > MaxDepth)
                continue;

            // A carried skinned item owns its own bone indices and names.
            if (bonesOnly && entity != root && entity.Has<SkeletonComponent>()) continue;
            bool emit = (includeRoot || entity != root) && (!bonesOnly || entity.Has<BoneComponent>());
            if (emit) output.Add(entity);

            if (!entity.Has<ChildrenComponent>()) continue;
            var children = entity.Get<ChildrenComponent>().Entities;
            if (children == null) continue;

            // Push in reverse so the first child is visited first.
            for (int i = children.Count - 1; i >= 0; i--)
                stack.Push((children[i], depth + 1));
        }
    }

    /// <summary>
    /// Fills <paramref name="map"/> with bone name -> bone entity for every <see cref="BoneComponent"/> under
    /// <paramref name="root"/>. The first bone in hierarchy order wins on duplicate names; the count of duplicates is returned.
    /// </summary>
    public static int BuildBoneNameMap(Entity root, Dictionary<string, Entity> map)
    {
        map.Clear();
        var bones = _mapped ??= new List<Entity>();
        bones.Clear();
        CollectSubtree(root, bones, includeRoot: true, bonesOnly: true);

        int duplicates = 0;
        foreach (var bone in bones)
        {
            string name = bone.Get<BoneComponent>().BoneName;
            if (string.IsNullOrEmpty(name)) continue;
            if (!map.TryAdd(name, bone)) duplicates++;
        }

        return duplicates;
    }

    private sealed class CachedBoneMap
    {
        public Entity SkeletonRoot;
        public long ValidatedFrame = -1;
        public readonly Dictionary<string, Entity> Bones = new(StringComparer.Ordinal);
    }

    private static readonly Dictionary<Entity, CachedBoneMap> BoneMaps = new();

    /// <summary>Monotonic frame counter advanced once per frame so <see cref="BoneMap"/> validates liveness at most once per rig per frame.</summary>
    public static long FrameStamp { get; private set; }
    public static void AdvanceFrame() => FrameStamp++;

    public static void InvalidateBoneMap(Entity rig) => BoneMaps.Remove(rig);

    /// <summary>
    /// Bone name -> bone entity for <paramref name="rig"/> (as <see cref="BuildBoneNameMap"/>), cached per rig and shared by
    /// every caller, so pose layers no longer walk the whole hierarchy (with its allocations) for each lookup. Rebuilt when
    /// the rig's <see cref="SkeletonComponent.RootBone"/> changes, when any cached bone has died (checked once per frame), and while the map is empty.
    /// Treat the result as read-only.
    /// </summary>
    public static Dictionary<string, Entity> BoneMap(Entity rig)
    {
        Entity skeletonRoot = IsAlive(rig) && rig.Has<SkeletonComponent>() ? rig.Get<SkeletonComponent>().RootBone : Entity.Null;
        if (BoneMaps.TryGetValue(rig, out var cached) && cached.SkeletonRoot == skeletonRoot && cached.Bones.Count > 0)
        {
            if (FrameStamp > 0 && cached.ValidatedFrame == FrameStamp)
                return cached.Bones;
            if (AllAlive(cached.Bones))
            {
                cached.ValidatedFrame = FrameStamp;
                return cached.Bones;
            }
        }

        if (cached == null)
        {
            if (BoneMaps.Count > 4096) PurgeDeadBoneMaps();
            cached = new CachedBoneMap();
            BoneMaps[rig] = cached;
        }
        cached.SkeletonRoot = skeletonRoot;
        cached.ValidatedFrame = FrameStamp;
        BuildBoneNameMap(rig, cached.Bones);
        return cached.Bones;
    }

    /// <summary>Whether every bone of a map still exists.</summary>
    public static bool AllAlive(Dictionary<string, Entity> bones)
    {
        foreach (var bone in bones.Values)
            if (!IsAlive(bone)) return false;
        return true;
    }

    private static void PurgeDeadBoneMaps()
    {
        var dead = new List<Entity>();
        foreach (var rig in BoneMaps.Keys)
            if (!IsAlive(rig)) dead.Add(rig);
        foreach (var rig in dead) BoneMaps.Remove(rig);
        if (BoneMaps.Count > 8192) BoneMaps.Clear();
    }

    /// <summary>
    /// Rebuilds <see cref="SkeletonComponent.BoneEntities"/> (palette slot -> entity) from the hierarchy under
    /// <see cref="SkeletonComponent.RootBone"/>. Returns the number of slots that have a live bone.
    /// Bones whose index is out of range or already taken are ignored (and counted in <paramref name="conflicts"/>).
    /// </summary>
    public static int RebuildBoneTable(ref SkeletonComponent skeleton, out int conflicts)
    {
        conflicts = 0;
        int count = skeleton.BoneCount;
        if (skeleton.BoneEntities == null || skeleton.BoneEntities.Length != count)
            skeleton.BoneEntities = new Entity[count];

        // default(Entity) is a valid id (0), not Entity.Null, so empty slots must be filled explicitly.
        Array.Fill(skeleton.BoneEntities, Entity.Null);

        var bones = new List<Entity>();
        CollectSubtree(skeleton.RootBone, bones, includeRoot: true, bonesOnly: true);

        int assigned = 0;
        foreach (var bone in bones)
        {
            uint index = bone.Get<BoneComponent>().BoneIndex;
            if (index >= (uint)count || skeleton.BoneEntities[index] != Entity.Null)
            {
                conflicts++;
                continue;
            }

            skeleton.BoneEntities[index] = bone;
            assigned++;
        }

        return assigned;
    }

    /// <summary>Returns the live parent of <paramref name="entity"/>, if any.</summary>
    public static bool TryGetParent(Entity entity, out Entity parent)
    {
        parent = Entity.Null;
        if (!IsAlive(entity) || !entity.Has<ParentComponent>()) return false;

        parent = entity.Get<ParentComponent>().Parent;
        return IsAlive(parent) && parent != entity;
    }

    /// <summary>
    /// World matrix computed fresh from the local transforms of <paramref name="entity"/> and all its ancestors, so it is
    /// correct even when <see cref="TransformComponent.WorldMatrix"/> has not been propagated yet this frame.
    /// </summary>
    public static Matrix4X4<double> ComputeWorldMatrix(Entity entity) => ComputeMatrixRelativeTo(entity, Entity.Null);

    /// <summary>
    /// Product of local matrices from <paramref name="entity"/> up to, but excluding, <paramref name="ancestor"/>
    /// (row-vector order: <c>local(entity) * local(parent) * ...</c>). With <see cref="Entity.Null"/> this is the world matrix.
    /// </summary>
    public static Matrix4X4<double> ComputeMatrixRelativeTo(Entity entity, Entity ancestor)
    {
        Matrix4X4<double> result = Matrix4X4<double>.Identity;
        Entity current = entity;

        for (int depth = 0; depth <= MaxDepth && IsAlive(current) && current != ancestor; depth++)
        {
            if (current.Has<TransformComponent>())
                result = FastMatrix.Multiply(result, current.Get<TransformComponent>().LocalMatrix);

            if (!TryGetParent(current, out Entity parent)) break;
            if (IsHeldBy(current, parent))
                return FastMatrix.Multiply(result, WithoutScale(ComputeMatrixRelativeTo(parent, ancestor)));
            current = parent;
        }

        return result;
    }

    /// <summary>
    /// Writes <see cref="TransformComponent.WorldMatrix"/> for <paramref name="root"/> and its whole subtree, given the
    /// parent's world matrix. Used after IK so the rest of the frame (render, debug draws) sees the solved pose immediately.
    /// </summary>
    public static void PropagateWorldMatrices(Entity root, in Matrix4X4<double> parentWorld) => PropagateWorldMatrices(root, parentWorld, null);

    /// <summary>Sets an entity's local transform, given its parent's new world matrix.</summary>
    public delegate void LocalPoser(Entity entity, in Matrix4X4<double> parentWorld, ref TransformComponent transform);

    /// <summary>As above; <paramref name="pose"/> may change each entity's local transform just before its world matrix is written.</summary>
    public static void PropagateWorldMatrices(Entity root, in Matrix4X4<double> parentWorld, LocalPoser? pose)
    {
        if (!IsAlive(root)) return;

        // Taken while in use: a poser may move another rig.
        var stack = _spread ?? new Stack<(Entity Entity, Matrix4X4<double> ParentWorld, int Depth, bool IsHeld)>();
        _spread = null;
        stack.Clear();
        bool rootHeld = TryGetParent(root, out Entity rootHolder) && IsHeldBy(root, rootHolder);
        stack.Push((root, parentWorld, 0, rootHeld));

        while (stack.Count > 0)
        {
            var (entity, parent, depth, isHeld) = stack.Pop();
            if (!IsAlive(entity) || depth > MaxDepth) continue;

            Matrix4X4<double> world = parent;
            if (entity.Has<TransformComponent>())
            {
                ref var transform = ref entity.Get<TransformComponent>();
                if (isHeld) parent = WithoutScale(parent);
                pose?.Invoke(entity, parent, ref transform);
                world = FastMatrix.Multiply(transform.LocalMatrix, parent);
                transform.WorldMatrix = world;
            }

            if (!entity.Has<ChildrenComponent>()) continue;
            var children = entity.Get<ChildrenComponent>().Entities;
            if (children == null || children.Count == 0) continue;

            // Check HandComponent once per parent instead of calling TryGetParent + IsHeldBy on every bone!
            Entity held = entity.Has<HandComponent>() ? entity.Get<HandComponent>().Held : Entity.Null;
            for (int i = children.Count - 1; i >= 0; i--)
            {
                var child = children[i];
                stack.Push((child, world, depth + 1, held != Entity.Null && child == held));
            }
        }
        _spread = stack;
    }

    private static bool IsHeldBy(Entity item, Entity hand) =>
        IsAlive(hand) && hand.Has<HandComponent>() && hand.Get<HandComponent>().Held == item;

    /// <summary>
    /// A held item follows its hand's position and rotation but keeps its own size: the hand is a skeleton bone, and an
    /// imported rig can carry a large scale there (character.fbx's armature is 33x).
    /// </summary>
    private static Matrix4X4<double> WithoutScale(Matrix4X4<double> m)
    {
        static Vector3D<double> Unit(double x, double y, double z)
        {
            var axis = new Vector3D<double>(x, y, z);
            double length = axis.Length;
            return length > 1e-12 ? axis / length : axis;
        }

        var x = Unit(m.M11, m.M12, m.M13);
        var y = Unit(m.M21, m.M22, m.M23);
        var z = Unit(m.M31, m.M32, m.M33);
        (m.M11, m.M12, m.M13) = (x.X, x.Y, x.Z);
        (m.M21, m.M22, m.M23) = (y.X, y.Y, y.Z);
        (m.M31, m.M32, m.M33) = (z.X, z.Y, z.Z);
        return m;
    }

    public static bool IsAlive(Entity entity) => entity != Entity.Null && entity.IsAlive();

    public static bool IsFinite(in Matrix4x4 m) =>
        float.IsFinite(m.M11) && float.IsFinite(m.M12) && float.IsFinite(m.M13) && float.IsFinite(m.M14) &&
        float.IsFinite(m.M21) && float.IsFinite(m.M22) && float.IsFinite(m.M23) && float.IsFinite(m.M24) &&
        float.IsFinite(m.M31) && float.IsFinite(m.M32) && float.IsFinite(m.M33) && float.IsFinite(m.M34) &&
        float.IsFinite(m.M41) && float.IsFinite(m.M42) && float.IsFinite(m.M43) && float.IsFinite(m.M44);

    public static bool IsFinite(in Matrix4X4<double> m) =>
        double.IsFinite(m.M11) && double.IsFinite(m.M12) && double.IsFinite(m.M13) && double.IsFinite(m.M14) &&
        double.IsFinite(m.M21) && double.IsFinite(m.M22) && double.IsFinite(m.M23) && double.IsFinite(m.M24) &&
        double.IsFinite(m.M31) && double.IsFinite(m.M32) && double.IsFinite(m.M33) && double.IsFinite(m.M34) &&
        double.IsFinite(m.M41) && double.IsFinite(m.M42) && double.IsFinite(m.M43) && double.IsFinite(m.M44);
}
