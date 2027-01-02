using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Clothing;
using Asswipe.Client.Managers;
using Asswipe.Client.Systems.Combat;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Clothing;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Clothing;

/// <summary>Lets clothing stop hits: soft parts wherever they cover the skin, and hard parts where the hit crosses their model or the panels of their entity.</summary>
public sealed class ClothingArmorSystem : EntitySystem
{
    [Dependency] private VulkanMeshManager _meshes = default!;
    [Dependency] private ClothBodySystem _bodies = default!;

    private readonly Dictionary<(string, Vector3), HardShape?> _shapes = new();
    private readonly Dictionary<Entity, (int Revision, Dictionary<string, HardModel> Parts)> _models = new();

    public override void Update(float deltaTime) { }

    [Event]
    public void OnHit(Entity<ClothingComponent> clothing, ref WornLayersHitEvent ev)
    {
        var piece = clothing.Owner;
        if (!piece.Has<ArmorPieceComponent>() || !_bodies.TrySkin(ev.Hit.Target, out _, out uint mesh)) return;
        var body = _bodies.Of(mesh);
        var map = SkeletonHierarchy.BoneMap(ev.Hit.Target);
        int first = piece.Get<ArmorPieceComponent>().Panels?.Count ?? 0, index = first;
        int start = ev.Into.Count;

        if (body != null && map.TryGetValue(ev.Hit.Bone, out var bone) && SkeletonHierarchy.IsAlive(bone))
        {
            SkinPoint? under = null;
            foreach (var (name, part) in clothing.Comp.WornSoft)
            {
                int own = index++;
                if (part.Material.Length == 0 || part.ThicknessMm <= 0f) continue;
                under ??= SkinUnder(body, ev.Hit, bone);
                if (!new ClothCut(body, part).Protects(under.Value)) continue;
                float off = body.Fit.SkinGap + MathF.Max(0, clothing.Comp.Layer) * body.Fit.LayerGap + part.Thickness + part.Loose;
                Add(piece, own, name, part.Material, part.ThicknessMm, MathF.Max(0f, (float)(ev.Hit.Point - ev.From).Length - off), ev.Hit.Normal, ev.Into);
            }
        }
        else index += clothing.Comp.WornSoft.Count();

        foreach (var (name, part) in clothing.Comp.WornHard)
        {
            var model = ModelOf(piece, clothing.Comp.Revision, name, part);
            int count = Math.Max(1, model.Panels.Count);
            int own = index;
            index += count;
            var pose = HardPose.Of(part);
            Cross(pose, own, ref ev);
            if (part.Mirror && body != null)
            {
                int mirrorOwn = index;
                index += count;
                Cross(pose.Mirrored(body), mirrorOwn, ref ev);
            }

            void Cross(HardPose at, int slotIndex, ref WornLayersHitEvent hit)
            {
                if (!map.TryGetValue(at.Bone, out var on) || !SkeletonHierarchy.IsAlive(on)) return;
                var (place, turn, size) = at.In(SkeletonHierarchy.ComputeWorldMatrix(on), body);
                if (model.Panels.Count > 0) CrossPanels(piece, slotIndex, model, place, turn, part.Scale * size, hit);
                else CrossModel(piece, slotIndex, name, part, model, place, turn, part.Scale * size, hit);
            }
        }

        // What is worn through no longer counts, as with panels.
        ref var armor = ref piece.Get<ArmorPieceComponent>();
        if (armor.Integrity == null || armor.Integrity.Length < index)
        {
            var grown = Enumerable.Repeat(1f, index).ToArray();
            armor.Integrity?.CopyTo(grown, 0);
            armor.Integrity = grown;
        }
        for (int i = ev.Into.Count - 1; i >= start; i--)
            if (armor.Integrity[ev.Into[i].Panel] <= 0f) ev.Into.RemoveAt(i);
    }

