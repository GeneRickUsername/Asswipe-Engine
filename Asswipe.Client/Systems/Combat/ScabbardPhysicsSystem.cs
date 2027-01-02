using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Components;
using Asswipe.Client.Graphics.Clothing;
using Asswipe.Client.Managers;
using Asswipe.Client.Systems.Hands;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Clothing;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Dynamic hip-scabbard pendulum &amp; thigh/leg capsule collision avoidance system.
/// Runs at PostPhysics / 35 (after IK &amp; Animation, right BEFORE InventorySystem/WeaponPlacementSystem/ArmorPieceSystem)
/// so the procedural Clothing <c>SwordScabbard</c> (hollow sheath + <see cref="HardPart"/> locket, chape, suspension bands,
/// and raised embossing plaques), the stowed 3D sword inside it, and the draw/stow bore extraction axis all swing together
/// with real inertia, gravity, Saya-biki pullback, exact 0° blade-to-throat alignment, and ZERO leg/thigh clipping!
/// </summary>
public sealed class ScabbardPhysicsSystem : EntitySystem
{
    [Dependency] private ArmorPieceSystem _pieces = default!;
    [Dependency] private VulkanMeshManager _meshes = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 35;

    private const string DefaultScabbardPrototype = "SwordScabbard";
    private const string FallbackScabbardMeshPath = "Assets/Models/Armor/Placeholders/sword_scabbard.glb";

    private readonly QueryDescription _containers = new QueryDescription()
        .WithAll<ArmorPieceComponent, ContainerComponent>();

    private sealed class HardVisual
    {
        public Entity Entity;
        public Vector3 BoreOffset;
        public Quaternion BoreRot;
        public Vector3 Scale;
    }

    private sealed class DynamicScabbard
    {
        public Entity Visual = Entity.Null;
        public readonly List<HardVisual> Fittings = new();
        public bool Procedural;
        public ScabbardSpringState Spring;
        public Quaternion DeltaRot = Quaternion.Identity;
        public Vector3 HingeLocal = ScabbardPhysicsModel.DefaultHingeLocal;
    }

    private readonly List<Entity> _piecesList = new();
    private readonly Dictionary<Entity, DynamicScabbard> _scabbards = new();
    private readonly List<Entity> _stale = new();
    private uint _cachedSheathMeshId;

    /// <summary>
    /// Returns the live hip-piece-local hanger hinge and dynamic pendulum/collision rotation for a worn scabbard
    /// container piece so <see cref="Asswipe.Client.Systems.Inventory.InventorySystem.TrySlotWorld"/> keeps the stowed
    /// sword and holster bore 100% locked inside the moving scabbard!
    /// </summary>
    public bool TryGetDynamicOffset(Entity containerPiece, out Vector3 hingeLocal, out Quaternion deltaRot)
    {
        if (_scabbards.TryGetValue(containerPiece, out var dyn))
        {
            hingeLocal = dyn.HingeLocal;
            deltaRot = dyn.DeltaRot;
            return true;
        }
        hingeLocal = ScabbardPhysicsModel.DefaultHingeLocal;
        deltaRot = Quaternion.Identity;
        return false;
    }

    /// <summary>Resets a wearer's scabbard spring state cleanly (e.g., when Procedural Motion Editor switches poses).</summary>
    public void ResetWearer(Entity wearer)
    {
        foreach (var (piece, dyn) in _scabbards)
        {
            if (SkeletonHierarchy.IsAlive(piece) && piece.Has<ArmorPieceComponent>() && piece.Get<ArmorPieceComponent>().Wearer == wearer)
                dyn.Spring = default;
        }
    }

