using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Creatures;
using Asswipe.Client.Managers;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Systems.Atmosphere;

namespace Asswipe.Client.Systems.MeshSetup;

/// <summary>
/// Builds and caches zero-texture procedural hair-card meshes (<see cref="ProceduralHairCardMesh"/>),
/// steps the lightweight 10-point hair physics simulation (<see cref="HairPhysicsSim"/>) per character,
/// and adapts scalp/crown hair automatically whenever a hat, helmet, or hood is equipped.
/// Also registers the live <c>hair &lt;preset&gt;</c> console command.
/// </summary>
public sealed class HairCardSystem : EntitySystem
{
    [Dependency] private VulkanMeshManager _meshes = default!;
    [Dependency] private DevConsoleSystem _console = default!;

    private WindSystem? _wind;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => 10;

    private static readonly QueryDescription Query = new QueryDescription().WithAll<HairCardsComponent, RenderMeshComponent>();
    private static readonly QueryDescription Players = new QueryDescription().WithAll<CombatMovementComponent>();
    private static readonly QueryDescription HeadwearQuery = new QueryDescription().WithAll<ArmorPieceComponent>();

    private sealed class HairSimState
    {
        public uint SourceMeshId;
        public int HeadBoneIdx = -1;
        public Vector3 CraniumCenter;
        public Vector3 CraniumRadii = new(0.09f);
        public readonly HairPhysicsSim Sim = new();
        public Matrix4x4 M0, M1, M2;
        public bool Valid;
    }

