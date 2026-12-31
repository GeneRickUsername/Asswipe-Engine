using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.Hands;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Events.Hands;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Systems.Physics;
using BepuPhysics;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// The hands that have hold of a body. The hand itself is taken through HandsSystem (<see cref="HandsSystem.TakeHold"/>), so
/// one that grips takes no item and one with an item can't grip. While it holds, the arm goes into the partial ragdoll and a
/// soft Bepu servo tethers its hand body to the socket, as strong as the arm. A grip stretched past the arm's reach pulls
/// both bodies' balance and tears loose past <see cref="ClinchComponent.BreakStretch"/>. Only the limbs the socket names
/// (<see cref="ClinchSocket.Holds"/>) and the arm that grips are taken; every other limb is free.
/// </summary>
public sealed class GripSystem : EntitySystem
{
    [Dependency] private HandsSystem _hands = default!;
    [Dependency] private BalanceSystem _balance = default!;
    [Dependency] private RagdollSystem _ragdolls = default!;
    [Dependency] private BepuPhysicsSystem _bepu = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -66; // after the clinch's moves

    /// <summary>Share of the arm's length a grip holds at before it pulls, and the stretch (m) at which it pulls its hardest.</summary>
    private const float Reach = 0.95f, FullPull = 0.1f;

    public sealed class Grip
    {
        public Entity Holder, Held, Hand;
        public bool LeftHand;
        public ClinchSocket Socket = null!;
        public float Age, Stretch;
        public ConstraintHandle? Tether;
        public ConstraintHandle? HeldTether;
    }

    public readonly List<Grip> Grips = new();

    /// <summary>The grips <paramref name="e"/> holds, and the ones on it.</summary>
    public IEnumerable<Grip> GripsOf(Entity e) => Grips.Where(g => g.Holder == e);
    public IEnumerable<Grip> GripsOn(Entity e) => Grips.Where(g => g.Held == e);

    public bool Take(Entity holder, Entity hand, Entity held, ClinchSocket socket)
    {
        if (!SkeletonHierarchy.BoneMap(held).TryGetValue(socket.Bone, out var part) || !_hands.TakeHold(holder, hand, held, part)) return false;
        Grips.Add(new Grip { Holder = holder, Held = held, Hand = hand, LeftHand = hand.Get<HandComponent>().Left, Socket = socket });
        return true;
    }

    /// <summary>Lets go of every grip that matches.</summary>
    public int Release(Func<Grip, bool> which)
    {
        int released = 0;
        foreach (var g in Grips.Where(which).ToList())
        {
            // The hand's own release drops the grip (OnReleased); a hand or a holder that is gone can't tell us.
            _hands.ReleaseHold(g.Holder, g.Hand);
            Drop(g);
            released++;
        }
        return released;
    }

    /// <summary>Lets go of every grip between the two (either way).</summary>
    public void Break(Entity a, Entity b) => Release(g => (g.Holder == a && g.Held == b) || (g.Holder == b && g.Held == a));

    [Event]
    public void OnReleased(Entity<HandsComponent> body, ref HoldReleasedEvent ev)
    {
        var hand = ev.Hand;
        if (body.Owner == ev.Holder && Grips.Find(g => g.Hand == hand) is { } grip) Drop(grip);
    }

    private void Drop(Grip g)
    {
        if (g.Tether is { } t && _bepu.ConstraintExists(t)) _bepu.RemoveConstraint(t);
        g.Tether = null;
        if (g.HeldTether is { } ht && _bepu.ConstraintExists(ht)) _bepu.RemoveConstraint(ht);
        g.HeldTether = null;
        Grips.Remove(g);
    }

    /// <summary>World position of a socket on a body.</summary>
    public static bool TrySocket(Entity rig, ClinchSocket socket, out Vector3D<double> world)
    {
        world = default;
        if (!SkeletonHierarchy.IsAlive(rig) || !SkeletonHierarchy.BoneMap(rig).TryGetValue(socket.Bone, out var b) || !SkeletonHierarchy.IsAlive(b)) return false;
        world = SkeletonHierarchy.ComputeWorldMatrix(b).GetTranslation() + Vector3.Transform(socket.Offset, rig.Get<TransformComponent>().Rotation).ToDouble();
        return true;
    }

