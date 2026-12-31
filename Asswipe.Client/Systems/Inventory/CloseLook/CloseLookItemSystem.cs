using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Engine.Actions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Editor;
using Asswipe.Client.Systems.Hands;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Events.Hands;
using Asswipe.Shared.Items;
using Asswipe.Shared.Movement;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Systems.IK;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Inventory.CloseLook;

/// <summary>
/// Inspection drives the active hand (with an item or empty) up to the eyes and guides the next active hand
/// smoothly toward the cursor via FABRIK so it is always ready to manipulate what's in the active hand.
/// </summary>
public sealed class CloseLookItemSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 44; // after the hands have solved, before what is drawn on the item (BoardViewSystem, PageScreenViewSystem)

    private static readonly QueryDescription Lookers = new QueryDescription().WithAll<LookingCloselyComponent>();
    private readonly List<Entity> _scratch = new();
    private readonly Dictionary<Entity, (Vector3D<double> Pos, Vector3 Vel)> _cursorHand = new();
    private float _lastDt = 1f / 60f;

    public override void Update(float deltaTime)
    {
        _lastDt = Math.Clamp(deltaTime, 1f / 240f, 0.05f);
        _scratch.Clear();
        Core.World.Query(in Lookers, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
        {
            ref var looking = ref e.Get<LookingCloselyComponent>();
            // As long as the camera takes.
            looking.Raised = LaneMath.MoveTowards(looking.Raised, looking.Leaving ? 0f : 1f,
                deltaTime / (looking.Leaving ? CharacterRigSystem.MachineBlendOut : CharacterRigSystem.MachineBlendIn));
            bool hasItem = InHand(in looking);
            bool isWeapon = Weapon(in looking);
            if (hasItem && !isWeapon)
            {
                Place(e, in looking);
                TryManipulateHeldItem(e, in looking);
            }
            else if (looking.Item.IsAlive() && !isWeapon && !looking.Item.Has<LooseBodyComponent>())
            {
                looking.Item.Get<TransformComponent>().Rotation = looking.HeldRotation; // it fell
            }
            if (!HandsSystem.Valid(looking.Hand) || looking.Leaving && looking.Raised <= 0f)
            {
                _cursorHand.Remove(e);
                RemoveComponent<LookingCloselyComponent>(e);
            }
        }
    }

    private void TryManipulateHeldItem(Entity e, in LookingCloselyComponent looking)
    {
        if (looking.Leaving || looking.Raised < 0.75f || !e.Has<CombatMovementComponent>() || !e.Get<CombatMovementComponent>().PlayerControlled) return;
        if (Input.IsMouseCapturedByUi || !InputActions.IsPressed(GameAction.Attack)) return;
        var nextHand = HandsSystem.NextActive(e);
        if (!HandsSystem.Valid(nextHand)) return;
        if (!EditorViewport.TryMouseRay(out var origin, out var dir)) return;
        var itemPos = SkeletonHierarchy.ComputeWorldMatrix(looking.Item).GetTranslation();
        Vector3 rel = (itemPos - origin).ToFloat();
        if (Vector3.Dot(rel, dir) <= 0f) return;
        float radius = CloseLookView.EffectiveLook(in looking).SocketRadius * 2.5f;
        if (Vector3.Cross(dir, rel).Length() > MathF.Max(0.12f, radius)) return;

        var tool = HandsSystem.Held(nextHand);
        var ev = new ItemInteractionEvent(e, nextHand, tool, looking.Item, null, -1, -1);
        EventBus.Raise(looking.Item, ref ev);
        if (!ev.Handled && tool != Entity.Null && SkeletonHierarchy.IsAlive(tool))
            EventBus.Raise(tool, ref ev);
    }

    /// <summary>A weapon is drawn by WeaponPlacementSystem, and the hands of a gun with working parts are FirearmViewSystem's. One without a
    /// definition is an item like any other.</summary>
    private bool Weapon(in LookingCloselyComponent looking) =>
        looking.Item.IsAlive() && looking.Item.Has<WeaponItemComponent>() && Proto.TryIndex<WeaponDefinitionPrototype>(looking.Item.Get<WeaponItemComponent>().Weapon) != null;

    private static bool InHand(in LookingCloselyComponent looking) =>
        looking.Item.IsAlive() && looking.Hand.IsAlive() && SkeletonHierarchy.TryGetParent(looking.Item, out var holder) && holder == looking.Hand;

    private static (Vector3D<double> At, Quaternion Turn, Vector3D<double> Hand) Wanted(Entity e, in LookingCloselyComponent looking)
    {
        var look = CloseLookView.EffectiveLook(in looking);
        if (looking.Hand.IsAlive() && looking.Hand.Has<HandComponent>() && looking.Hand.Get<HandComponent>().Left)
            look = look.Mirrored();
        var rig = e.Get<CharacterRigComponent>();
        var camera = CloseLookView.Camera(e.Get<TransformComponent>(), looking.Eyes, rig.CloseLookTilt, in look, rig.ViewAspect);
        var scale = looking.Item.IsAlive() && looking.Item.Has<TransformComponent>() ? looking.Item.Get<TransformComponent>().Scale : Vector3.One;
        return CloseLookView.Item(in camera, in look, scale);
    }

    private static void Place(Entity e, in LookingCloselyComponent looking)
    {
        ref var t = ref looking.Item.Get<TransformComponent>();
        (t.Position, t.Rotation) = (looking.HeldPosition, looking.HeldRotation);
        var hand = SkeletonHierarchy.ComputeWorldMatrix(looking.Hand);
        SkeletonHierarchy.PropagateWorldMatrices(looking.Item, hand);
    }

    private bool RaiseWeapon(Entity e, Entity item, out Vector3D<double> focusPos)
    {
        focusPos = default;
        if (!item.IsAlive() || e.Has<FirearmViewComponent>() && e.Get<FirearmViewComponent>().Close > 0f ||
            Proto.TryIndex<WeaponDefinitionPrototype>(item.Get<WeaponItemComponent>().Weapon) is not { } def ||
            !CloseLookWeapon.TryGrip(e, def, out var grip, out var turn, out float weight)) return false;
        string bone = NaturalWeaponsComponent.HandBoneOf(e, def.HandBone), palm = def.FindSocket(WeaponSocketKind.Grip)?.Hand ?? string.Empty;
        if (!HandSockets.TryWorld(e, bone, palm, out var at, out var now)) return false;
        focusPos = at + (grip - at) * weight;
        GripEffector.SetHand(e, bone, focusPos, Quaternion.Slerp(now, CloseLookWeapon.HandTurn(e, def, turn), weight), palm, rigidGrip: true);
        return true;
    }

    private void DriveCursorNextHand(Entity e, in LookingCloselyComponent looking, Vector3D<double> focusPos, Quaternion focusRot)
    {
        if (looking.Weight < 0.25f || looking.Leaving) { _cursorHand.Remove(e); return; }
        if (!e.Has<CombatMovementComponent>() || !e.Get<CombatMovementComponent>().PlayerControlled) return;
        if (HandReachSystem.BusyNonSwitch(e)) return;
        var nextHand = HandsSystem.NextActive(e);
        if (!HandsSystem.Valid(nextHand) || nextHand == looking.Hand || !nextHand.Has<BoneComponent>()) return;
        if (!EditorViewport.TryMouseRay(out var rayOrigin, out var rayDir)) return;

        string nextBone = nextHand.Get<BoneComponent>().BoneName;
        Vector3 planeNormal = Vector3.Normalize((rayOrigin - focusPos).ToFloat());
        if (planeNormal.LengthSquared() < 1e-4f) planeNormal = Vector3.UnitZ;
        Vector3D<double> planePoint = focusPos + (planeNormal * 0.045f).ToDouble();
        float denom = Vector3.Dot(rayDir, planeNormal);
        Vector3D<double> cursorWorld = planePoint;
        if (MathF.Abs(denom) > 1e-4f)
        {
            double hitT = Vector3D.Dot(planePoint - rayOrigin, planeNormal.ToDouble()) / denom;
            if (hitT > 0.05 && hitT < 3.0)
                cursorWorld = rayOrigin + rayDir.ToDouble() * hitT;
        }
        // Keep the manipulating hand naturally within comfortable working reach around the active hand.
        Vector3 rel = (cursorWorld - focusPos).ToFloat();
        float relLen = rel.Length();
        if (relLen > 0.30f) cursorWorld = focusPos + (rel * (0.30f / relLen)).ToDouble();

        if (!_cursorHand.TryGetValue(e, out var ptr) || (ptr.Pos - cursorWorld).Length > 1.2)
            ptr = (cursorWorld, Vector3.Zero);
        float dt = _lastDt;
        Vector3 err = (cursorWorld - ptr.Pos).ToFloat();
        ptr.Vel += (err * 190f - ptr.Vel * 22f) * dt;
        ptr.Pos += (ptr.Vel * dt).ToDouble();
        _cursorHand[e] = ptr;

        var startPos = SkeletonHierarchy.ComputeWorldMatrix(nextHand).GetTranslation();
        var blendedPos = startPos + (ptr.Pos - startPos) * looking.Weight;
        var currentRot = FABRIKSolverSystem.ComputeWorldRotation(nextHand);
        var blendedRot = Quaternion.Slerp(currentRot, focusRot, looking.Weight * 0.7f);
        GripEffector.SetHand(e, nextBone, blendedPos, blendedRot, "Fingers", positionOnly: false, rigidGrip: false, support: true);
    }

    [Event]
    public void OnPose(ref PoseEvaluationEvent ev)
    {
        var e = ev.RootEntity;
        if (ev.Stage != PoseEvaluationStage.IkPriority || !e.Has<LookingCloselyComponent>() || !e.Has<FabrikChainSourceComponent>()) return;
        var looking = e.Get<LookingCloselyComponent>();
        if (looking.Weight <= 0f || !HandsSystem.Valid(looking.Hand) || !looking.Hand.Has<BoneComponent>()) return;

        if (Weapon(in looking))
        {
            // Firearms with FirearmViewComponent.Close > 0 already drive both active + cursor off-hand in FirearmViewSystem.
            if (RaiseWeapon(e, looking.Item, out var weaponFocus))
                DriveCursorNextHand(e, in looking, weaponFocus, FABRIKSolverSystem.ComputeWorldRotation(looking.Hand));
            return;
        }

        if (e.Get<FabrikChainSourceComponent>().Chains is not { } chains) return;
        string name = looking.Hand.Get<BoneComponent>().BoneName;
        var wanted = Wanted(e, in looking);
        Vector3D<double> focusPos = wanted.At;
        Quaternion focusRot = wanted.Turn;

        if (InHand(in looking))
        {
            for (int i = 0; i < chains.Count; i++)
            {
                var chain = chains[i];
                if (chain.EndEffectorBone != name) continue;
                var from = SkeletonHierarchy.ComputeWorldMatrix(looking.Hand).GetTranslation();
                var wrist = Quaternion.Normalize(wanted.Turn * Quaternion.Inverse(looking.HeldRotation));
                var target = wanted.At - Vector3.Transform(looking.HeldPosition.ToFloat(), wrist).ToDouble();
                chain.TargetPosition = from + (target - from) * looking.Weight;
                chain.TargetRotation = Quaternion.Slerp(FABRIKSolverSystem.ComputeWorldRotation(looking.Hand), wrist, looking.Weight);
                chain.HasTargetRotation = true;
                chain.TargetIsSocket = false;
                chain.RigidGrip = true;
                chain.Claimed = true;
                chains[i] = chain;
            }
        }
        else
        {
            // Empty active hand: bring palm up in front of the eyes/chest so you can look down at your hands anytime!
            bool left = looking.Hand.Has<HandComponent>() && looking.Hand.Get<HandComponent>().Left;
            var from = SkeletonHierarchy.ComputeWorldMatrix(looking.Hand).GetTranslation();
            var target = wanted.Hand;
            var palmUp = Quaternion.Normalize(Quaternion.Concatenate(
                Quaternion.CreateFromAxisAngle(Vector3.UnitZ, left ? -0.35f : 0.35f),
                Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.55f), wanted.Turn)));
            focusPos = from + (target - from) * looking.Weight;
            focusRot = Quaternion.Slerp(FABRIKSolverSystem.ComputeWorldRotation(looking.Hand), palmUp, looking.Weight);
            GripEffector.SetHand(e, name, focusPos, focusRot, "Palm", positionOnly: false, rigidGrip: true);
        }

        DriveCursorNextHand(e, in looking, focusPos, focusRot);
    }
}
