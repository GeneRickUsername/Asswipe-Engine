using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Components;
using Asswipe.Client.Graphics.Clothing;
using Asswipe.Client.Managers;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Clothing;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Clothing;

/// <summary>
/// Shows clothing (<see cref="ClothingComponent"/>). Worn, its soft parts are cut from the wearer's own body and move with its bones, and its hard parts ride
/// on theirs. Lying about, it is spread flat with its hard parts on it.
/// </summary>
public sealed class ClothingSystem : EntitySystem
{
    [Dependency] private VulkanMeshManager _meshes = default!;
    [Dependency] private ClothBodySystem _bodies = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    /// <summary>After the bones are worked out for the frame (SkinningPaletteSystem, 100).</summary>
    public override int Order => 106;

    private static readonly QueryDescription Clothes = new QueryDescription().WithAll<ClothingComponent, TransformComponent>();

    private sealed class Shown
    {
        public Entity Wearer, Skin;
        public uint SkinMesh;
        public int Revision;
        public ClothBody? Body;
        public readonly List<(Entity Visual, uint Mesh)> Soft = new();
        public readonly List<(HardPose Pose, Vector3 Scale, Entity Visual, uint Mesh)> Hard = new();
    }

    private readonly Dictionary<Entity, Shown> _shown = new();
    private readonly List<Entity> _list = new();
    private readonly List<Entity> _gone = new();

    public override void Update(float deltaTime)
    {
        _list.Clear();
        Core.World.Query(in Clothes, (Entity e) => _list.Add(e));
        foreach (var e in _list) Show(e);
        if (_shown.Count > 0)
        {
            _gone.Clear();
            foreach (var e in _shown.Keys)
                if (!SkeletonHierarchy.IsAlive(e) || !e.Has<ClothingComponent>()) _gone.Add(e);
            foreach (var gone in _gone) Drop(gone);
        }
    }

    [Event]
    public void OnEntityBeforeDeleted(ref EntityBeforeDeletedEvent ev) => Drop(ev.Entity);

    /// <summary>The visible entities of a piece of clothing, soft ones first.</summary>
    public IReadOnlyList<Entity> VisualsOf(Entity clothing) =>
        _shown.TryGetValue(clothing, out var shown) ? [.. shown.Soft.Select(s => s.Visual), .. shown.Hard.Select(h => h.Visual)] : [];

    private void Show(Entity e)
    {
        var wearer = e.Has<ArmorPieceComponent>() ? e.Get<ArmorPieceComponent>().Wearer : Entity.Null;
        if (!SkeletonHierarchy.IsAlive(wearer)) wearer = Entity.Null;
        if (wearer == Entity.Null && (e.Has<StoredMeshComponent>() || e.Has<CarriedUnseenComponent>()))
        {
            Drop(e);
            return;
        }

        Entity skin = Entity.Null;
        uint mesh = 0;
        // Its body may not be loaded yet.
        if (wearer != Entity.Null && !_bodies.TrySkin(wearer, out skin, out mesh)) { Drop(e); return; }

        int revision = e.Get<ClothingComponent>().Revision;
        if (!_shown.TryGetValue(e, out var shown) || shown.Wearer != wearer || shown.Skin != skin || shown.SkinMesh != mesh || shown.Revision != revision)
        {
            // The new ones are made first: what both have then isn't thrown away and made again.
            var old = shown;
            _shown[e] = shown = Make(e.Get<ClothingComponent>(), wearer, skin, mesh, revision);
            if (old != null) Despawn(old);
        }
        if (wearer == Entity.Null) LieDown(e, shown);
        else Wear(e, shown);
    }

    private Shown Make(in ClothingComponent clothing, Entity wearer, Entity skin, uint mesh, int revision)
    {
        bool worn = wearer != Entity.Null;
        var shown = new Shown { Wearer = wearer, Skin = skin, SkinMesh = mesh, Revision = revision, Body = worn ? _bodies.Of(mesh) : _bodies.Nobody() };
        if (shown.Body is { } body)
            foreach (var (name, part) in clothing.WornSoft)
            {
                string key = $"cloth:{_bodies.KeyOf(body)}:{ClothKey.Of(part, clothing.Layer)}{(worn ? "" : ":flat")}";
                int layer = clothing.Layer;
                uint made;
                try
                {
                    made = _bodies.MeshOf(key, () =>
                    {
                        var cloth = ClothMesh.Build(body, part, layer);
                        return worn ? cloth : ClothMesh.Folded(body, cloth);
                    });
                }
                catch (Exception ex)
                {
                    LogError($"The soft part '{name}' can't be made: {ex.Message}");
                    continue;
                }
                if (made == 0) continue;
                var visual = Spawn(made, [HardModel.Paint(part.Surface, part.Color, part.Accent, part.Dirt)], Vector3.One);
                if (worn)
                {
                    visual.Add(skin.Get<SkinnedMeshComponent>() with { BoneMatrixOffset = 0 });
                    visual.Add(new WornClothComponent { Skin = skin });
                }
                shown.Soft.Add((visual, made));
            }

        foreach (var (name, part) in clothing.WornHard)
        {
            var model = HardModel.Of(part, Proto);
            if (model.Mesh.Length == 0) continue;
            var pose = HardPose.Of(part);
            foreach (var place in part.Mirror && shown.Body != null ? new[] { pose, pose.Mirrored(shown.Body) } : [pose])
            {
                uint made;
                try { made = _meshes.GetOrLoadMesh(model.Mesh, model.MeshOffset); }
                catch (Exception ex)
                {
                    LogError($"The hard part '{name}' can't be loaded: {ex.Message}");
                    break;
                }
                shown.Hard.Add((place, part.Scale, Spawn(made, model.Slots ?? [], part.Scale), made));
            }
        }
        return shown;
    }