    /// <summary>The place on the body at rest that was hit.</summary>
    private static SkinPoint SkinUnder(ClothBody body, in CharacterRayHit hit, Entity bone)
    {
        var world = SkeletonHierarchy.ComputeWorldMatrix(bone);
        var away = (hit.Point - world.GetTranslation()).ToFloat();
        var turn = BoneColliderMath.ExtractRotation(world);
        float size = HardPose.SizeOf(world, body, hit.Bone);
        var at = body.Rest(hit.Bone).Translation + Vector3.Transform(Vector3.Transform(away, Quaternion.Conjugate(turn)) / size, body.RestTurn(hit.Bone));
        return body.Points.MinBy(p => Vector3.DistanceSquared(p.At, at));
    }

    private static void Add(Entity piece, int index, string name, string material, float thicknessMm, float distance, Vector3 normal, List<ArmorPanelHit> into) =>
        into.Add(new ArmorPanelHit(piece, index, new ArmorPanelDefinition { Name = name, Layers = [new ArmorLayerDefinition { Material = material, ThicknessMm = thicknessMm }] }, distance, normal));

    private static void CrossPanels(Entity piece, int first, HardModel model, Vector3D<double> at, Quaternion turn, Vector3 scale, in WornLayersHitEvent ev)
    {
        for (int i = 0; i < model.Panels.Count; i++)
        {
            var panel = model.Panels[i];
            ArmorPieceSystem.PanelWorld(panel, at, turn, scale, out var center, out var facing, out var size);
            if (!MapMath.RayBox(Vector3.Zero, ev.Direction, (center - ev.From).ToFloat(), facing, new Vector3(size.X, size.Y, panel.ThicknessM) * 0.5f, ev.Reach, out float distance, out _)) continue;
            var face = Vector3.Transform(Vector3.UnitZ, facing);
            ev.Into.Add(new ArmorPanelHit(piece, first + i, panel, distance, Vector3.Dot(face, ev.Direction) <= 0f ? face : -face));
        }
    }

    private void CrossModel(Entity piece, int index, string name, HardPart part, HardModel model, Vector3D<double> at, Quaternion turn, Vector3 scale, in WornLayersHitEvent ev)
    {
        if (part.Material.Length == 0 || part.ThicknessMm <= 0f || scale.X * scale.Y * scale.Z == 0f || ShapeOf(model) is not { } shape) return;
        var back = Quaternion.Conjugate(turn);
        var from = Vector3.Transform((ev.From - at).ToFloat(), back) / scale;
        var along = Vector3.Transform(ev.Direction, back) / scale;
        if (!shape.Hit(from, along, out float distance, out var normal) || distance > ev.Reach) return;
        var rawOut = Vector3.Transform(normal / scale, turn);
        var out_ = rawOut.LengthSquared() > 1e-12f ? Vector3.Normalize(rawOut) : -ev.Direction;
        Add(piece, index, name, part.Material, part.ThicknessMm, distance, Vector3.Dot(out_, ev.Direction) <= 0f ? out_ : -out_, ev.Into);
    }

    private HardModel ModelOf(Entity piece, int revision, string name, HardPart part)
    {
        if (!_models.TryGetValue(piece, out var known) || known.Revision != revision) _models[piece] = known = (revision, new());
        return known.Parts.TryGetValue(name, out var model) ? model : known.Parts[name] = HardModel.Of(part, Proto);
    }

    [Event]
    public void OnDeleted(ref EntityBeforeDeletedEvent ev) => _models.Remove(ev.Entity);

    private HardShape? ShapeOf(HardModel model)
    {
        if (model.Mesh.Length == 0) return null;
        if (_shapes.TryGetValue((model.Mesh, model.MeshOffset), out var known)) return known;
        try { return _shapes[(model.Mesh, model.MeshOffset)] = new HardShape(_meshes.ReadFile(model.Mesh), model.MeshOffset); }
        catch (Exception ex)
        {
            LogError($"'{model.Mesh}' can't stop hits: {ex.Message}");
            return _shapes[(model.Mesh, model.MeshOffset)] = null;
        }
    }
}
