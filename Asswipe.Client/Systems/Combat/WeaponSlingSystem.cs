using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Renders and simulates live dynamic 2-point tactical weapon slings (connecting each weapon's exact
/// <c>SlingFront</c> muzzle/front-sight swivel and <c>SlingRear</c> buttstock swivel) using an 18-node
/// PBD webbing solver (<see cref="WeaponSlingModel"/>) with zero per-frame GPU allocation and exact
/// torso/neck/head/shoulder non-clipping capsule push-out!
/// </summary>
public sealed class WeaponSlingSystem : EntitySystem
{
    [Dependency] private VulkanMeshManager _meshes = default!;
    [Dependency] private WeaponPlacementSystem _weapons = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 42; // Right after WeaponPlacementSystem (40) & ArmorPieceSystem (41)!

    private const int SegmentCount = WeaponSlingState.NodeCount - 1;
    private const string WebbingMeshKey = "ProceduralSlingWebbingSeg_v1";
    private const string SwivelMeshKey = "ProceduralSlingSwivel_v1";

    private sealed class SlingRigVisual
    {
        public WeaponSlingState Physics;
        public readonly Entity[] Segments = new Entity[SegmentCount];
        public Entity FrontSwivelEnt = Entity.Null;
        public Entity RearSwivelEnt = Entity.Null;
        public WeaponSlingTopology LastTopology;
        public bool Visible;
    }

    private readonly QueryDescription _rigQuery = new QueryDescription().WithAll<TransformComponent>();
    private readonly List<Entity> _candidates = new();
    private readonly Dictionary<Entity, SlingRigVisual> _slings = new();
    private readonly List<Entity> _stale = new();

    private uint _webbingMeshId;
    private uint _swivelMeshId;

    public void ResetWearer(Entity wearer)
    {
        if (_slings.TryGetValue(wearer, out var vis))
            vis.Physics.Initialized = false;
    }

    public override void Update(float deltaTime)
    {
        float dt = Math.Clamp(deltaTime, 1e-4f, 0.033f);
        EnsureProceduralMeshes();
        if (_webbingMeshId == 0) return;

        _candidates.Clear();
        Core.World.Query(in _rigQuery, (Entity e) =>
        {
            if (e.Has<WeaponHandlingComponent>() || e.Has<NaturalWeaponsComponent>())
                _candidates.Add(e);
        });

        Span<SlingBodyCapsule> capsules = stackalloc SlingBodyCapsule[7];

        foreach (var rig in _candidates)
        {
            if (!SkeletonHierarchy.IsAlive(rig)) continue;
            if (!TryResolveActiveSlingEndpoints(rig, out var def, out var slingEnt, out var frontWorld, out var rearWorld,
                out var topology, out float loopOpen, out float slack, out bool snapEq))
            {
                if (_slings.TryGetValue(rig, out var existing) && existing.Visible)
                    HideVisual(existing);
                continue;
            }

            if (!_slings.TryGetValue(rig, out var vis))
                _slings[rig] = vis = new SlingRigVisual();
            EnsureVisualEntities(vis, slingEnt);

            ref readonly var rt = ref rig.Get<TransformComponent>();
            Quaternion rigRot = rt.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(rt.Rotation) : Quaternion.Identity;
            Quaternion invRigRot = Quaternion.Inverse(rigRot);

            Vector3 frontChar = Vector3.Transform((frontWorld - rt.Position).ToFloat(), invRigRot);
            Vector3 rearChar = Vector3.Transform((rearWorld - rt.Position).ToFloat(), invRigRot);

            int capCount = BuildBodyCapsulesInCharSpace(rig, rt.Position, invRigRot, capsules, out Vector3 torsoCenter, out Vector3 shL, out Vector3 shR, out Vector3 headTop);

            bool topoChanged = vis.LastTopology != topology;
            vis.LastTopology = topology;

            WeaponSlingModel.Step(
                ref vis.Physics,
                dt,
                frontChar,
                rearChar,
                topology,
                loopOpen,
                slack,
                capsules[..capCount],
                torsoCenter,
                headTop,
                snapToEquilibrium: snapEq || topoChanged,
                shoulderLOverride: shL,
                shoulderROverride: shR);

            var nodes = vis.Physics.Nodes!;
            // Place 17 overlapping tactical webbing segments cleanly along the solved 18-node ribbon!
            for (int i = 0; i < SegmentCount; i++)
            {
                Vector3 aChar = nodes[i];
                Vector3 bChar = nodes[i + 1];
                Vector3 dChar = bChar - aChar;
                float segLen = dChar.Length();
                if (segLen < 1e-5f) segLen = 1e-5f;
                Vector3 dirChar = dChar / segLen;
                Vector3 normChar = WeaponSlingModel.ComputeSegmentNormal(nodes, i, torsoCenter, topology);

                Vector3 midChar = (aChar + bChar) * 0.5f;
                Vector3D<double> midWorld = rt.Position + Vector3.Transform(midChar, rigRot).ToDouble();
                Quaternion segRotChar = HolsterSystem.LookRotation(dirChar, normChar);
                Quaternion segRotWorld = Quaternion.Normalize(Quaternion.Concatenate(segRotChar, rigRot));

                ref var st = ref vis.Segments[i].Get<TransformComponent>();
                st.Position = midWorld;
                st.Rotation = segRotWorld;
                // Slight 14% overlap at each node eliminates every gap around tight torso/shoulder bends!
                st.Scale = new Vector3(1f, 1f, segLen * 1.14f);
                st.WorldMatrix = st.LocalMatrix;
            }

            // Place steel swivel loops right on the front & rear weapon attachment points!
            PlaceSwivel(vis.FrontSwivelEnt, frontWorld, Quaternion.Normalize(Quaternion.Concatenate(
                HolsterSystem.LookRotation(NormalizeSafe(nodes[1] - nodes[0], Vector3.UnitY), Vector3.UnitZ), rigRot)));
            PlaceSwivel(vis.RearSwivelEnt, rearWorld, Quaternion.Normalize(Quaternion.Concatenate(
                HolsterSystem.LookRotation(NormalizeSafe(nodes[SegmentCount - 1] - nodes[SegmentCount], Vector3.UnitY), Vector3.UnitZ), rigRot)));
            vis.Visible = true;
        }

        // Clean up despawned wearers
        _stale.Clear();
        foreach (var k in _slings.Keys)
            if (!SkeletonHierarchy.IsAlive(k)) _stale.Add(k);
        foreach (var k in _stale)
        {
            DestroyVisual(_slings[k]);
            _slings.Remove(k);
        }
    }

    private bool TryResolveActiveSlingEndpoints(
        Entity rig,
        out WeaponDefinitionPrototype? def,
        out Entity slingAttachmentEnt,
        out Vector3D<double> frontWorld,
        out Vector3D<double> rearWorld,
        out WeaponSlingTopology topology,
        out float loopOpen,
        out float slack,
        out bool snapEquilibrium)
    {
        def = null;
        slingAttachmentEnt = Entity.Null;
        frontWorld = default;
        rearWorld = default;
        topology = WeaponSlingTopology.CrossBodyFront;
        loopOpen = 0f;
        slack = 0.08f;
        snapEquilibrium = false;

        // 1. Active WeaponHandlingComponent (editor preview OR live slinging/handling!)
        //    STRICTLY opt-in: live weapons ONLY render a sling when a RifleSling (WeaponAttachmentKind.Sling) entity is
        //    actually mounted on the weapon! Editor previews only render a sling when wh.HasSling is explicitly enabled.
        if (rig.Has<WeaponHandlingComponent>())
        {
            ref readonly var wh = ref rig.Get<WeaponHandlingComponent>();
            if (wh.HasSolvedWeaponPose)
            {
                string? wid = wh.PreviewOverride ? wh.PreviewWeaponId : null;
                Entity activeItem = Entity.Null;
                if (rig.Has<NaturalWeaponsComponent>())
                {
                    var wv = new WeaponView(rig);
                    if (wv.Current >= 0)
                    {
                        if (string.IsNullOrEmpty(wid)) wid = wv.IdAt(wv.Current);
                        activeItem = wv.ItemAt(wv.Current) ?? Entity.Null;
                    }
                    if (activeItem == Entity.Null) activeItem = wv.Held;
                }
                bool mounted = SkeletonHierarchy.IsAlive(activeItem)
                    && WeaponPlacementSystem.TryGetAttachmentEntity(activeItem, WeaponAttachmentKind.Sling, out slingAttachmentEnt);
                bool allowSling = wh.PreviewOverride ? (wh.HasSling || mounted) : mounted;
                if (!allowSling) return false;

                def = !string.IsNullOrEmpty(wid) ? Proto.TryIndex<WeaponDefinitionPrototype>(wid) : null;
                var geom = WeaponHandlingGeometry.Resolve(def);
                if (!geom.HasTwoPointSling) return false;

                ref readonly var rt = ref rig.Get<TransformComponent>();
                Quaternion rigRot = rt.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(rt.Rotation) : Quaternion.Identity;
                Vector3D<double> wPos = rt.Position + Vector3.Transform(wh.SolvedWeaponPosChar, rigRot).ToDouble();
                Quaternion wRot = Quaternion.Normalize(Quaternion.Concatenate(wh.SolvedWeaponRotChar, rigRot));
                frontWorld = wPos + Vector3.Transform(geom.SlingFrontLocal, wRot).ToDouble();
                rearWorld = wPos + Vector3.Transform(geom.SlingRearLocal, wRot).ToDouble();
                topology = wh.SlingTopology;
                loopOpen = wh.SlingLoopOpen;
                slack = wh.SlingSlack;
                snapEquilibrium = wh.PreviewOverride;
                return true;
            }
        }

        // 2. Live placed weapons: ONLY render the 2-point sling when THAT weapon entity has a mounted RifleSling attachment!
        var placed = _weapons.Placed(rig);
        if (placed.Count == 0 || !rig.Has<NaturalWeaponsComponent>()) return false;
        var weapons = new WeaponView(rig);
        for (int i = 0; i < placed.Count; i++)
        {
            var p = placed[i];
            if (p.Where == WeaponPlacementSystem.Where.Hidden) continue;
            Entity item = weapons.ItemAt(p.Slot) ?? Entity.Null;
            if (!SkeletonHierarchy.IsAlive(item) ||
                !WeaponPlacementSystem.TryGetAttachmentEntity(item, WeaponAttachmentKind.Sling, out slingAttachmentEnt))
                continue;

            var cand = Proto.TryIndex<WeaponDefinitionPrototype>(p.Weapon);
            if (cand == null) continue;
            var geom = WeaponHandlingGeometry.Resolve(cand);

            def = cand;
            frontWorld = p.ToWorld(geom.SlingFrontLocal);
            rearWorld = p.ToWorld(geom.SlingRearLocal);
            topology = p.Where == WeaponPlacementSystem.Where.Holstered
                ? WeaponSlingTopology.CrossBodyBack
                : WeaponSlingTopology.CrossBodyFront;
            slack = p.Where == WeaponPlacementSystem.Where.Holstered ? 0.02f : 0.12f;
            return true;
        }
        return false;
    }

    private static int BuildBodyCapsulesInCharSpace(
        Entity rig, Vector3D<double> rigPos, Quaternion invRigRot,
        Span<SlingBodyCapsule> into, out Vector3 torsoCenter, out Vector3 shL, out Vector3 shR, out Vector3 headTop)
    {
        var bones = SkeletonHierarchy.BoneMap(rig);
        Vector3 ToChar(Entity b)
        {
            var wm = b.Has<TransformComponent>() ? b.Get<TransformComponent>().WorldMatrix : default;
            if (wm.M44 == 0.0) wm = SkeletonHierarchy.ComputeWorldMatrix(b);
            return Vector3.Transform((wm.GetTranslation() - rigPos).ToFloat(), invRigRot);
        }

        Vector3 hips = bones.TryGetValue("hips", out var bHips) && SkeletonHierarchy.IsAlive(bHips) ? ToChar(bHips) : new Vector3(0f, 0.96f, 0f);
        Vector3 chest = bones.TryGetValue("chest", out var bChest) && SkeletonHierarchy.IsAlive(bChest) ? ToChar(bChest) : new Vector3(0f, 1.32f, 0f);
        Vector3 neck = bones.TryGetValue("neck", out var bNeck) && SkeletonHierarchy.IsAlive(bNeck) ? ToChar(bNeck) : new Vector3(0f, 1.50f, 0f);
        Vector3 head = bones.TryGetValue("head", out var bHead) && SkeletonHierarchy.IsAlive(bHead) ? ToChar(bHead) : new Vector3(0f, 1.62f, 0f);

        torsoCenter = Vector3.Lerp(hips, chest, 0.62f);
        headTop = head + new Vector3(0f, 0.14f, 0f);

        int n = 0;
        // 1. Central torso (hips -> upper chest, full ribcage/pectoral depth so strap rides 100% flush ON skin/armor!)
        into[n++] = new SlingBodyCapsule(hips + new Vector3(0f, 0.04f, 0.01f), chest + new Vector3(0f, 0.08f, 0.01f), 0.192f);
        // 2. Upper ribcage / scapula breadth bar so diagonal front & back straps clear pectorals & shoulder blades cleanly!
        into[n++] = new SlingBodyCapsule(chest + new Vector3(+0.09f, 0.04f, 0.01f), chest + new Vector3(-0.09f, 0.04f, 0.01f), 0.178f);
        // 3. Shoulder breadth bar (left shoulder <-> right shoulder) so webbing sits cleanly ON TOP of clavicles/deltoids!
        shL = bones.TryGetValue("upper_arm.L", out var uaL) && SkeletonHierarchy.IsAlive(uaL) ? ToChar(uaL) : chest + new Vector3(+0.18f, 0.14f, 0f);
        shR = bones.TryGetValue("upper_arm.R", out var uaR) && SkeletonHierarchy.IsAlive(uaR) ? ToChar(uaR) : chest + new Vector3(-0.18f, 0.14f, 0f);
        into[n++] = new SlingBodyCapsule(shL, shR, 0.118f);
        // 3. Neck & Skull (prevents overhead sling throw from ever slicing through face/head!)
        into[n++] = new SlingBodyCapsule(neck, headTop, 0.115f);
        // 4. Left & right upper arms (keeps diagonal sling cleanly seated in armpit/shoulder pocket!)
        if (bones.TryGetValue("forearm.L", out var faL) && SkeletonHierarchy.IsAlive(faL))
            into[n++] = new SlingBodyCapsule(shL, ToChar(faL), 0.062f);
        if (bones.TryGetValue("forearm.R", out var faR) && SkeletonHierarchy.IsAlive(faR))
            into[n++] = new SlingBodyCapsule(shR, ToChar(faR), 0.062f);
        return n;
    }

    private void EnsureProceduralMeshes()
    {
        if (_webbingMeshId == 0)
            _webbingMeshId = _meshes.GetOrMake(WebbingMeshKey, BuildWebbingSegmentMesh);
        if (_swivelMeshId == 0)
            _swivelMeshId = _meshes.GetOrMake(SwivelMeshKey, BuildSwivelMesh);
    }

    private void EnsureVisualEntities(SlingRigVisual vis, Entity slingAttachmentEnt)
    {
        // Inherit webbing & hardware colors from the mounted RifleSling entity when available; fallback to olive-drab cordura!
        var strapSlot = new MaterialSlot { Type = SurfaceMaterial.Leather, ColorA = new Vector3(0.24f, 0.25f, 0.16f), ColorB = new Vector3(0.19f, 0.20f, 0.13f), ColorC = new Vector3(0.14f, 0.15f, 0.10f) };
        var metalSlot = new MaterialSlot { Type = SurfaceMaterial.Metal, ColorA = new Vector3(0.18f, 0.19f, 0.21f), ColorB = new Vector3(0.13f, 0.14f, 0.16f), ColorC = new Vector3(0.09f, 0.10f, 0.11f) };
        if (SkeletonHierarchy.IsAlive(slingAttachmentEnt) && slingAttachmentEnt.Has<MaterialComponent>() &&
            slingAttachmentEnt.Get<MaterialComponent>().Slots is { Count: > 0 } attSlots)
        {
            strapSlot = attSlots[0];
            if (attSlots.Count > 1) metalSlot = attSlots[1];
        }
        var strapMat = new List<MaterialSlot> { strapSlot };
        var metalMat = new List<MaterialSlot> { metalSlot };

        for (int i = 0; i < SegmentCount; i++)
        {
            if (SkeletonHierarchy.IsAlive(vis.Segments[i])) continue;
            var seg = SpawnEntity();
            AddComponent(seg, new TransformComponent { Scale = Vector3.One });
            AddComponent(seg, new RenderMeshComponent { MeshId = _webbingMeshId });
            AddComponent(seg, new MaterialComponent { Slots = new List<MaterialSlot>(strapMat) });
            vis.Segments[i] = seg;
        }
        if (!SkeletonHierarchy.IsAlive(vis.FrontSwivelEnt))
        {
            vis.FrontSwivelEnt = SpawnEntity();
            AddComponent(vis.FrontSwivelEnt, new TransformComponent { Scale = Vector3.One });
            AddComponent(vis.FrontSwivelEnt, new RenderMeshComponent { MeshId = _swivelMeshId });
            AddComponent(vis.FrontSwivelEnt, new MaterialComponent { Slots = new List<MaterialSlot>(metalMat) });
        }
        if (!SkeletonHierarchy.IsAlive(vis.RearSwivelEnt))
        {
            vis.RearSwivelEnt = SpawnEntity();
            AddComponent(vis.RearSwivelEnt, new TransformComponent { Scale = Vector3.One });
            AddComponent(vis.RearSwivelEnt, new RenderMeshComponent { MeshId = _swivelMeshId });
            AddComponent(vis.RearSwivelEnt, new MaterialComponent { Slots = new List<MaterialSlot>(metalMat) });
        }
    }

    private static void PlaceSwivel(Entity ent, Vector3D<double> pos, Quaternion rot)
    {
        if (!SkeletonHierarchy.IsAlive(ent)) return;
        ref var t = ref ent.Get<TransformComponent>();
        t.Position = pos;
        t.Rotation = rot;
        t.Scale = Vector3.One;
        t.WorldMatrix = t.LocalMatrix;
    }

    private static void HideVisual(SlingRigVisual vis)
    {
        for (int i = 0; i < SegmentCount; i++)
            if (SkeletonHierarchy.IsAlive(vis.Segments[i]))
                vis.Segments[i].Get<TransformComponent>().WorldMatrix = Matrix4X4.CreateScale(0d);
        if (SkeletonHierarchy.IsAlive(vis.FrontSwivelEnt))
            vis.FrontSwivelEnt.Get<TransformComponent>().WorldMatrix = Matrix4X4.CreateScale(0d);
        if (SkeletonHierarchy.IsAlive(vis.RearSwivelEnt))
            vis.RearSwivelEnt.Get<TransformComponent>().WorldMatrix = Matrix4X4.CreateScale(0d);
        vis.Visible = false;
    }

    private void DestroyVisual(SlingRigVisual vis)
    {
        for (int i = 0; i < SegmentCount; i++)
            if (SkeletonHierarchy.IsAlive(vis.Segments[i])) DespawnEntity(vis.Segments[i]);
        if (SkeletonHierarchy.IsAlive(vis.FrontSwivelEnt)) DespawnEntity(vis.FrontSwivelEnt);
        if (SkeletonHierarchy.IsAlive(vis.RearSwivelEnt)) DespawnEntity(vis.RearSwivelEnt);
    }

    /// <summary>Builds a 3.4cm wide × 6mm thick × 1m long unit tactical nylon webbing strip along +Z (flat face normal +Y).</summary>
    private static MeshData BuildWebbingSegmentMesh() => BuildBoxMesh(halfX: 0.017f, halfY: 0.0032f, halfZ: 0.50f);

    /// <summary>Builds a compact steel sling swivel buckle (3.6cm × 1.2cm × 2.0cm) mounted cleanly at Front/Rear swivels.</summary>
    private static MeshData BuildSwivelMesh() => BuildBoxMesh(halfX: 0.018f, halfY: 0.006f, halfZ: 0.010f);

    private static MeshData BuildBoxMesh(float halfX, float halfY, float halfZ)
    {
        var verts = new List<Vertex>(24);
        var inds = new List<uint>(36);
        Vector2 slotUv = Vertex.SlotUv(0, 1);

        void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 n)
        {
            uint start = (uint)verts.Count;
            verts.Add(MakeVert(a, n, new Vector2(0, 0), slotUv));
            verts.Add(MakeVert(b, n, new Vector2(1, 0), slotUv));
            verts.Add(MakeVert(c, n, new Vector2(1, 1), slotUv));
            verts.Add(MakeVert(d, n, new Vector2(0, 1), slotUv));
            inds.Add(start); inds.Add(start + 1); inds.Add(start + 2);
            inds.Add(start); inds.Add(start + 2); inds.Add(start + 3);
        }

        Vector3 p000 = new(-halfX, -halfY, -halfZ), p100 = new(halfX, -halfY, -halfZ);
        Vector3 p110 = new(halfX, halfY, -halfZ), p010 = new(-halfX, halfY, -halfZ);
        Vector3 p001 = new(-halfX, -halfY, halfZ), p101 = new(halfX, -halfY, halfZ);
        Vector3 p111 = new(halfX, halfY, halfZ), p011 = new(-halfX, halfY, halfZ);

        Quad(p011, p111, p110, p010, Vector3.UnitY);   // +Y (top webbing face)
        Quad(p000, p100, p101, p001, -Vector3.UnitY);  // -Y (bottom webbing face)
        Quad(p101, p100, p110, p111, Vector3.UnitX);   // +X edge
        Quad(p000, p001, p011, p010, -Vector3.UnitX);  // -X edge
        Quad(p001, p101, p111, p011, Vector3.UnitZ);   // +Z cap
        Quad(p100, p000, p010, p110, -Vector3.UnitZ);  // -Z cap

        return new MeshData(verts.ToArray(), inds.ToArray(), null);
    }

    private static Vertex MakeVert(Vector3 p, Vector3 n, Vector2 uv, Vector2 slotUv) => new()
    {
        Position = p,
        Normal = n,
        TexCoord = uv,
        Color = Vector4.One,
        BoneIndices = new Vector4D<uint>(0, 0, 0, 0),
        BoneWeights = new Vector4(1f, 0f, 0f, 0f),
        UV1 = slotUv,
        UV2 = uv,
    };

    private static Vector3 NormalizeSafe(Vector3 v, Vector3 fallback) =>
        v.LengthSquared() > 1e-8f ? Vector3.Normalize(v) : fallback;
}