    public override void Update(float deltaTime)
    {
        float dt = Math.Clamp(deltaTime, 1e-4f, 0.04f);
        _piecesList.Clear();
        Core.World.Query(in _containers, (Entity e) => _piecesList.Add(e));

        Span<ScabbardColliderCapsule> capsules = stackalloc ScabbardColliderCapsule[5];

        foreach (var piece in _piecesList)
        {
            if (!SkeletonHierarchy.IsAlive(piece)) continue;
            ref readonly var ap = ref piece.Get<ArmorPieceComponent>();
            ref readonly var cont = ref piece.Get<ContainerComponent>();
            if (!HasScabbardSlot(in cont)) continue;

            if (!_scabbards.TryGetValue(piece, out var dyn))
                _scabbards[piece] = dyn = new DynamicScabbard();

            EnsureVisual(piece, dyn);

            // Dropped/unworn belt lying on ground: attach scabbard rigidly at rest angle to the belt piece.
            if (ap.Wearer == Entity.Null || !SkeletonHierarchy.IsAlive(ap.Wearer) || !_pieces.TryWornPose(in ap, out var piecePos, out var pieceRot))
            {
                dyn.DeltaRot = Quaternion.Identity;
                if (SkeletonHierarchy.IsAlive(dyn.Visual) && piece.Has<TransformComponent>())
                {
                    ref readonly var pt = ref piece.Get<TransformComponent>();
                    Quaternion pr = pt.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(pt.Rotation) : Quaternion.Identity;
                    Vector3 ps = ArmorSocket.SafeScaleOf(pt.Scale);
                    PlaceVisuals(dyn, pt.Position, pr, ps);
                }
                continue;
            }

            // Authentic historical carry side: BOTH Western Longsword cross-draw AND Eastern Iaido wear the scabbard
            // on the LEFT hip (+X) for right-handed fighters (mirroring to Right hip -X only for left-handed fighters)!
            bool leftHanded = ap.Wearer.Has<NaturalWeaponsComponent>()
                && NaturalWeaponsComponent.LeadsLeft(ap.Wearer);
            Vector3 baseHinge = leftHanded
                ? new Vector3(-ScabbardPhysicsModel.DefaultHingeLocal.X, ScabbardPhysicsModel.DefaultHingeLocal.Y, ScabbardPhysicsModel.DefaultHingeLocal.Z)
                : ScabbardPhysicsModel.DefaultHingeLocal;
            if (MathF.Sign(baseHinge.X) != MathF.Sign(dyn.HingeLocal.X))
                dyn.Spring = default;

            Vector3 pieceScale = ArmorSocket.SafeScaleOf(ap.WornScale);

            // Gather live thigh, shin, and pelvis capsules in hip/belt local frame for exact zero-clipping avoidance!
            int capCount = BuildLegCapsulesInHipSpace(ap.Wearer, piecePos, pieceRot, capsules);

            float drawTilt = DrawPhysics.ActiveScabbardTiltRad(ap.Wearer);
            float sayaBiki = DrawPhysics.ActiveIaidoSayaBiki(ap.Wearer);

            // Shared off-hand draw/stow scabbard pose (exact same math as ParametricCombatModel so blade is 100% collinear with bore!)
            ScabbardHandControl handCtrl = default;
            if (ap.Wearer.Has<CombatStyleComponent>())
            {
                ref readonly var cs = ref ap.Wearer.Get<CombatStyleComponent>();
                if (cs.StanceWeight > 0.25f || cs.PreviewOverride)
                    handCtrl = ScabbardPhysicsModel.ComputeActiveDrawControl(cs.ActiveTechnique, cs.DrawStyle, cs.TechniquePhase, leftHanded);
            }

            // Solve 2-DOF pendulum + off-hand Saya-biki/cross-draw control + exact capsule push-out!
            dyn.DeltaRot = ScabbardPhysicsModel.Step(
                ref dyn.Spring,
                dt,
                piecePos.ToFloat(),
                pieceRot,
                -Vector3.UnitY,
                drawTilt,
                sayaBiki,
                capsules[..capCount],
                baseHinge * pieceScale,
                handCtrl);

            dyn.HingeLocal = baseHinge + dyn.Spring.HingeShiftLocal;
            PlaceVisuals(dyn, piecePos, pieceRot, pieceScale);
        }

        // Clean up despawned belts
        _stale.Clear();
        foreach (var k in _scabbards.Keys)
            if (!SkeletonHierarchy.IsAlive(k) || !k.Has<ArmorPieceComponent>()) _stale.Add(k);
        foreach (var k in _stale)
        {
            DespawnVisuals(_scabbards[k]);
            _scabbards.Remove(k);
        }
    }

