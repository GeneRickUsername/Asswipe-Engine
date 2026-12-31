using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Hands;
using Asswipe.Engine.Extensions;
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
/// so the hanging <c>sword_scabbard.glb</c>, the stowed 3D sword inside it, and the draw/stow bore extraction axis all
/// swing together with real inertia, gravity, Saya-biki pullback, and ZERO leg/thigh clipping!
/// </summary>
public sealed class ScabbardPhysicsSystem : EntitySystem
{
    [Dependency] private ArmorPieceSystem _pieces = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 35;

    private const string ScabbardMeshPath = "Assets/Models/Armor/Placeholders/sword_scabbard.glb";

    private readonly QueryDescription _containers = new QueryDescription()
        .WithAll<ArmorPieceComponent, ContainerComponent>();

    private sealed class DynamicScabbard
    {
        public Entity Visual = Entity.Null;
        public ScabbardSpringState Spring;
        public Quaternion DeltaRot = Quaternion.Identity;
        public Vector3 HingeLocal = ScabbardPhysicsModel.DefaultHingeLocal;
    }

    private readonly List<Entity> _piecesList = new();
    private readonly Dictionary<Entity, DynamicScabbard> _scabbards = new();
    private readonly List<Entity> _stale = new();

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
                    ref var vt = ref dyn.Visual.Get<TransformComponent>();
                    vt.Position = pt.Position + Vector3.Transform(dyn.HingeLocal * ps, pr).ToDouble();
                    vt.Rotation = pr;
                    vt.Scale = new Vector3(ScabbardPhysicsModel.ScabbardMeshScale);
                    vt.WorldMatrix = vt.LocalMatrix;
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
            Vector3 scaledHinge = dyn.HingeLocal * pieceScale;
            Vector3D<double> hingeWorld = piecePos + Vector3.Transform(scaledHinge, pieceRot).ToDouble();

            // Place the dynamic scabbard mesh cleanly at the hip hanger hinge with UNIFORM scale (never stretched by oval waist scale)!
            if (SkeletonHierarchy.IsAlive(dyn.Visual))
            {
                ref var vt = ref dyn.Visual.Get<TransformComponent>();
                vt.Position = hingeWorld;
                vt.Rotation = Quaternion.Normalize(Quaternion.Concatenate(dyn.DeltaRot, pieceRot));
                vt.Scale = new Vector3(ScabbardPhysicsModel.ScabbardMeshScale);
                vt.WorldMatrix = vt.LocalMatrix;
            }
        }

        // Clean up despawned belts
        _stale.Clear();
        foreach (var k in _scabbards.Keys)
            if (!SkeletonHierarchy.IsAlive(k) || !k.Has<ArmorPieceComponent>()) _stale.Add(k);
        foreach (var k in _stale)
        {
            if (SkeletonHierarchy.IsAlive(_scabbards[k].Visual)) DespawnEntity(_scabbards[k].Visual);
            _scabbards.Remove(k);
        }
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
        var vis = SpawnEntity();
        AddComponent(vis, new TransformComponent { Scale = Vector3.One });
        AddComponent(vis, new LoadMeshComponent { MeshPath = ScabbardMeshPath });
        if (beltPiece.Has<MaterialComponent>() && beltPiece.Get<MaterialComponent>().Slots is { Count: > 0 } slots)
            AddComponent(vis, new MaterialComponent { Slots = new List<MaterialSlot>(slots) });
        dyn.Visual = vis;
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
