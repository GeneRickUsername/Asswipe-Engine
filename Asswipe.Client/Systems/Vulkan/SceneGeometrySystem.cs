using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Components.Graphics;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Ground;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Client.Systems.Ground;
using Asswipe.Client.Systems.Ocean;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Atmosphere;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;
using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Asswipe.Client.Systems.Vulkan;

/// <summary>
/// The solid things of one space and of the ships in and around it, ready to be drawn into the g-buffer from any number of points: what the camera sees, and what
/// is seen through a wormhole. Everything about them is uploaded once each frame (<see cref="Gather"/>).
/// </summary>
public sealed class SceneGeometrySystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private GroundDrawSystem _ground = default!;
    [Dependency] private OceanDrawSystem _ocean = default!;
    [Dependency] private VulkanPipelineManager _pipeline = default!;
    [Dependency] private VulkanMaterialManager _material = default!;
    [Dependency] private VulkanMeshManager _mesh = default!;
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private GBufferRenderPass _gbuffer = default!;
    [Dependency] private BodyDamageTextures _bodyDamage = default!;
    [Dependency] private SurfaceLightingLut _lut = default!;
    [Dependency] private SurfaceInteractionPass _interaction = default!;

    private const int MaxInstancesPerBatch = 512;
    private const string MeshPipeline = "gbuffer", MeshCutoutPipeline = "gbuffer_cutout", FurShellPipeline = "fur_shell", HairCardPipeline = "hair_card", HairCardSoftBackPipeline = "hair_card_soft_back", HairCardSoftFrontPipeline = "hair_card_soft_front", GlassPipeline = "glass", GroundPipeline = "terrain";
    /// <summary>A whole number of ground texture tiles (m).</summary>
    private const double TexturePeriod = 16384;

    private readonly record struct Batch(uint MeshId, uint Count, uint FirstInstance, bool Glass, bool GlassOnly, bool Cutout, DescriptorSet Material);
    private readonly record struct FurDraw(uint MeshId, uint InstanceIndex, DescriptorSet Material, FurComponent Fur, float DistSq, Vector3 Wind);
    private readonly record struct HairDraw(uint MeshId, uint InstanceIndex, DescriptorSet Material, HairCardsComponent Hair, Vector3 Wind);
    private readonly record struct PendingHair(Entity Entity, uint MeshId, uint BaseInstanceIndex, DescriptorSet Material, HairCardsComponent Hair, Vector3 Wind);
    private readonly record struct Patch(uint MeshId, uint Instance, DescriptorSet Material, Vector3 Middle, float Radius, Planet Planet, Vector3D<double> At, double Width);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct FurPushConstants
    {
        public Matrix4x4 ViewProjection;
        public Vector4 FurGeom;
        public Vector4 FurShell;
        public Vector4 FurColor;
        public Vector4 FurWind;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct HairPushConstants
    {
        public Matrix4x4 ViewProjection;
        public Vector4 HairRootColor;
        public Vector4 HairTipColor;
        public Vector4 HairWind;
        public Vector4 HairCamera; // xyz = world cameraPos, w = pre-exposure scale
    }

    /// <param name="Pose">Where its space lies in the one that is drawn.</param>
    private sealed record Planet(GroundTree Tree, PlanetFrame Frame, SpacePose Pose);

    /// <param name="origin">What its places are measured from.</param>
    private sealed class Scene
    {
        public Vector3D<double> Origin;
        public readonly List<Batch> Batches = [];
        public readonly List<FurDraw> FurDraws = [];
        public readonly List<HairDraw> HairDraws = [];
        public readonly List<Patch> Patches = [];
        /// <summary>Those that aren't behind the horizon from <see cref="Eye"/>.</summary>
        public readonly List<Patch> Above = [];
        public Vector3D<double>? Eye;

        public void Reset(in Vector3D<double> origin)
        {
            Origin = origin;
            Batches.Clear();
            FurDraws.Clear();
            HairDraws.Clear();
            Patches.Clear();
            Above.Clear();
            Eye = null;
        }
    }

    [Dependency] private Animation.AnimationEvaluationSystem _animation = default!;
    [Dependency] private MeshSetup.HairCardSystem _hairCards = default!;
    [Dependency] private Clothing.ClothingSystem _clothing = default!;
    private WindSystem? _wind;
    private float _clothTime;
    private static readonly QueryDescription Meshes = new QueryDescription().WithAll<RenderMeshComponent, TransformComponent>();

    public override void Update(float deltaTime)
    {
        _clothTime = (_clothTime + MathF.Min(deltaTime, 0.1f)) % 1000f;
    }

    private readonly Dictionary<int, Scene> _scenes = new();
    private readonly Stack<Scene> _scenePool = new();
    private readonly Dictionary<Entity, (int Count, GpuBiomeData[] Data)> _biomeCache = new();
    private uint _frame, _bones;
    private int _materialSlots, _patches;
    private uint _biomes;
    private bool _boneOverflowWarned, _instanceOverflowWarned, _materialSlotOverflowWarned;

    /// <summary>Starts a frame: nothing is uploaded yet.</summary>
    public void Begin(uint frame)
    {
        _frame = frame;
        foreach (var s in _scenes.Values) _scenePool.Push(s);
        _scenes.Clear();
        _uploadedPalettes.Clear();
        _uploadedSlots.Clear();
        // Slot 0 of the region is the reserved identity (offset 0 = unskinned), so palettes start at 1.
        _bones = 1;
        _gbuffer.GlobalBoneSsbo.GetMappedSpan<Matrix4x4>()[_gbuffer.BoneRegionBase(frame)] = Matrix4x4.Identity;
        (_materialSlots, _patches, _biomes) = (0, 0, 0);
        _lut.EnsureLoaded(); // material-ID lighting LUT, once the prototypes are in
    }

    /// <summary>Enables camera frustum culling for G-buffer rasterization (reflections &amp; shadows still trace the full TLAS).</summary>
    public bool FrustumCullingEnabled { get; set; } = true;
    public int CulledMeshesLastFrame { get; private set; }

    private readonly Dictionary<Matrix4x4[], uint> _uploadedPalettes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<List<MaterialSlot>, (uint Offset, uint Count)> _uploadedSlots = new(ReferenceEqualityComparer.Instance);
    private readonly List<(Entity Entity, uint MeshId, SpacePose? Pose, DescriptorSet Material, bool GlassOnly, bool Cutout, int DistBucket)> _items = new();
    private readonly List<Batch> _opaqueBatches = new();
    private readonly List<Batch> _cutoutBatches = new();
    private readonly List<Batch> _glassBatches = new();
    private readonly List<PendingHair> _pendingHair = new();
    private readonly List<(Patch Patch, float DistSq)> _visiblePatches = new();

    /// <summary>Uploads what is in a space, unless it already was this frame.</summary>
    /// <param name="from">Where it is seen from. Places go to the graphics card measured from there: as world places, floats are too coarse far from the
    /// origin, and things shake.</param>
    public void Gather(int slot, in Vector3D<double> from)
    {
        if (_scenes.ContainsKey(slot)) return;
        var scene = _scenePool.Count > 0 ? _scenePool.Pop() : new Scene();
        scene.Reset(from);
        _scenes[slot] = scene;
        _items.Clear();
        _pendingHair.Clear();
        var viewOrigin = from;
        const double MaxSkinnedDistSq = 220.0 * 220.0;
        bool useFrustum = FrustumCullingEnabled && from == RenderFrameContext.Eye && RenderFrameContext.ViewFromEye != Matrix4X4<double>.Identity;
        ViewBounds frustum = useFrustum ? new ViewBounds(RenderFrameContext.ViewProjectionFrom(from)) : default;
        int culled = 0;

        Core.World.Query(in Meshes, (Entity e, ref RenderMeshComponent mesh, ref TransformComponent transform) =>
        {
            var meshAsset = _mesh.GetMesh(mesh.MeshId);
            if (meshAsset == null) return;
            var worldPos = transform.WorldMatrix.GetTranslation();
            SpacePose? pose = null;
            if (_spaces.Map.Several && _spaces.SlotAt(worldPos) is var at && at != slot)
            {
                if (!_ships.Between(at, slot, out var link)) return;
                pose = link;
                worldPos = link.Of(worldPos);
            }

            bool isSkinned = e.Has<SkinnedMeshComponent>();
            double distSq = (worldPos - viewOrigin).LengthSquared;
            if (isSkinned && distSq > MaxSkinnedDistSq) return;
            // Cull tiny architectural window glass panes beyond 115 m so distant towns skip unnecessary glass draws.
            if (e.Has<Asswipe.Shared.Components.Maps.BreakableWindowComponent>() && distSq > 115.0 * 115.0) return;

            // Frustum cull off-screen meshes from G-buffer rasterization & bone uploads.
            // Ray-traced reflections, shadows, and GI trace the independent TLAS in SceneRayTracingManager, so they stay unaffected!
            if (useFrustum && meshAsset.BoundsRadius > 0f)
            {
                var wm = transform.WorldMatrix;
                double sx2 = wm.M11 * wm.M11 + wm.M12 * wm.M12 + wm.M13 * wm.M13;
                double sy2 = wm.M21 * wm.M21 + wm.M22 * wm.M22 + wm.M23 * wm.M23;
                double sz2 = wm.M31 * wm.M31 + wm.M32 * wm.M32 + wm.M33 * wm.M33;
                float maxScale = (float)Math.Sqrt(Math.Max(sx2, Math.Max(sy2, sz2)));
                // Generous padding for skinned/ragdolled limbs extending beyond bind-pose AABB
                float radius = meshAsset.BoundsRadius * maxScale + (isSkinned ? 1.8f : 0.25f);
                var localC = meshAsset.BoundsCenter;
                var worldCenter = new Vector3D<double>(
                    localC.X * wm.M11 + localC.Y * wm.M21 + localC.Z * wm.M31 + wm.M41,
                    localC.X * wm.M12 + localC.Y * wm.M22 + localC.Z * wm.M32 + wm.M42,
                    localC.X * wm.M13 + localC.Y * wm.M23 + localC.Z * wm.M33 + wm.M43);
                if (pose is { } p) worldCenter = p.Of(worldCenter);
                if (!frustum.Shows((worldCenter - viewOrigin).ToFloat(), radius))
                {
                    culled++;
                    return;
                }
            }

            if (isSkinned)
                UploadBones(e, ref e.Get<SkinnedMeshComponent>());

            var matSet = _material.DefaultMaterialDescriptorSet;
            bool glassOnly = false;
            bool cutout = true;
            if (e.Has<MaterialComponent>())
            {
                ref var mc = ref e.Get<MaterialComponent>();
                if (mc.DescriptorSet.Handle != 0) matSet = mc.DescriptorSet;
                if (mc.Slots is { Count: > 0 } sl)
                {
                    if (sl.Count == 1 && sl[0].IsGlass) glassOnly = true;
                    // Pure opaque surface-material meshes (no glass slots, no Bayer-dithered mud/mail/torn cloth/LOD fade)
                    // use the zero-discard gbuffer.frag with layout(early_fragment_tests) in; for native single-pass Early-Z!
                    cutout = glassOnly || (isSkinned && distSq > 190.0 * 190.0);
                    if (!cutout)
                    {
                        for (int si = 0; si < sl.Count; si++)
                        {
                            if (sl[si].IsGlass
                                || sl[si].Type == SurfaceMaterial.Mud
                                || sl[si].Type == SurfaceMaterial.Mail
                                || (sl[si].Type == SurfaceMaterial.Cloth && (sl[si].Damage > 0.20f || _bodyDamage.LayerOf(e) != 0)))
                            {
                                cutout = true;
                                break;
                            }
                        }
                    }
                }
            }
            // Coarse 20 m front-to-back distance bucket preserves instancing while drawing foreground roads/houses first!
            int distBucket = Math.Min((int)(Math.Sqrt(distSq) * (1.0 / 20.0)), 64);
            _items.Add((e, mesh.MeshId, pose, matSet, glassOnly, cutout, distBucket));
        });
        if (useFrustum) CulledMeshesLastFrame = culled;
        // Sort by (GlassOnly, Cutout, DistBucket, Material, MeshId): opaque front-to-back first, then cutout, then glass.
        _items.Sort((a, b) =>
        {
            int g = a.GlassOnly.CompareTo(b.GlassOnly);
            if (g != 0) return g;
            int k = a.Cutout.CompareTo(b.Cutout);
            if (k != 0) return k;
            int d = a.DistBucket.CompareTo(b.DistBucket);
            if (d != 0) return d;
            int c = a.Material.Handle.CompareTo(b.Material.Handle);
            return c != 0 ? c : a.MeshId.CompareTo(b.MeshId);
        });

        var instances = _gbuffer.InstanceSsbo.GetMappedSpan<InstanceData>();
        int region = _gbuffer.InstanceRegionBase(_frame);
        for (int start = 0; start < _items.Count;)
        {
            uint mesh = _items[start].MeshId, first = (uint)region + RenderFrameContext.GlobalInstanceOffset;
            var mat = _items[start].Material;
            bool batchGlassOnly = _items[start].GlassOnly;
            bool batchCutout = _items[start].Cutout;
            int batchBucket = _items[start].DistBucket;
            int count = 0;
            bool glass = batchGlassOnly;
            for (; start + count < _items.Count && _items[start + count].GlassOnly == batchGlassOnly && _items[start + count].Cutout == batchCutout && _items[start + count].DistBucket == batchBucket && _items[start + count].MeshId == mesh && _items[start + count].Material.Handle == mat.Handle && count < MaxInstancesPerBatch
                   && RenderFrameContext.GlobalInstanceOffset < GBufferRenderPass.MaxInstancesPerFrame; count++, RenderFrameContext.GlobalInstanceOffset++)
            {
                var item = _items[start + count];
                if (!glass) glass |= HasGlass(item.Entity);
                uint instIdx = (uint)(region + (int)RenderFrameContext.GlobalInstanceOffset);
                instances[(int)instIdx] = InstanceOf(item.Entity, item.Pose, scene.Origin);
                if (item.Entity.Has<FurComponent>())
                {
                    var fur = item.Entity.Get<FurComponent>();
                    if (fur.Length > 0.001f && fur.MaxShells > 0)
                    {
                        var wPos = item.Entity.Get<TransformComponent>().WorldMatrix.GetTranslation();
                        if (item.Pose is { } pLink) wPos = pLink.Of(wPos);
                        float dSq = (float)(wPos - scene.Origin).LengthSquared;
                        if (dSq < 19.0f * 19.0f)
                        {
                            uint furMeshId = fur.FurMeshId != 0 && _mesh.GetMesh(fur.FurMeshId) != null ? fur.FurMeshId : item.MeshId;
                            _wind ??= Asswipe.Engine.IoCManager.TryResolve<WindSystem>();
                            Vector3 wVec = _wind != null && _wind.Field.Any ? _wind.Field.At(wPos, out _) : new Vector3(0.4f, 0f, 0.2f);
                            scene.FurDraws.Add(new FurDraw(furMeshId, instIdx, item.Material, fur, dSq, wVec));
                        }
                    }
                }
                if (item.Entity.Has<HairCardsComponent>())
                {
                    var hair = item.Entity.Get<HairCardsComponent>();
                    if (hair.Preset != Asswipe.Shared.Prototypes.Body.HairCardPreset.None && hair.HairMeshId != 0 && _mesh.GetMesh(hair.HairMeshId) is { IndexCount: > 0 })
                    {
                        var wPos = item.Entity.Get<TransformComponent>().WorldMatrix.GetTranslation();
                        if (item.Pose is { } pLink) wPos = pLink.Of(wPos);
                        if ((wPos - scene.Origin).LengthSquared < 38.0 * 38.0)
                        {
                            _wind ??= Asswipe.Engine.IoCManager.TryResolve<WindSystem>();
                            Vector3 wVec = _wind != null && _wind.Field.Any ? _wind.Field.At(wPos, out _) : new Vector3(0.45f, 0f, 0.22f);
                            _pendingHair.Add(new PendingHair(item.Entity, hair.HairMeshId, instIdx, item.Material, hair, wVec));
                        }
                    }
                }
            }
            if (count == 0)
            {
                Warn(ref _instanceOverflowWarned, $"Instance SSBO full ({GBufferRenderPass.MaxInstancesPerFrame} instances per frame); remaining meshes skipped.");
                break;
            }
            scene.Batches.Add(new Batch(mesh, (uint)count, first, glass, batchGlassOnly, batchCutout, mat));
            start += count;
        }
        // Allocate dedicated hair-card InstanceData slots AFTER all contiguous instanced batches!
        for (int hi = 0; hi < _pendingHair.Count; hi++)
        {
            var ph = _pendingHair[hi];
            uint hairInstIdx = ph.BaseInstanceIndex;
            if (_hairCards.TryGetSimMatrices(ph.Entity, out var hm0, out var hm1, out var hm2)
                && _bones + 3u <= GBufferRenderPass.MaxBoneMatricesPerFrame
                && RenderFrameContext.GlobalInstanceOffset < GBufferRenderPass.MaxInstancesPerFrame)
            {
                uint simBase = (uint)_gbuffer.BoneRegionBase(_frame) + _bones;
                var boneSpan = _gbuffer.GlobalBoneSsbo.GetMappedSpan<Matrix4x4>();
                boneSpan[(int)simBase] = hm0;
                boneSpan[(int)simBase + 1] = hm1;
                boneSpan[(int)simBase + 2] = hm2;
                _bones += 3u;

                hairInstIdx = (uint)(region + (int)RenderFrameContext.GlobalInstanceOffset);
                RenderFrameContext.GlobalInstanceOffset++;
                var hairInst = instances[(int)ph.BaseInstanceIndex];
                hairInst.MaterialSlotOffset = simBase;
                hairInst.MaterialSlotCount = 1u;
                instances[(int)hairInstIdx] = hairInst;
            }
            else if (instances[(int)ph.BaseInstanceIndex] is { MaterialSlotCount: > 0 } plain)
            {
                // Hair without the simulation, such as a helmet's crest: the shader would take its material slots for guide motion.
                if (RenderFrameContext.GlobalInstanceOffset >= GBufferRenderPass.MaxInstancesPerFrame) continue;
                hairInstIdx = (uint)(region + (int)RenderFrameContext.GlobalInstanceOffset);
                RenderFrameContext.GlobalInstanceOffset++;
                (plain.MaterialSlotOffset, plain.MaterialSlotCount) = (0u, 0u);
                instances[(int)hairInstIdx] = plain;
            }
            scene.HairDraws.Add(new HairDraw(ph.MeshId, hairInstIdx, ph.Material, ph.Hair, ph.Wind));
        }
        GatherGround(slot, scene);
    }

    private static bool HasGlass(Entity e)
    {
        if (!e.Has<MaterialComponent>()) return false;
        var slots = e.Get<MaterialComponent>().Slots;
        if (slots == null) return false;
        for (int i = 0; i < slots.Count; i++)
            if (slots[i].IsGlass) return true;
        return false;
    }

    /// <summary>Uploads this frame's palette. Offsets are absolute indices into the bone SSBO (frame region base included) so the shader can
    /// index globalBones[] directly.</summary>
    private void UploadBones(Entity entity, ref SkinnedMeshComponent skinned)
    {
        skinned.BoneMatrixOffset = 0;
        Matrix4x4[]? palette = skinned.FinalBoneMatrices;
        if (!skinned.PaletteValid || palette == null || palette.Length == 0) return;
        // Garment shells share the wearer's FinalBoneMatrices array: reuse the same SSBO slice instead of re-uploading!
        if (_uploadedPalettes.TryGetValue(palette, out uint existingAt))
        {
            skinned.BoneMatrixOffset = existingAt;
            return;
        }
        if (_bones + (uint)palette.Length > GBufferRenderPass.MaxBoneMatricesPerFrame)
        {
            Warn(ref _boneOverflowWarned, $"Bone SSBO full ({GBufferRenderPass.MaxBoneMatricesPerFrame} matrices per frame); extra skinned meshes draw in bind pose.");
            return;
        }
        uint at = (uint)_gbuffer.BoneRegionBase(_frame) + _bones;
        Entity paletteEntity = entity.Has<Asswipe.Client.Components.WornClothComponent>()
            && entity.Get<Asswipe.Client.Components.WornClothComponent>().Skin != Entity.Null
            ? entity.Get<Asswipe.Client.Components.WornClothComponent>().Skin : entity;
        _animation.DisplayPalette(paletteEntity, palette).AsSpan().CopyTo(_gbuffer.GlobalBoneSsbo.GetMappedSpan<Matrix4x4>().Slice((int)at, palette.Length));
        skinned.BoneMatrixOffset = at;
        _uploadedPalettes[palette] = at;
        _bones += (uint)palette.Length;
    }

    /// <param name="pose">Where its space lies in the one that is drawn, when it is in another.</param>
    private InstanceData InstanceOf(Entity e, in SpacePose? pose, in Vector3D<double> origin)
    {
        var world = pose is { } there ? e.Get<TransformComponent>().WorldMatrix * there.Matrix : e.Get<TransformComponent>().WorldMatrix;
        // Per-instance surface materials: deduplicate shared List<MaterialSlot> references (e.g. 180 windows, roads, doors)!
        uint slotOffset = 0, slotCount = 0;
        if (e.Has<MaterialComponent>() && e.Get<MaterialComponent>().Slots is { Count: > 0 } slots)
        {
            if (_uploadedSlots.TryGetValue(slots, out var cachedSlot))
            {
                (slotOffset, slotCount) = cachedSlot;
            }
            else if (_materialSlots + slots.Count <= GBufferRenderPass.MaxMaterialSlotsPerFrame)
            {
                slotOffset = (uint)(_gbuffer.MaterialSlotRegionBase(_frame) + _materialSlots);
                slotCount = (uint)slots.Count;
                var mapped = _gbuffer.MaterialSlotSsbo.GetMappedSpan<GpuMaterialSlot>();
                for (int s = 0; s < slots.Count; s++) mapped[(int)slotOffset + s] = GpuMaterialSlot.From(slots[s], _lut.Defaults(slots[s].Type));
                _materialSlots += slots.Count;
                _uploadedSlots[slots] = (slotOffset, slotCount);
            }
            else Warn(ref _materialSlotOverflowWarned, $"Material slot SSBO full ({GBufferRenderPass.MaxMaterialSlotsPerFrame} slots per frame); extra meshes draw without materials.");
        }
        float clothWindX = 0f, clothWindZ = 0f, clothTime = 0f;
        uint clothSimOffset = 0u;
        if (e.Has<Asswipe.Client.Components.WornClothComponent>())
        {
            _wind ??= Asswipe.Engine.IoCManager.TryResolve<WindSystem>();
            var wPos = world.GetTranslation();
            var wVec = _wind != null && _wind.Field.Any ? _wind.Field.At(wPos, out _) : Vector3.Zero;
            // Add subtle gentle planetary/ambient air motion so hanging skirts & hems feel alive even in calm air
            bool onPlanet = _ground.Trees.Count > 0;
            float ambientSpeed = onPlanet ? 2.1f : 0.22f;
            clothWindX = wVec.X + ambientSpeed;
            clothWindZ = wVec.Z + ambientSpeed * 0.42f;
            bool isMail = e.Has<MaterialComponent>() && e.Get<MaterialComponent>().Slots is { Count: > 0 } ms && ms[0].Type == SurfaceMaterial.Mail;
            clothTime = isMail ? -(_clothTime + 1f) : (_clothTime + 1f);

            // Selective XPBD proxy cloth grid (capes, trench coat tails, flaps): upload 4 Matrix4x4s into GlobalBoneSsbo
            if (_clothing.TryGetClothSimMatrices(e, out var cm0, out var cm1, out var cm2, out var cm3)
                && _bones + 4u <= GBufferRenderPass.MaxBoneMatricesPerFrame)
            {
                clothSimOffset = (uint)_gbuffer.BoneRegionBase(_frame) + _bones;
                var boneSpan = _gbuffer.GlobalBoneSsbo.GetMappedSpan<Matrix4x4>();
                boneSpan[(int)clothSimOffset] = cm0;
                boneSpan[(int)clothSimOffset + 1] = cm1;
                boneSpan[(int)clothSimOffset + 2] = cm2;
                boneSpan[(int)clothSimOffset + 3] = cm3;
                _bones += 4u;
            }
        }

        return new InstanceData
        {
            WorldMatrix = (world * Matrix4X4.CreateTranslation(-origin)).ToFloat(),
            BoneBufferOffset = e.Has<SkinnedMeshComponent>() ? e.Get<SkinnedMeshComponent>().BoneMatrixOffset : 0,
            MaterialSlotOffset = slotOffset,
            MaterialSlotCount = slotCount,
            // This body's layer in the damage texture array (0 = never hit: the shader skips it).
            DamageLayer = _bodyDamage.LayerOf(e),
            Glow = e.Has<GlowComponent>() ? MathF.Max(e.Get<GlowComponent>().Strength, 0f) : 0f,
            ClothWindX = clothWindX,
            ClothWindZ = clothWindZ,
            ClothTime = clothTime,
            ClothSimOffset = clothSimOffset
        };
    }

    private void GatherGround(int slot, Scene scene)
    {
        int region = (int)_frame * GBufferRenderPass.MaxGroundPatchesPerFrame;
        var biomes = _gbuffer.GlobalBiomeSsbo.GetMappedSpan<GpuBiomeData>();
        var patches = _gbuffer.TerrainInstanceSsbo.GetMappedSpan<TerrainInstanceData>();
        foreach (var (planet, tree) in _ground.Trees)
        {
            if (tree.Visible.Count == 0 || !_ships.Between(_spaces.SlotOf(planet), slot, out var pose) || !planet.Has<MaterialComponent>()) continue;
            var matDesc = planet.Get<MaterialComponent>().DescriptorSet;
            if (matDesc.Handle == 0) continue;

            var settings = planet.Get<PlanetComponent>();
            var frame = GroundSystem.FrameOf(planet.Get<TransformComponent>());
            var ground = new Planet(tree, frame, pose);

            // Cache static GpuBiomeData[] per planet to avoid per-frame Proto.Index string lookups!
            int bCount = settings.BiomeList.Count;
            if (!_biomeCache.TryGetValue(planet, out var cachedB) || cachedB.Count != bCount)
            {
                var arr = new GpuBiomeData[bCount];
                for (int bi = 0; bi < bCount; bi++)
                {
                    var biome = Proto.Index(settings.BiomeList[bi]);
                    arr[bi] = new GpuBiomeData
                    {
                        Color = biome.Color,
                        Precipitation = biome.Precipitation,
                        Temperature = biome.Temperature,
                        GroundLayer = (uint)biome.Ground,
                        ColorB = biome.ColorB,
                        ColorC = biome.ColorC
                    };
                }
                cachedB = (bCount, arr);
                _biomeCache[planet] = cachedB;
            }

            uint firstBiome = _biomes;
            int copyBiomes = Math.Min(cachedB.Count, biomes.Length - (int)_biomes);
            if (copyBiomes > 0)
            {
                cachedB.Data.AsSpan(0, copyBiomes).CopyTo(biomes.Slice((int)_biomes, copyBiomes));
                _biomes += (uint)copyBiomes;
            }
            uint planetBiomeCount = _biomes - firstBiome;

            // Hoist ALL planet-invariant values outside the per-patch loop!
            var turn = Quaternion.Normalize(pose.TurnFloat * frame.TurnFloat);
            var turnVec = new Vector4(turn.X, turn.Y, turn.Z, turn.W);
            float oceanFlag = _ocean.Drawn(planet) ? 1f : 0f;
            uint interactionTiles = _interaction.PackTilesAndDebug(tree.Ground);
            uint seedHash = SurfaceInteractionPass.PlanetHashOf(settings.Seed);
            float waterRatio = tree.Ground.SeaLevelRatio;
            float planetRadius = settings.Radius;
            float planetRelief = settings.MaxElevationInMeters;

            var visible = tree.Visible;
            for (int vIdx = 0; vIdx < visible.Count; vIdx++)
            {
                var (meshId, at, width, ball) = visible[vIdx];
                if (_patches >= GBufferRenderPass.MaxGroundPatchesPerFrame || _mesh.GetMesh(meshId) == null) continue;
                // Textures repeat, so they only need the last few kilometres of where they are.
                static float Near(double v) => (float)Math.IEEERemainder(v, TexturePeriod);
                var middle = (pose.Of(frame.Out(at)) - scene.Origin).ToFloat();
                patches[region + _patches] = new TerrainInstanceData
                {
                    Middle = new Vector4(middle, waterRatio),
                    Texture = new Vector4(Near(at.X), Near(at.Y), Near(at.Z), oceanFlag),
                    Turn = turnVec,
                    Up = Vector3.Normalize(at.ToFloat()),
                    BiomeBufferOffset = firstBiome,
                    BiomeCount = planetBiomeCount,
                    PlanetRadius = planetRadius,
                    InteractionTilesPerSide = interactionTiles,
                    PlanetSeedHash = seedHash,
                    PlanetRelief = planetRelief
                };
                scene.Patches.Add(new Patch(meshId, (uint)(region + _patches++), matDesc, middle + Vector3.Transform(ball.Middle, turn), ball.Radius, ground, at, width));
            }
        }
    }

    /// <summary>The ground that isn't behind the horizon. All six views around a mouth are from the same point, so it is looked for once.</summary>
    private static List<Patch> Above(Scene scene, in Vector3D<double> eye)
    {
        if (scene.Eye == eye) return scene.Above;
        scene.Eye = eye;
        scene.Above.Clear();
        Planet? planet = null;
        GroundHorizon horizon = default;
        foreach (var patch in scene.Patches)
        {
            if (patch.Planet != planet) horizon = (planet = patch.Planet).Tree.HorizonFrom(planet.Frame.In(planet.Pose.Back.Of(eye)));
            if (!horizon.Hides(patch.At, patch.Width)) scene.Above.Add(patch);
        }
        return scene.Above;
    }

    /// <summary>Draws a space that was gathered this frame into the g-buffer that is bound.</summary>
    /// <param name="eye">Where it is seen from.</param>
    /// <param name="fromEye">View and projection for places measured from there.</param>
    public unsafe void Draw(CommandBuffer cmd, int slot, in Vector3D<double> eye, in Matrix4X4<double> fromEye)
    {
        if (!_scenes.TryGetValue(slot, out var scene)) return;
        var viewProjection = (Matrix4X4.CreateTranslation(scene.Origin - eye) * fromEye).ToFloat();
        if (scene.Batches.Count > 0)
        {
            _opaqueBatches.Clear();
            _cutoutBatches.Clear();
            for (int i = 0; i < scene.Batches.Count; i++)
            {
                var b = scene.Batches[i];
                if (b.GlassOnly) continue;
                if (b.Cutout) _cutoutBatches.Add(b);
                else _opaqueBatches.Add(b);
            }
            if (_opaqueBatches.Count > 0) DrawMeshes(cmd, MeshPipeline, _opaqueBatches, viewProjection, skipGlassOnly: true);
            if (_cutoutBatches.Count > 0) DrawMeshes(cmd, MeshCutoutPipeline, _cutoutBatches, viewProjection, skipGlassOnly: true);
            if (scene.FurDraws.Count > 0) DrawFurShells(cmd, scene.FurDraws, viewProjection);
            if (scene.HairDraws.Count > 0) DrawHairCards(cmd, scene.HairDraws, viewProjection);
        }
        if (scene.Patches.Count == 0) return;
        var bounds = new ViewBounds(viewProjection);
        var eyeRelOrigin = (eye - scene.Origin).ToFloat();
        _visiblePatches.Clear();
        var above = Above(scene, eye);
        for (int i = 0; i < above.Count; i++)
        {
            var patch = above[i];
            if (!bounds.Shows(patch.Middle, patch.Radius)) continue;
            _visiblePatches.Add((patch, Vector3.DistanceSquared(patch.Middle, eyeRelOrigin)));
        }
        if (_visiblePatches.Count == 0) return;
        // Front-to-back terrain patch sort + layout(early_fragment_tests) rejects occluded hills/ground in hardware!
        _visiblePatches.Sort((a, b) => a.DistSq.CompareTo(b.DistSq));
        var ground = Bind(cmd, GroundPipeline, &viewProjection);
        DescriptorSet bound = default;
        Buffer indices = default;
        for (int i = 0; i < _visiblePatches.Count; i++)
        {
            var patch = _visiblePatches[i].Patch;
            if (patch.Material.Handle != bound.Handle)
            {
                bound = patch.Material;
                var set = bound;
                _vulkan.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, ground.PipelineLayout, 0, 1, &set, 0, null);
            }
            DrawMesh(cmd, patch.MeshId, 1, patch.Instance, ref indices);
        }
    }

    /// <summary>Whether anything in a space that was gathered this frame has hair cards.</summary>
    public bool HasHairCards(int slot) => _scenes.TryGetValue(slot, out var scene) && scene.HairDraws.Count > 0;

    /// <summary>
    /// Pass 2 of Scheuermann's TAA-Free Dual-Pass Hair Rendering: draws soft alpha-blended hair skirts &amp; Kajiya-Kay/Marschner
    /// sheen directly into the linear HDR target (backfaces first, then frontfaces; depth-tested, depth-write off).
    /// </summary>
    public unsafe void DrawHairCardsForward(CommandBuffer cmd, int slot, in Vector3D<double> eye, in Matrix4X4<double> fromEye, DescriptorSet deferredSet0, Vector4 cameraAndExposure)
    {
        if (!_scenes.TryGetValue(slot, out var scene) || scene.HairDraws.Count == 0) return;
        var viewProjection = (Matrix4X4.CreateTranslation(scene.Origin - eye) * fromEye).ToFloat();
        DescriptorSet* sets = stackalloc DescriptorSet[2];
        sets[0] = deferredSet0;
        sets[1] = _gbuffer.SkinningDescriptorSet;

        // Pass 2a: Backfaces (inner/far hair layer) first, then Pass 2b: Frontfaces (outer hair layer) on top!
        for (int pass = 0; pass < 2; pass++)
        {
            var pipeline = _pipeline.GetPipeline(pass == 0 ? HairCardSoftBackPipeline : HairCardSoftFrontPipeline);
            _vulkan.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipeline.Pipeline);
            _vulkan.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, pipeline.PipelineLayout, 0, 2, sets, 0, null);
            Buffer indexed = default;

            for (int i = 0; i < scene.HairDraws.Count; i++)
            {
                var hd = scene.HairDraws[i];
                var pc = new HairPushConstants
                {
                    ViewProjection = viewProjection,
                    HairRootColor = new Vector4(hd.Hair.RootColor, hd.Hair.Curl),
                    HairTipColor = new Vector4(hd.Hair.TipColor, _clothTime),
                    HairWind = new Vector4(hd.Wind, 0.92f),
                    HairCamera = cameraAndExposure,
                };
                _vulkan.Vk.CmdPushConstants(cmd, pipeline.PipelineLayout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, (uint)sizeof(HairPushConstants), &pc);
                DrawMesh(cmd, hd.MeshId, 1, hd.InstanceIndex, ref indexed);
            }
        }
    }

    /// <summary>Whether anything in a space that was gathered this frame has glass on it.</summary>
    public bool HasGlass(int slot)
    {
        if (!_scenes.TryGetValue(slot, out var scene)) return false;
        var batches = scene.Batches;
        for (int i = 0; i < batches.Count; i++)
            if (batches[i].Glass) return true;
        return false;
    }

    /// <summary>Draws the glass of a space that was gathered this frame into the glass buffer that is bound, as <see cref="Draw"/> does the rest.</summary>
    public void DrawGlass(CommandBuffer cmd, int slot, in Vector3D<double> eye, in Matrix4X4<double> fromEye)
    {
        if (!_scenes.TryGetValue(slot, out var scene)) return;
        _glassBatches.Clear();
        var batches = scene.Batches;
        for (int i = 0; i < batches.Count; i++)
            if (batches[i].Glass) _glassBatches.Add(batches[i]);
        if (_glassBatches.Count > 0)
            DrawMeshes(cmd, GlassPipeline, _glassBatches, (Matrix4X4.CreateTranslation(scene.Origin - eye) * fromEye).ToFloat());
    }

    private unsafe void DrawMeshes(CommandBuffer cmd, string shader, List<Batch> batches, Matrix4x4 viewProjection, bool skipGlassOnly = false)
    {
        DescriptorSet boundMat = _material.DefaultMaterialDescriptorSet;
        DescriptorSet* sets = stackalloc DescriptorSet[3];
        sets[0] = boundMat;
        sets[1] = _gbuffer.SkinningDescriptorSet;
        sets[2] = _material.SurfaceMaterialDescriptorSet; // material slots + detail/effect texture arrays
        var pipeline = Bind(cmd, shader, &viewProjection);
        _vulkan.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, pipeline.PipelineLayout, 0, 3, sets, 0, null);
        Buffer indexed = default;
        for (int i = 0; i < batches.Count; i++)
        {
            var batch = batches[i];
            if (skipGlassOnly && batch.GlassOnly) continue;
            if (batch.Material.Handle != boundMat.Handle && batch.Material.Handle != 0)
            {
                boundMat = batch.Material;
                var m = boundMat;
                _vulkan.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, pipeline.PipelineLayout, 0, 1, &m, 0, null);
            }
            DrawMesh(cmd, batch.MeshId, batch.Count, batch.FirstInstance, ref indexed);
        }
    }

    /// <summary>
    /// Draws procedural shell-textured fur layers outer-to-inner with distance-scaled shell counts so close creatures
    /// show lush clumped 3D fur (~0.10-0.25 ms) and distant creatures drop cleanly to 0 shells past 19 m.
    /// </summary>
    private unsafe void DrawFurShells(CommandBuffer cmd, List<FurDraw> draws, Matrix4x4 viewProjection)
    {
        var pipeline = _pipeline.GetPipeline(FurShellPipeline);
        _vulkan.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipeline.Pipeline);
        DescriptorSet boundMat = _material.DefaultMaterialDescriptorSet;
        DescriptorSet* sets = stackalloc DescriptorSet[3];
        sets[0] = boundMat;
        sets[1] = _gbuffer.SkinningDescriptorSet;
        sets[2] = _material.SurfaceMaterialDescriptorSet;
        _vulkan.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, pipeline.PipelineLayout, 0, 3, sets, 0, null);
        Buffer indexed = default;

        for (int i = 0; i < draws.Count; i++)
        {
            var fd = draws[i];
            float dist = MathF.Sqrt(MathF.Max(0f, fd.DistSq));
            int maxS = Math.Clamp(fd.Fur.MaxShells, 4, 24);
            int shells = dist < 5.5f ? maxS : (dist < 11.5f ? Math.Max(4, maxS / 2) : (dist < 18.5f ? 4 : 0));
            if (shells <= 0) continue;

            if (fd.Material.Handle != boundMat.Handle && fd.Material.Handle != 0)
            {
                boundMat = fd.Material;
                var m = boundMat;
                _vulkan.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, pipeline.PipelineLayout, 0, 1, &m, 0, null);
            }

            var pc = new FurPushConstants
            {
                ViewProjection = viewProjection,
                FurGeom = new Vector4(fd.Fur.Length, fd.Fur.Density, fd.Fur.Clumpiness, fd.Fur.Droop),
                FurColor = new Vector4(fd.Fur.TipColor, fd.Fur.TipMix),
                FurWind = new Vector4(fd.Wind, 0.24f),
            };

            // Draw outer-to-inner so outer fur tips write depth first and reject occluded inner layers!
            for (int s = shells - 1; s >= 0; s--)
            {
                pc.FurShell = new Vector4(s, shells, fd.Fur.Thickness, _clothTime);
                _vulkan.Vk.CmdPushConstants(cmd, pipeline.PipelineLayout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, (uint)sizeof(FurPushConstants), &pc);
                DrawMesh(cmd, fd.MeshId, 1, fd.InstanceIndex, ref indexed);
            }
        }
    }

    private unsafe void DrawHairCards(CommandBuffer cmd, List<HairDraw> draws, Matrix4x4 viewProjection)
    {
        var pipeline = _pipeline.GetPipeline(HairCardPipeline);
        _vulkan.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipeline.Pipeline);
        DescriptorSet boundMat = _material.DefaultMaterialDescriptorSet;
        DescriptorSet* sets = stackalloc DescriptorSet[3];
        sets[0] = boundMat;
        sets[1] = _gbuffer.SkinningDescriptorSet;
        sets[2] = _material.SurfaceMaterialDescriptorSet;
        _vulkan.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, pipeline.PipelineLayout, 0, 3, sets, 0, null);
        Buffer indexed = default;

        for (int i = 0; i < draws.Count; i++)
        {
            var hd = draws[i];
            if (hd.Material.Handle != boundMat.Handle && hd.Material.Handle != 0)
            {
                boundMat = hd.Material;
                var m = boundMat;
                _vulkan.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, pipeline.PipelineLayout, 0, 1, &m, 0, null);
            }
            var pc = new HairPushConstants
            {
                ViewProjection = viewProjection,
                HairRootColor = new Vector4(hd.Hair.RootColor, hd.Hair.Curl),
                HairTipColor = new Vector4(hd.Hair.TipColor, _clothTime),
                HairWind = new Vector4(hd.Wind, 0.92f),
                HairCamera = new Vector4(0f, 0f, 0f, 1f),
            };
            _vulkan.Vk.CmdPushConstants(cmd, pipeline.PipelineLayout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, (uint)sizeof(HairPushConstants), &pc);
            DrawMesh(cmd, hd.MeshId, 1, hd.InstanceIndex, ref indexed);
        }
    }

    private unsafe VulkanPipelineBuilder Bind(CommandBuffer cmd, string id, Matrix4x4* viewProjection, ShaderStageFlags pushStages = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit)
    {
        var pipeline = _pipeline.GetPipeline(id);
        _vulkan.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipeline.Pipeline);
        _vulkan.Vk.CmdPushConstants(cmd, pipeline.PipelineLayout, pushStages, 0, (uint)sizeof(Matrix4x4), viewProjection);
        return pipeline;
    }

    /// <param name="indices">The index buffer that is bound. Patches of ground all have the same one.</param>
    private unsafe void DrawMesh(CommandBuffer cmd, uint meshId, uint count, uint firstInstance, ref Buffer indices)
    {
        if (_mesh.GetMesh(meshId) is not { } mesh) return;
        Buffer vertices = mesh.VertexBuffer;
        ulong offset = 0;
        _vulkan.Vk.CmdBindVertexBuffers(cmd, 0, 1, &vertices, &offset);
        if (indices.Handle != mesh.IndexBuffer.Handle)
        {
            indices = mesh.IndexBuffer;
            _vulkan.Vk.CmdBindIndexBuffer(cmd, indices, 0, IndexType.Uint32);
        }
        _vulkan.Vk.CmdDrawIndexed(cmd, mesh.IndexCount, count, 0, 0, firstInstance);
    }

    private void Warn(ref bool warned, string message)
    {
        if (warned) return;
        warned = true;
        LogWarning(message);
    }
}