    private static void PlaceVisuals(DynamicScabbard dyn, in Vector3D<double> piecePos, Quaternion pieceRot, Vector3 pieceScale)
    {
        if (!SkeletonHierarchy.IsAlive(dyn.Visual)) return;

        Vector3 scaledHinge = dyn.HingeLocal * pieceScale;
        if (dyn.Procedural)
        {
            // Exact 0° alignment with InventorySystem.TrySlotWorld: +Z = tubeDir, +Y = projected UnitY (blade edge & crossguard!)
            Vector3 tubeDir = Vector3.Normalize(Vector3.Transform(ScabbardPhysicsModel.RestTubeDirLocal, dyn.DeltaRot));
            Vector3 mouthLocal = scaledHinge + Vector3.Transform(ScabbardPhysicsModel.MouthOffsetLocal, dyn.DeltaRot);
            Quaternion boreLocalRot = HolsterSystem.LookRotation(tubeDir, Vector3.UnitY);

            Vector3D<double> mouthWorld = piecePos + Vector3.Transform(mouthLocal, pieceRot).ToDouble();
            Quaternion boreWorldRot = Quaternion.Normalize(Quaternion.Concatenate(boreLocalRot, pieceRot));

            ref var vt = ref dyn.Visual.Get<TransformComponent>();
            vt.Position = mouthWorld;
            vt.Rotation = boreWorldRot;
            vt.Scale = Vector3.One;
            vt.WorldMatrix = vt.LocalMatrix;

            for (int i = 0; i < dyn.Fittings.Count; i++)
            {
                var fit = dyn.Fittings[i];
                if (!SkeletonHierarchy.IsAlive(fit.Entity)) continue;
                ref var ft = ref fit.Entity.Get<TransformComponent>();
                ft.Position = mouthWorld + Vector3.Transform(fit.BoreOffset, boreWorldRot).ToDouble();
                ft.Rotation = Quaternion.Normalize(Quaternion.Concatenate(fit.BoreRot, boreWorldRot));
                ft.Scale = fit.Scale;
                ft.WorldMatrix = ft.LocalMatrix;
            }
        }
        else
        {
            Vector3D<double> hingeWorld = piecePos + Vector3.Transform(scaledHinge, pieceRot).ToDouble();
            ref var vt = ref dyn.Visual.Get<TransformComponent>();
            vt.Position = hingeWorld;
            vt.Rotation = Quaternion.Normalize(Quaternion.Concatenate(dyn.DeltaRot, pieceRot));
            vt.Scale = new Vector3(ScabbardPhysicsModel.ScabbardMeshScale);
            vt.WorldMatrix = vt.LocalMatrix;
        }
    }

    private void DespawnVisuals(DynamicScabbard dyn)
    {
        if (SkeletonHierarchy.IsAlive(dyn.Visual)) DespawnEntity(dyn.Visual);
        for (int i = 0; i < dyn.Fittings.Count; i++)
            if (SkeletonHierarchy.IsAlive(dyn.Fittings[i].Entity)) DespawnEntity(dyn.Fittings[i].Entity);
        dyn.Fittings.Clear();
    }