    [Event]
    public void OnLimbCheck(Entity<ClinchComponent> fighter, ref LimbCheckEvent ev)
    {
        if (ev.Cancelled) return;
        foreach (var g in Grips)
        {
            if (!(g.Holder == fighter.Owner && CombatRules.ArmLimb(ev.Limb, g.LeftHand)) 
                && !(g.Held == fighter.Owner && g.Socket.Holds.Contains(ev.Limb))) continue;
            ev.Cancelled = true;
            return;
        }
    }

    public override void Update(float deltaTime)
    {
        if (deltaTime <= 0f || Grips.Count == 0) return;
        float dt = MathF.Min(deltaTime, 0.05f);
        Release(g => !Step(g, dt));
    }

    private bool Step(Grip g, float dt)
    {
        if (!CloseQuarters.Able(g.Holder) || !CloseQuarters.Able(g.Held) || !HandsSystem.Valid(g.Hand) || !HandsSystem.Holding(g.Hand)
            || !TrySocket(g.Held, g.Socket, out var socket) || !CloseQuarters.TryArm(g.Holder, g.LeftHand, out var shoulder, out _, out float arm)) return false;
        g.Age += dt;
        var c = g.Holder.Get<ClinchComponent>();
        string hand = CloseQuarters.ArmBones(g.LeftHand)[2];
        float strength = AttributesComponent.StrengthOf(g.Holder) * LimbConditionComponent.StrengthOf(g.Holder, g.LeftHand ? Limb.ArmL : Limb.ArmR);
        float force = c.GripForce * strength;

        // The hold: the holder's arm is simulated and tethered to the socket, AND if the socket holds an opponent's
        // arm (wrist/shoulder/underarm), the opponent's gripped arm is also put into partial ragdoll and tethered back
        // to the holder's hand so the defender cannot swing or wave the gripped limb freely.
        if (g.Holder.Has<RagdollComponent>())
        {
            var rag = g.Holder.Get<RagdollComponent>();
            if (rag.Mode != RagdollMode.Partial || rag.PartialTimeLeft < 0.25f) _ragdolls.EnterPartial(g.Holder, hand, 3, 0.6f);
            if (_ragdolls.TryGetDynamicBody(g.Holder, hand, out BodyHandle body, out var holderHandPos))
            {
                if (g.Tether is { } t && _bepu.ConstraintExists(t)) _bepu.SetTether(t, Vector3.Zero, socket, force, c.GripFrequency);
                else g.Tether = _bepu.AddTether(body, Vector3.Zero, socket, force, c.GripFrequency);

                if (g.Held.Has<RagdollComponent>() && CombatRules.IsArm(g.Socket.Bone))
                {
                    var heldRag = g.Held.Get<RagdollComponent>();
                    if (heldRag.Mode != RagdollMode.Partial || heldRag.PartialTimeLeft < 0.25f)
                        _ragdolls.EnterPartial(g.Held, g.Socket.Bone, 2, 0.6f);
                    if (_ragdolls.TryGetDynamicBody(g.Held, g.Socket.Bone, out BodyHandle heldBody, out _))
                    {
                        if (g.HeldTether is { } ht && _bepu.ConstraintExists(ht)) _bepu.SetTether(ht, Vector3.Zero, holderHandPos, force * 0.85f, c.GripFrequency);
                        else g.HeldTether = _bepu.AddTether(heldBody, Vector3.Zero, holderHandPos, force * 0.85f, c.GripFrequency);
                    }
                }
            }
        }

        // Past the arm's reach the grip pulls the two together; too far and it tears loose.
        g.Stretch = MathF.Max(0f, (float)(shoulder - socket).Length - arm * Reach);
        if (g.Stretch > c.BreakStretch) return false;
        if (g.Stretch <= 0f) return true;
        Vector3 dir = Vector3.Normalize((shoulder - socket).ToFloat());
        float pull = MathF.Min(force, force * g.Stretch / FullPull) * dt;
        _balance.Push(g.Held, dir * (pull / CloseQuarters.MassOf(g.Held)));
        _balance.Push(g.Holder, -dir * (pull / CloseQuarters.MassOf(g.Holder)));
        return true;
    }
}
