using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Weapons;
using Asswipe.Systems.IK;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Closes the fingers on the weapon a hand is on. How they lie is worked out once for each grip (<see cref="FingerFit"/>, against the
/// weapon's own surface) and kept; after that the kept turns are blended in as the hand arrives.
/// PostPhysics / 47: after the arms and the weapon's parts (WeaponRigSystem, 45), before SkinningPaletteSystem (100).
/// </summary>
public sealed class FingerGripSystem : EntitySystem
{
    [Dependency] private WeaponRigSystem _rigs = default!;
    [Dependency] private PoseCache _poses = default!;
    [Dependency] private FABRIKSolverSystem _ik = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 47;

    /// <summary>A grip: whose hand, on which of the weapon's sockets.</summary>
    private readonly record struct Grip(Entity Rig, string Hand, string Weapon, string Socket);
    /// <summary>Shared finger-fit cache key across identical humanoid skeletons holding the same weapon socket.</summary>
    private readonly record struct SharedFitKey(string Hand, string Weapon, string Socket);

    private sealed class Hand
    {
        public Grip On;
        public float Distance = float.MaxValue;
        public Dictionary<string, Quaternion>? Fit;
        /// <summary>What the fingers were last given.</summary>
        public readonly Dictionary<string, Quaternion> Shown = new(StringComparer.Ordinal);
    }

    private static readonly QueryDescription Drawn = new QueryDescription().WithAll<WeaponModelComponent, SkeletonComponent, TransformComponent>();
    private readonly Dictionary<SharedFitKey, Task<Dictionary<string, Quaternion>>> _fits = new();
    private readonly Dictionary<(Entity Rig, string Hand), Hand> _hands = new();
    private readonly List<Entity> _scratch = new();

    /// <summary>Forgets how fingers lie on a weapon (null: on all of them), after its sockets or its model were changed.</summary>
    public void Refit(string? weapon = null)
    {
        foreach (var grip in _fits.Keys.Where(g => weapon == null || g.Weapon == weapon).ToList()) _fits.Remove(grip);
    }

    private readonly List<(Entity Rig, string Hand)> _deadHands = new();

    public override void Update(float deltaTime)
    {
        foreach (var hand in _hands.Values) (hand.Distance, hand.Fit) = (float.MaxValue, null);
        _scratch.Clear();
        Core.World.Query(in Drawn, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch) FindHands(e);
        foreach (var (key, hand) in _hands) Show(key.Rig, key.Hand, hand, Math.Clamp(deltaTime, 0f, 0.1f));

        _deadHands.Clear();
        foreach (var (key, hand) in _hands)
            if (!SkeletonHierarchy.IsAlive(key.Rig) || hand.Shown.Count == 0) _deadHands.Add(key);
        for (int i = 0; i < _deadHands.Count; i++) _hands.Remove(_deadHands[i]);
    }

    /// <summary>Which of this weapon's sockets its owner's hands are on.</summary>
    private void FindHands(Entity e)
    {
        var drawn = e.Get<WeaponModelComponent>();
        var rig = drawn.Owner;
        if (!SkeletonHierarchy.IsAlive(rig) || !rig.Has<HandSocketsComponent>() ||
            _rigs.DefinitionOf(drawn) is not { } def || _rigs.ModelOf(def) is not { } model) return;
        var at = e.Get<TransformComponent>();
        var world = at.WorldMatrix;
        if (at.Scale == Vector3.Zero) return; // put away
        // Skip per-finger bone posing for distant NPC crowds (> 6 m in large crowds, > 12 m in medium crowds).
        if (_scratch.Count > 8)
        {
            bool isPlayer = rig.Has<Asswipe.Shared.Components.Movement.CombatMovementComponent>() &&
                            rig.Get<Asswipe.Shared.Components.Movement.CombatMovementComponent>().PlayerControlled;
            var eye = Asswipe.Client.Context.RenderFrameContext.Eye;
            double maxDistSq = _scratch.Count > 24 ? 6.0 * 6.0 : 12.0 * 12.0;
            if (!isPlayer && eye != default && (world.GetTranslation() - eye).LengthSquared > maxDistSq)
                return;
        }
        float within = rig.Get<HandSocketsComponent>().CloseWithin;
        var pose = _rigs.PoseOf(rig, drawn.Item, def, model);
        foreach (var socket in def.Sockets)
        {
            if (socket.Hand.Length == 0) continue;
            string bone = NaturalWeaponsComponent.HandBoneOf(rig, socket.Kind == WeaponSocketKind.Grip ? def.HandBone : def.SupportBone);
            if (!HandSockets.TryWorld(rig, bone, socket.Hand, out var palm, out _)) continue;
            var (local, _) = model.Skeleton.Socket(socket, pose);
            float distance = (Silk.NET.Maths.Vector3D.Transform(local.ToDouble(), world) - palm).ToFloat().Length();
            if (distance > within) continue;
            if (!_hands.TryGetValue((rig, bone), out var hand)) _hands[(rig, bone)] = hand = new Hand();
            if (distance >= hand.Distance) continue;
            hand.Distance = distance;
            hand.On = new Grip(rig, bone, def.ID, socket.Name);
            hand.Fit = FitOf(hand.On, def, model, socket);
        }
    }

    private void Show(Entity rig, string name, Hand hand, float dt)
    {
        if (!SkeletonHierarchy.IsAlive(rig) || !rig.Has<HandSocketsComponent>()) return;
        var hands = rig.Get<HandSocketsComponent>();
        float near = hand.Fit == null ? 0f : Math.Clamp(2f * (1f - hand.Distance / MathF.Max(hands.CloseWithin, 1e-3f)), 0f, 1f);
        float step = 1f - MathF.Exp(-hands.CloseSpeed * dt);
        var bones = SkeletonHierarchy.BoneMap(rig);
        bool left = near <= 0f;
        foreach (var chain in hands.Fingers)
        {
            if (chain.Hand != name) continue;
            foreach (var joint in chain.Bones)
            {
                if (!bones.TryGetValue(joint, out var bone) || !SkeletonHierarchy.IsAlive(bone)) continue;
                ref var t = ref bone.Get<TransformComponent>();
                var animated = t.Rotation;
                var wanted = hand.Fit != null && hand.Fit.TryGetValue(joint, out var fit) ? Quaternion.Slerp(animated, fit, near) : animated;
                var shown = Quaternion.Normalize(Quaternion.Slerp(hand.Shown.TryGetValue(joint, out var last) ? last : animated, wanted, step));
                hand.Shown[joint] = t.Rotation = shown;
                if (MathF.Abs(Quaternion.Dot(shown, animated)) < 0.99999f) left = false;
            }
        }
        if (left) hand.Shown.Clear();
    }

    /// <summary>The kept fit, or null while it is worked out, which is done beside the game so that no frame waits for it.</summary>
    private Dictionary<string, Quaternion>? FitOf(in Grip grip, WeaponDefinitionPrototype def, WeaponRigSystem.Model model, WeaponSocketDefinition socket)
    {
        var key = new SharedFitKey(grip.Hand, grip.Weapon, grip.Socket);
        if (!_fits.TryGetValue(key, out var fit)) _fits[key] = fit = Fit(grip.Rig, grip.Hand, def, model, socket);
        if (fit.IsFaulted) LogError($"Fingers of '{grip.Weapon}' at '{grip.Socket}': {fit.Exception!.InnerException!.Message}");
        if (fit.IsFaulted) _fits[key] = Task.FromResult(new Dictionary<string, Quaternion>());
        return fit.IsCompletedSuccessfully ? fit.Result : null;
    }

    /// <summary>Works out how the fingers of a hand lie on a weapon held at <paramref name="socket"/>: each finger bone's own turn.</summary>
    private Task<Dictionary<string, Quaternion>> Fit(Entity rig, string handBone, WeaponDefinitionPrototype def, WeaponRigSystem.Model model, WeaponSocketDefinition socket)
    {
        var hands = rig.Get<HandSocketsComponent>();
        var bones = SkeletonHierarchy.BoneMap(rig);
        if (hands.Find(handBone, socket.Hand) is not { } on || !bones.TryGetValue(handBone, out var hand)) return Task.FromResult(new Dictionary<string, Quaternion>());

        var palm = SkeletonHierarchy.ComputeWorldMatrix(hand).GetTranslation();
        var toHand = Matrix4x4.CreateFromQuaternion(Quaternion.Inverse(FABRIKSolverSystem.ComputeWorldRotation(hand)));
        bool InHand(string bone, out Matrix4x4 matrix)
        {
            matrix = Matrix4x4.Identity;
            if (!bones.TryGetValue(bone, out var b) || !SkeletonHierarchy.IsAlive(b)) return false;
            matrix = Matrix4x4.CreateFromQuaternion(FABRIKSolverSystem.ComputeWorldRotation(b));
            matrix.Translation = (SkeletonHierarchy.ComputeWorldMatrix(b).GetTranslation() - palm).ToFloat();
            matrix *= toHand;
            return true;
        }
        bool Current(string bone, out Quaternion turn)
        {
            bool found = bones.TryGetValue(bone, out var b);
            turn = found ? Quaternion.Normalize(b.Get<TransformComponent>().Rotation) : Quaternion.Identity;
            return found;
        }
        bool Rest(string bone, out Quaternion turn)
        {
            bool found = bones.TryGetValue(bone, out var b);
            turn = found ? _ik.RestLocalRotation(b) : Quaternion.Identity;
            return found;
        }
        HandSkeleton.TurnOf In(string pose) => (string bone, out Quaternion turn) =>
        {
            turn = Quaternion.Identity;
            if (pose.Length == 0 || !_poses.TryGet(pose, out var compiled) || !compiled.TryFind(bone, out int i)) return false;
            turn = Quaternion.Normalize(compiled.Samples[i].Rotation);
            return true;
        };
        bool Limit(string bone, out IKJointConstraintComponent limit)
        {
            limit = default;
            return bones.TryGetValue(bone, out var b) && rig.Has<FabrikChainSourceComponent>() && FABRIKSolverSystem.TryGetConstraint(rig, b, out limit);
        }

        float reach = hands.Fingers.Where(f => f.Hand == handBone).Select(f => f.Tip).DefaultIfEmpty().Max() * 6f;
        var surface = HandSkeleton.Around(def, model, socket, on, reach, out var trigger);
        float gap = socket.FingerGap;
        var fingers = new List<(FingerChain Chain, Finger Finger)>();
        foreach (var chain in hands.Fingers)
        {
            if (chain.Hand != handBone || HandSkeleton.Read(chain, InHand, Current, Rest, In(hands.OpenPose), In(hands.FistPose), Limit) is not { } finger) continue;
            if (chain.Trigger) finger.Target = trigger;
            fingers.Add((chain, finger));
        }
        return Task.Run(() =>
        {
            var turns = new Dictionary<string, Quaternion>(StringComparer.Ordinal);
            foreach (var (chain, finger) in fingers)
            {
                var closed = FingerFit.Close(finger, surface, gap);
                for (int i = 0; i < closed.Length; i++) turns[chain.Bones[i]] = closed[i];
            }
            return turns;
        });
    }
}