    private static bool HasScabbardSlot(in ContainerComponent cont)
    {
        if (cont.Slots == null) return false;
        for (int i = 0; i < cont.Slots.Count; i++)
            if (cont.Slots[i].Name.Contains("Scabbard", StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private void EnsureVisual(Entity beltPiece, DynamicScabbard dyn)
    {
        if (SkeletonHierarchy.IsAlive(dyn.Visual)) return;

        // Build procedural Clothing SwordScabbard (soft hollow sheath + hard locket, bands, chape, embossing) whenever defined!
        if (HardModel.Component<ClothingComponent>(DefaultScabbardPrototype, "Clothing", Proto) is { } clothing
            && clothing.WornSoft.FirstOrDefault(p => p.Value.Kind is SoftKind.Scabbard or SoftKind.Holster).Value is { } sheath)
        {
            if (_cachedSheathMeshId == 0)
            {
                var meshData = ClothScabbard.BuildStandalone(sheath);
                _cachedSheathMeshId = _meshes.UploadDynamicMesh(meshData.Vertices, meshData.Indices);
            }
            if (_cachedSheathMeshId != 0)
            {
                var vis = SpawnEntity();
                AddComponent(vis, new TransformComponent { Scale = Vector3.One });
                AddComponent(vis, new RenderMeshComponent { MeshId = _cachedSheathMeshId });
                AddComponent(vis, new MaterialComponent { Slots = [HardModel.Paint(sheath.Surface, sheath.Color, sheath.Accent, sheath.Dirt)] });
                dyn.Visual = vis;
                dyn.Procedural = true;

                // Convert each HardPart's hips-local pose into bore-local coordinates so locket/chape/bands/embossing swing in lockstep!
                Vector3 restMouthRelHips = ScabbardPhysicsModel.DefaultHingeLocal + ScabbardPhysicsModel.MouthOffsetLocal;
                Quaternion restBoreRot = ClothScabbard.BoreRotation(ScabbardPhysicsModel.RestTubeDirLocal);
                Quaternion invRestBore = Quaternion.Inverse(restBoreRot);

                foreach (var (_, part) in clothing.WornHard)
                {
                    var model = HardModel.Of(part, Proto);
                    if (model.Mesh.Length == 0) continue;
                    uint hardMeshId;
                    try { hardMeshId = _meshes.GetOrLoadMesh(model.Mesh, model.MeshOffset); }
                    catch { continue; }
                    if (hardMeshId == 0) continue;

                    Quaternion partRot = part.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(part.Rotation) : Quaternion.Identity;
                    Vector3 boreOffset = Vector3.Transform(part.Offset - restMouthRelHips, invRestBore);
                    Quaternion boreRot = Quaternion.Normalize(Quaternion.Concatenate(partRot, invRestBore));

                    var fitEntity = SpawnEntity();
                    AddComponent(fitEntity, new TransformComponent { Scale = part.Scale });
                    AddComponent(fitEntity, new RenderMeshComponent { MeshId = hardMeshId });
                    if (model.Slots is { Count: > 0 } hardSlots)
                        AddComponent(fitEntity, new MaterialComponent { Slots = new List<MaterialSlot>(hardSlots) });

                    dyn.Fittings.Add(new HardVisual
                    {
                        Entity = fitEntity,
                        BoreOffset = boreOffset,
                        BoreRot = boreRot,
                        Scale = part.Scale
                    });
                }
                return;
            }
        }

        // Legacy fallback if SwordScabbard prototype is missing
        var fallback = SpawnEntity();
        AddComponent(fallback, new TransformComponent { Scale = Vector3.One });
        AddComponent(fallback, new LoadMeshComponent { MeshPath = FallbackScabbardMeshPath });
        if (beltPiece.Has<MaterialComponent>() && beltPiece.Get<MaterialComponent>().Slots is { Count: > 0 } slots)
            AddComponent(fallback, new MaterialComponent { Slots = new List<MaterialSlot>(slots) });
        dyn.Visual = fallback;
        dyn.Procedural = false;
    }

    private static int BuildLegCapsulesInHipSpace(
        Entity wearer, Vector3D<double> piecePos, Quaternion pieceRot, Span<ScabbardColliderCapsule> into)
    {
        var bones = SkeletonHierarchy.BoneMap(wearer);
        if (bones.Count == 0) return 0;

        Quaternion invRot = Quaternion.Inverse(Quaternion.Normalize(pieceRot));
        Vector3 ToHip(Entity b)
        {
            var wm = b.Has<TransformComponent>() ? b.Get<TransformComponent>().WorldMatrix : default;
            if (wm.M44 == 0.0) wm = SkeletonHierarchy.ComputeWorldMatrix(b);
            return Vector3.Transform((wm.GetTranslation() - piecePos).ToFloat(), invRot);
        }

        int n = 0;
        // 1. Right thigh (primary scabbard neighbor!)
        if (bones.TryGetValue("thigh.R", out var thR) && bones.TryGetValue("shin.R", out var shR)
            && SkeletonHierarchy.IsAlive(thR) && SkeletonHierarchy.IsAlive(shR))
        {
            Vector3 a = ToHip(thR), b = ToHip(shR);
            into[n++] = new ScabbardColliderCapsule(a, b, 0.105f);
            if (bones.TryGetValue("foot.R", out var ftR) && SkeletonHierarchy.IsAlive(ftR))
                into[n++] = new ScabbardColliderCapsule(b, ToHip(ftR), 0.075f);
        }
        // 2. Left thigh & shin (matters during deep twists, O-Goshi, Roundhouse, and crossing legs!)
        if (bones.TryGetValue("thigh.L", out var thL) && bones.TryGetValue("shin.L", out var shL)
            && SkeletonHierarchy.IsAlive(thL) && SkeletonHierarchy.IsAlive(shL))
        {
            Vector3 a = ToHip(thL), b = ToHip(shL);
            into[n++] = new ScabbardColliderCapsule(a, b, 0.100f);
            if (bones.TryGetValue("foot.L", out var ftL) && SkeletonHierarchy.IsAlive(ftL))
                into[n++] = new ScabbardColliderCapsule(b, ToHip(ftL), 0.072f);
        }
        // 3. Pelvis / Glute volume (prevents scabbard from swinging inward into hips or buttocks)
        into[n++] = new ScabbardColliderCapsule(new Vector3(0f, -0.14f, -0.02f), new Vector3(0f, +0.06f, -0.01f), 0.145f);
        return n;
    }
}
