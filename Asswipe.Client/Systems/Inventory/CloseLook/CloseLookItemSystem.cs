using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Hands;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Items;
using Asswipe.Shared.Movement;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Systems.IK;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Inventory.CloseLook;

/// <summary>
/// Moves the hand, and the item in it, up in front of the eyes and back. The item goes exactly where the view wants it, however
/// far the wrist can turn, and is back as it was in the hand at the end.
/// </summary>
public sealed class CloseLookItemSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 44; // after the hands have solved, before what is drawn on the item (BoardViewSystem, PageScreenViewSystem)

    private static readonly QueryDescription Lookers = new QueryDescription().WithAll<LookingCloselyComponent>();
    private readonly List<Entity> _scratch = new();

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Lookers, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
        {
            ref var looking = ref e.Get<LookingCloselyComponent>();
            // As long as the camera takes.
            looking.Raised = LaneMath.MoveTowards(looking.Raised, looking.Leaving ? 0f : 1f,
                deltaTime / (looking.Leaving ? CharacterRigSystem.MachineBlendOut : CharacterRigSystem.MachineBlendIn));
            if (InHand(in looking) && !Weapon(in looking)) Place(e, in looking);
            else if (looking.Item.IsAlive() && !Weapon(in looking) && !looking.Item.Has<LooseBodyComponent>()) looking.Item.Get<TransformComponent>().Rotation = looking.HeldRotation; // it fell
            if (!InHand(in looking) || looking.Leaving && looking.Raised <= 0f) RemoveComponent<LookingCloselyComponent>(e);
        }
    }

    /// <summary>A weapon goes with the pose of the hands that hold it (FirearmViewSystem).</summary>
    private static bool Weapon(in LookingCloselyComponent looking) => looking.Item.Has<WeaponItemComponent>();

    private static bool InHand(in LookingCloselyComponent looking) =>
        looking.Item.IsAlive() && looking.Hand.IsAlive() && SkeletonHierarchy.TryGetParent(looking.Item, out var holder) && holder == looking.Hand;

    private static (Vector3D<double> At, Quaternion Turn, Vector3D<double> Hand) Wanted(Entity e, in LookingCloselyComponent looking)
    {
        var look = looking.Item.Get<CloseLookComponent>();
        var rig = e.Get<CharacterRigComponent>();
        var camera = CloseLookView.Camera(e.Get<TransformComponent>(), looking.Eyes, rig.CloseLookTilt, in look, rig.ViewAspect);
        return CloseLookView.Item(in camera, in look, looking.Item.Get<TransformComponent>().Scale);
    }

    private static void Place(Entity e, in LookingCloselyComponent looking)
    {
        ref var t = ref looking.Item.Get<TransformComponent>();
        (t.Position, t.Rotation) = (looking.HeldPosition, looking.HeldRotation);
        var hand = SkeletonHierarchy.ComputeWorldMatrix(looking.Hand);
        if (looking.Weight > 0f)
        {
            // What is held doesn't take the scale of the hand, only its place and turn.
            var (at, turn, _) = Wanted(e, in looking);
            var back = Quaternion.Inverse(FABRIKSolverSystem.ComputeWorldRotation(looking.Hand));
            var local = Vector3.Transform((at - hand.GetTranslation()).ToFloat(), back).ToDouble();
            t.Position += (local - t.Position) * looking.Weight;
            t.Rotation = Quaternion.Normalize(Quaternion.Slerp(t.Rotation, Quaternion.Concatenate(turn, back), looking.Weight));
        }
        SkeletonHierarchy.PropagateWorldMatrices(looking.Item, hand);
    }

    [Event]
    public void OnPose(ref PoseEvaluationEvent ev)
    {
        var e = ev.RootEntity;
        if (ev.Stage != PoseEvaluationStage.IkPriority || !e.Has<LookingCloselyComponent>() || !e.Has<FabrikChainSourceComponent>()) return;
        var looking = e.Get<LookingCloselyComponent>();
        if (looking.Weight <= 0f || !InHand(in looking) || Weapon(in looking) || !HandsSystem.Valid(looking.Hand) || !looking.Hand.Has<BoneComponent>() ||
            e.Get<FabrikChainSourceComponent>().Chains is not { } chains) return;
        string name = looking.Hand.Get<BoneComponent>().BoneName;
        for (int i = 0; i < chains.Count; i++)
        {
            var chain = chains[i];
            if (chain.EndEffectorBone != name) continue;
            var from = SkeletonHierarchy.ComputeWorldMatrix(looking.Hand).GetTranslation();
            chain.TargetPosition = from + (Wanted(e, in looking).Hand - from) * looking.Weight;
            chain.HasTargetRotation = chain.TargetIsSocket = false;
            chain.Claimed = true;
            chains[i] = chain;
        }
    }
}
