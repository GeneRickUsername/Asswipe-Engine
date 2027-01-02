using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Managers;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Craft;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Craft;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.Craft;

/// <summary>Draws the lids of stamped hatches and doors in the shape and the paint of their stamp, and swings them on their hinges.</summary>
public sealed class HullLidMeshSystem : EntitySystem
{
    [Dependency] private VulkanMeshManager _meshes = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -137; // after HullLidSolidSystem

    private sealed record Shown(Entity Drawn, uint Mesh, int Revision, float Scale);
    private static readonly QueryDescription Lids = new QueryDescription().WithAll<HullLidComponent, HatchComponent, TransformComponent>();
    private readonly Dictionary<Entity, Shown> _shown = new();
    private readonly List<Entity> _all = [];

    public int Count => _shown.Count;

    public override void Update(float deltaTime)
    {
        _all.Clear();
        Core.World.Query(in Lids, (Entity e) => _all.Add(e));
        foreach (var e in _shown.Keys) if (!e.IsAlive()) Drop(e);
        foreach (var e in _all)
        {
            var hull = e.Get<HullLidComponent>().Hull;
            if (!hull.IsAlive() || !hull.Has<HullCageComponent>() || hull.Get<HullCageComponent>().Cage is not { } cage) { Drop(e); continue; }
            var hatch = e.Get<HatchComponent>();
            if (!_shown.TryGetValue(e, out var shown) || shown.Revision != cage.Revision)
            {
                Drop(e);
                if (Make(e, hull, cage, hatch.LidSize) is not { } made) continue;
                _shown[e] = shown = made;
            }
            var at = e.Get<TransformComponent>();
            var axis = hatch.HingeAxis.LengthSquared() > 1e-6f ? Vector3.Normalize(hatch.HingeAxis) : Vector3.UnitX;
            var swing = Quaternion.CreateFromAxisAngle(axis, -hatch.OpenAngleDeg * hatch.OpenProgress * (MathF.PI / 180f));
            ref var t = ref shown.Drawn.Get<TransformComponent>();
            t.Position = at.Position + Vector3.Transform(hatch.LidPivot + Vector3.Transform(-hatch.LidPivot, swing), at.Rotation).ToDouble();
            t.Rotation = Quaternion.Normalize(at.Rotation * swing);
            t.Scale = new Vector3(shown.Scale);
            t.WorldMatrix = t.LocalMatrix;
        }
    }

    private Shown? Make(Entity e, Entity hull, HullCage cage, Vector3 size)
    {
        int key = e.Get<HullLidComponent>().Key;
        var lids = HullCageMesher.SharedMesh(cage).Lids;
        int found = lids.FindIndex(l => l.Key == key);
        if (found < 0) return null;
        var materials = CraftMeshSystem.MaterialsOf(hull);
        var data = HullLidMesh.Build(lids[found], materials.Slots.Count);
        uint mesh = _meshes.UploadDynamicMesh(CraftMeshSystem.ToVertices(data.SolidVertices, isGlass: false), data.SolidIndices.ToArray());
        if (mesh == 0) return null;
        var drawn = SpawnEntity();
        AddComponent(drawn, new TransformComponent { Rotation = Quaternion.Identity, Scale = Vector3.One });
        AddComponent(drawn, new RenderMeshComponent { MeshId = mesh });
        AddComponent(drawn, materials);
        return new Shown(drawn, mesh, cage.Revision, size.X / lids[found].Width);
    }

    private void Drop(Entity e)
    {
        if (!_shown.Remove(e, out var was)) return;
        if (was.Drawn.IsAlive()) DespawnEntity(was.Drawn);
        _meshes.UnloadMesh(was.Mesh);
    }
}