    private readonly List<Entity> _pending = new();
    private readonly List<Entity> _active = new();
    private readonly List<Entity> _dead = new();
    private readonly Dictionary<Entity, HairSimState> _sims = new();
    private readonly Dictionary<Entity, HairHatFit> _hatsByWearer = new();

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
            _sims.Remove(entity);
            return;
        }
        var hair = CreatureHair.FromPreset(preset)!;
        var comp = HairCardsComponent.From(hair);
        if (entity.Has<HairCardsComponent>()) entity.Get<HairCardsComponent>() = comp;
        else AddComponent(entity, comp);
    }

    /// <summary>Returns this frame's 3 packed GPU matrices (10 guide displacements + hat rim compression) for an entity's hair.</summary>
    public bool TryGetSimMatrices(Entity entity, out Matrix4x4 m0, out Matrix4x4 m1, out Matrix4x4 m2)
    {
        if (_sims.TryGetValue(entity, out var state) && state.Valid)
        {
            m0 = state.M0;
            m1 = state.M1;
            m2 = state.M2;
            return true;
        }
        m0 = m1 = m2 = default;
        return false;
    }

    public override void Update(float deltaTime)
    {
        _pending.Clear();
        _active.Clear();
        Core.World.Query(in Query, (Entity e, ref HairCardsComponent hc, ref RenderMeshComponent rm) =>
        {
            if (rm.MeshId == 0 || hc.Preset == HairCardPreset.None || hc.BuiltSignature == ulong.MaxValue) return;
            _active.Add(e);
            ulong sig = hc.Signature(rm.MeshId);
            if (hc.HairMeshId != 0 && hc.BuiltSignature == sig && _meshes.GetMesh(hc.HairMeshId) != null)
                return;
            _pending.Add(e);
        });

        // 1. Build any new or changed procedural hair-card meshes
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

        // 2. Collect equipped headwear (hats, helmets, hoods) by wearer so hair adapts automatically!
        _hatsByWearer.Clear();
        if (_active.Count > 0)
        {
            Core.World.Query(in HeadwearQuery, (Entity pieceEntity, ref ArmorPieceComponent ap) =>
            {
                if (ap.Wearer == Entity.Null || string.IsNullOrEmpty(ap.Socket)) return;
                if (!ap.Socket.Equals("Head", StringComparison.OrdinalIgnoreCase) && !ap.Socket.Equals("Hood", StringComparison.OrdinalIgnoreCase))
                    return;
                ClothingComponent? cloth = pieceEntity.Has<ClothingComponent>() ? pieceEntity.Get<ClothingComponent>() : null;
                var fit = HairHatFit.FromHeadwear(cloth, ap.Socket);
                if (!_hatsByWearer.TryGetValue(ap.Wearer, out var existing) || fit.FullTuck > existing.FullTuck || fit.RimFront < existing.RimFront)
                    _hatsByWearer[ap.Wearer] = fit;
            });
        }

        // 3. Step 10-point spring-mass hair physics & pack GPU matrices for every active character
        _wind ??= Asswipe.Engine.IoCManager.TryResolve<WindSystem>();
        for (int i = 0; i < _active.Count; i++)
        {
            var e = _active[i];
            if (!SkeletonHierarchy.IsAlive(e) || !e.Has<HairCardsComponent>() || !e.Has<RenderMeshComponent>() || !e.Has<TransformComponent>())
                continue;

            var hc = e.Get<HairCardsComponent>();
            uint srcMeshId = e.Get<RenderMeshComponent>().MeshId;
            if (!_sims.TryGetValue(e, out var state))
                _sims[e] = state = new HairSimState();

            if (state.SourceMeshId != srcMeshId)
            {
                var srcAsset = _meshes.GetMesh(srcMeshId);
                if (srcAsset?.SkinSourceVertices is { Length: > 0 } srcVerts && srcAsset.SkeletonData is { } skel)
                {
                    var srcData = new Graphics.Vulkan.MeshData(srcVerts, srcAsset.SkinSourceIndices ?? Array.Empty<uint>(), skel);
                    ProceduralHairCardMesh.MeasureCranium(srcData, out state.CraniumCenter, out state.CraniumRadii, out state.HeadBoneIdx);
                    state.SourceMeshId = srcMeshId;
                }
            }

            // Compute live head world position & rotation (skinning bone matrix if available, else entity transform)
            var worldD = e.Get<TransformComponent>().WorldMatrix;
            var worldPosD = worldD.GetTranslation();
            Matrix4x4 entityRotMat = worldD.ToFloat();
            entityRotMat.Translation = Vector3.Zero;

            Vector3 localHeadOffset = state.CraniumCenter;
            Matrix4x4 headSkinMat = Matrix4x4.Identity;
            if (state.HeadBoneIdx >= 0 && e.Has<SkinnedMeshComponent>())
            {
                ref var skinned = ref e.Get<SkinnedMeshComponent>();
                if (skinned.PaletteValid && skinned.FinalBoneMatrices is { } pal && state.HeadBoneIdx < pal.Length)
                {
                    headSkinMat = pal[state.HeadBoneIdx];
                    localHeadOffset = Vector3.Transform(state.CraniumCenter, headSkinMat);
                }
            }

            Vector3 headWorldPos = new((float)worldPosD.X, (float)worldPosD.Y, (float)worldPosD.Z);
            headWorldPos += Vector3.TransformNormal(localHeadOffset, entityRotMat);

            Matrix4x4 combinedRot = headSkinMat * entityRotMat;
            Quaternion headWorldRot = Matrix4x4.Decompose(combinedRot, out _, out var q, out _) ? Quaternion.Normalize(q) : Quaternion.Identity;

            Vector3 wind = _wind != null && _wind.Field.Any ? _wind.Field.At(worldPosD, out _) : new Vector3(0.45f, 0f, 0.22f);
            bool isScalp = hc.Preset is HairCardPreset.ShortHair or HairCardPreset.ShaggyHair or HairCardPreset.LongHair;
            HairHatFit hat = isScalp && _hatsByWearer.TryGetValue(e, out var wornHat) ? wornHat : HairHatFit.None;

            state.Sim.Step(deltaTime, headWorldPos, headWorldRot, wind, hc.Length, hat);
            state.Sim.PackGpuMatrices(state.CraniumCenter, state.CraniumRadii, out state.M0, out state.M1, out state.M2);
            state.Valid = true;
        }

        // Clean up despawned entities
        if (_sims.Count > _active.Count)
        {
            _dead.Clear();
            foreach (var k in _sims.Keys)
                if (!SkeletonHierarchy.IsAlive(k) || !k.Has<HairCardsComponent>()) _dead.Add(k);
            for (int i = 0; i < _dead.Count; i++) _sims.Remove(_dead[i]);
        }
    }
}
