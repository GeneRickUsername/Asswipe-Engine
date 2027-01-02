using Arch.Core.Extensions;
using Asswipe.Client.Components;
using Asswipe.Client.Graphics.Clothing;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;

namespace Asswipe.Client.Systems.Clothing;

/// <summary>Keeps the wearer's hair (<see cref="HairCardsComponent"/>) under a helmet, hat or hood instead of sticking out through it.</summary>
public sealed class PressedHairSystem : EntitySystem
{
    [Dependency] private VulkanMeshManager _meshes = default!;
    [Dependency] private ClothBodySystem _bodies = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    /// <summary>After the clothes are put on (ClothingSystem, 106).</summary>
    public override int Order => 107;

    private static readonly QueryDescription Worn = new QueryDescription().WithAll<WornClothComponent, RenderMeshComponent>();
    private static readonly QueryDescription Haired = new QueryDescription().WithAll<HairCardsComponent, RenderMeshComponent>().WithNone<WornClothComponent>();
    private static readonly QueryDescription Pressed = new QueryDescription().WithAll<PressedHairComponent>();

    private readonly Dictionary<Entity, List<uint>> _over = new();
    private readonly List<Entity> _list = new();

    public override void Update(float deltaTime)
    {
        _over.Clear();
        Core.World.Query(in Worn, (ref WornClothComponent worn, ref RenderMeshComponent mesh) =>
        {
            if (!worn.OverHair) return;
            if (!_over.TryGetValue(worn.Skin, out var list)) _over[worn.Skin] = list = new();
            list.Add(mesh.MeshId);
        });

        _list.Clear();
        Core.World.Query(in Pressed, (Entity e) => { if (!_over.ContainsKey(e) || !e.Has<HairCardsComponent>()) _list.Add(e); });
        foreach (var e in _list) Loosen(e);

        if (_over.Count == 0) return;
        _list.Clear();
        Core.World.Query(in Haired, (Entity e, ref HairCardsComponent hair) => { if (hair.HairMeshId != 0 && _over.ContainsKey(e)) _list.Add(e); });
        foreach (var e in _list) Press(e, _over[e]);
    }

    [Event]
    public void OnEntityBeforeDeleted(ref EntityBeforeDeletedEvent ev)
    {
        if (SkeletonHierarchy.IsAlive(ev.Entity) && ev.Entity.Has<PressedHairComponent>()) _meshes.UnloadMesh(ev.Entity.Get<PressedHairComponent>().Pressed);
    }

    private void Press(Entity e, List<uint> over)
    {
        uint shown = e.Get<HairCardsComponent>().HairMeshId;
        var known = e.Has<PressedHairComponent>() ? e.Get<PressedHairComponent>() : default;
        // Another hairstyle was chosen if it isn't the one that was put here.
        uint loose = known.Pressed != 0 && shown == known.Pressed ? known.Loose : shown;
        var hash = new HashCode();
        hash.Add(loose);
        foreach (uint mesh in over) hash.Add(mesh);
        int made = hash.ToHashCode();
        if (known.Pressed != 0 && shown == known.Pressed && known.Made == made) return;

        if (_bodies.Of(e.Get<RenderMeshComponent>().MeshId) is not { } body || Data(loose) is not { } hair) return;
        uint pressed = _bodies.MeshOf($"pressedhair:{e.Id}:{made:X8}", () => ClothHair.Pressed(body, hair, over.Select(Data).OfType<MeshData>()));
        if (pressed == 0) return;
        e.Get<HairCardsComponent>().HairMeshId = pressed;
        var now = new PressedHairComponent { Loose = loose, Pressed = pressed, Made = made };
        if (e.Has<PressedHairComponent>()) e.Get<PressedHairComponent>() = now;
        else e.Add(now);
        if (known.Pressed != 0) _meshes.UnloadMesh(known.Pressed);
    }

    private void Loosen(Entity e)
    {
        var known = e.Get<PressedHairComponent>();
        if (e.Has<HairCardsComponent>() && e.Get<HairCardsComponent>().HairMeshId == known.Pressed) e.Get<HairCardsComponent>().HairMeshId = known.Loose;
        e.Remove<PressedHairComponent>();
        _meshes.UnloadMesh(known.Pressed);
    }

    private MeshData? Data(uint mesh) => _meshes.GetMesh(mesh) is { SkinSourceVertices: { } vertices, SkinSourceIndices: { } indices } asset
        ? new MeshData(vertices, indices, asset.SkeletonData) : null;
}