    private Entity Spawn(uint mesh, List<MaterialSlot> slots, Vector3 scale)
    {
        var visual = Core.World.Create(new TransformComponent { Rotation = Quaternion.Identity, Scale = scale }, new RenderMeshComponent { MeshId = mesh });
        if (slots.Count > 0) visual.Add(new MaterialComponent { Slots = slots });
        return visual;
    }

    private void Wear(Entity clothing, Shown shown)
    {
        if (!SkeletonHierarchy.IsAlive(shown.Skin)) return;
        var skin = shown.Skin.Get<TransformComponent>();
        var bones = shown.Skin.Get<SkinnedMeshComponent>();
        if (shown.Soft.Count > 0) skin.WorldMatrix = SkeletonHierarchy.ComputeWorldMatrix(shown.Skin);
        float[]? integrity = clothing.Has<ArmorPieceComponent>() ? clothing.Get<ArmorPieceComponent>().Integrity : null;
        int panelBase = clothing.Has<ArmorPieceComponent>() ? (clothing.Get<ArmorPieceComponent>().Panels?.Count ?? 0) : 0;
        for (int i = 0; i < shown.Soft.Count; i++)
        {
            var visual = shown.Soft[i].Visual;
            if (!SkeletonHierarchy.IsAlive(visual)) continue;
            visual.Get<TransformComponent>() = skin;
            ref var own = ref visual.Get<SkinnedMeshComponent>();
            (own.FinalBoneMatrices, own.PaletteValid) = (bones.FinalBoneMatrices, bones.PaletteValid);
            // Sync combat armor integrity wear onto the cloth/mail MaterialSlot so heavy damage tears real holes open!
            if (integrity != null && panelBase + i < integrity.Length && visual.Has<MaterialComponent>() && visual.Get<MaterialComponent>().Slots is { Count: > 0 } slots)
            {
                float dmg = Math.Clamp(1f - integrity[panelBase + i], 0f, 1f);
                var s0 = slots[0];
                if (MathF.Abs(s0.Damage - dmg) > 0.005f) slots[0] = s0 with { Damage = dmg };
            }
        }
        if (shown.Hard.Count == 0) return;
        var map = SkeletonHierarchy.BoneMap(shown.Wearer);
        foreach (var (pose, scale, visual, _) in shown.Hard)
        {
            if (!SkeletonHierarchy.IsAlive(visual) || !map.TryGetValue(pose.Bone, out var bone) || !SkeletonHierarchy.IsAlive(bone)) continue;
            var (at, turn, size) = pose.In(SkeletonHierarchy.ComputeWorldMatrix(bone), shown.Body);
            Put(visual, at, turn, scale * size);
        }
    }

    private void LieDown(Entity e, Shown shown)
    {
        var world = SkeletonHierarchy.ComputeWorldMatrix(e);
        var at = world.GetTranslation();
        var turn = BoneColliderMath.ExtractRotation(world);
        foreach (var (visual, _) in shown.Soft)
            if (SkeletonHierarchy.IsAlive(visual)) Put(visual, at, turn, Vector3.One);

        // Hard parts lie among themselves as they are worn. Upright if there is nothing soft, and else on their backs on top of it.
        if (shown.Hard.Count == 0 || shown.Body is not { } body) return;
        bool flat = shown.Soft.Count > 0;
        var middle = Vector3.Zero;
        foreach (var hard in shown.Hard) middle += hard.Pose.Resting(body).At / shown.Hard.Count;
        var back = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2f);
        foreach (var (pose, scale, visual, _) in shown.Hard)
        {
            if (!SkeletonHierarchy.IsAlive(visual)) continue;
            var (rest, rested) = pose.Resting(body);
            var local = rest - middle;
            if (flat) (local, rested) = (Vector3.Transform(local, back) + Vector3.UnitY * 0.08f, Quaternion.Normalize(back * rested));
            Put(visual, at + Vector3.Transform(local, turn).ToDouble(), Quaternion.Normalize(turn * rested), scale);
        }
    }

    private static void Put(Entity visual, Vector3D<double> at, Quaternion turn, Vector3 scale)
    {
        ref var t = ref visual.Get<TransformComponent>();
        (t.Position, t.Rotation, t.Scale) = (at, turn, scale);
        t.WorldMatrix = t.LocalMatrix;
    }

    private void Drop(Entity e)
    {
        if (_shown.Remove(e, out var shown)) Despawn(shown);
    }

    private void Despawn(Shown shown)
    {
        foreach (var (visual, mesh) in shown.Soft) Remove(visual, mesh);
        foreach (var (_, _, visual, mesh) in shown.Hard) Remove(visual, mesh);

        void Remove(Entity visual, uint mesh)
        {
            if (SkeletonHierarchy.IsAlive(visual)) DespawnEntity(visual);
            _meshes.UnloadMesh(mesh);
        }
    }
}
