using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Creatures;
using Asswipe.Client.Managers;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Client.Systems.MeshSetup;

/// <summary>
/// Automatically builds and caches zero-texture procedural hair-card meshes (<see cref="ProceduralHairCardMesh"/>)
/// for any skinned entity carrying <see cref="HairCardsComponent"/> (humans, NPCs, or creatures).
/// Also registers the live <c>hair &lt;preset&gt;</c> console command for cycling hairstyles in-game.
/// </summary>
public sealed class HairCardSystem : EntitySystem
{
    [Dependency] private VulkanMeshManager _meshes = default!;
    [Dependency] private DevConsoleSystem _console = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => 10;

    private static readonly QueryDescription Query = new QueryDescription().WithAll<HairCardsComponent, RenderMeshComponent>();
    private static readonly QueryDescription Players = new QueryDescription().WithAll<CombatMovementComponent>();
    private readonly List<Entity> _pending = new();

    public override void RegisterSystem()
    {
        _console.Commands.Register(
            "hair",
            "hair <None|ShortHair|ShaggyHair|LongHair|Beard|Mane|WolfRuff|TailPlume>",
            "Sets the player's zero-texture procedural hair cards.",
            ctx =>
            {
                if (ctx.Args.Length < 1 || !Enum.TryParse<HairCardPreset>(ctx.Args[0], true, out var preset))
                {
                    ctx.Error($"Usage: hair <{string.Join('|', Enum.GetNames<HairCardPreset>())}>");
                    return;
                }
                Entity target = Entity.Null;
                Core.World.Query(in Players, (Entity e, ref CombatMovementComponent mv) =>
                {
                    if (mv.PlayerControlled && target == Entity.Null) target = e;
                });
                if (!SkeletonHierarchy.IsAlive(target)) { ctx.Error("No active player found."); return; }
                ApplyPreset(target, preset);
                ctx.Success($"Hair preset set to {preset}.");
            });
    }

    public void ApplyPreset(Entity entity, HairCardPreset preset)
    {
        if (preset == HairCardPreset.None)
        {
            if (entity.Has<HairCardsComponent>()) RemoveComponent<HairCardsComponent>(entity);
            return;
        }
        var hair = CreatureHair.FromPreset(preset)!;
        var comp = HairCardsComponent.From(hair);
        if (entity.Has<HairCardsComponent>()) entity.Get<HairCardsComponent>() = comp;
        else AddComponent(entity, comp);
    }

    public override void Update(float deltaTime)
    {
        _pending.Clear();
        Core.World.Query(in Query, (Entity e, ref HairCardsComponent hc, ref RenderMeshComponent rm) =>
        {
            if (rm.MeshId == 0 || hc.Preset == HairCardPreset.None || hc.BuiltSignature == ulong.MaxValue) return;
            ulong sig = hc.Signature(rm.MeshId);
            if (hc.HairMeshId != 0 && hc.BuiltSignature == sig && _meshes.GetMesh(hc.HairMeshId) != null)
                return;
            _pending.Add(e);
        });

        for (int i = 0; i < _pending.Count; i++)
        {
            var e = _pending[i];
            if (!SkeletonHierarchy.IsAlive(e) || !e.Has<HairCardsComponent>() || !e.Has<RenderMeshComponent>()) continue;
            ref var hc = ref e.Get<HairCardsComponent>();
            uint srcMeshId = e.Get<RenderMeshComponent>().MeshId;
            if (srcMeshId == 0) continue;

            var srcAsset = _meshes.GetMesh(srcMeshId);
            if (srcAsset?.SkinSourceVertices is not { Length: > 0 } srcVerts || srcAsset.SkeletonData is not { } skel) continue;
            var srcData = new Graphics.Vulkan.MeshData(srcVerts, srcAsset.SkinSourceIndices ?? Array.Empty<uint>(), skel);
            var hairSettings = hc.ToHair();

            ulong sig = hc.Signature(srcMeshId);
            string cacheKey = $"haircards:{sig:X16}";
            uint hairMeshId = _meshes.GetOrMake(cacheKey, () => ProceduralHairCardMesh.Build(hairSettings, srcData)
                ?? new Graphics.Vulkan.MeshData(Array.Empty<Graphics.Buffers.Vertex>(), Array.Empty<uint>(), skel));
            hc.HairMeshId = hairMeshId;
            hc.BuiltSignature = sig;
        }
    }
}
