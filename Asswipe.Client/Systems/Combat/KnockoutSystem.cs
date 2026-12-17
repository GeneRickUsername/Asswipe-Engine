using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Prototypes.Physics;
using Asswipe.Systems.Physics;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Procedural knockouts from blows to the head (<see cref="KnockoutComponent"/>):
/// <list type="number">
/// <item><b>Woozy</b>: the guard drops (no combat stance, no attacks or auto-defence), the head lolls, and the body sways
/// in a slowly widening, wandering lean. The feet stumble after the sway to stay under the body (the movement's
/// <see cref="CombatMovementComponent.StumbleVelocity"/>), the knees sag, and the keys or the AI keep only a little
/// control.</item>
/// <item>At the end of the woozy stretch it either <b>rights itself</b> (the daze has worn off below
/// <see cref="KnockoutComponent.FallAt"/>: back to fighting) or the legs go.</item>
/// <item><b>Falling</b>: the legs give way. The character goes into the active ragdoll with its balance and pose matching
/// still on, and they fade out over <see cref="KnockoutComponent.CollapseTime"/> with the muscle, so it sinks and
/// topples instead of dropping like a sack.</item>
/// <item><b>Out</b>: out cold on the floor (almost no muscle, held down) for <see cref="KnockoutComponent.OutTime"/>, then
/// the usual get-up.</item>
/// </list>
/// Runs at Main / -71: after the input (-75), target awareness (-74) and AI (-73), before the movement (-70).
/// </summary>
public sealed partial class KnockoutSystem : EntitySystem
{
    [Dependency] private HitReactionSystem _reactions = default!;
    [Dependency] private RagdollSystem _ragdolls = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -71;

    private readonly QueryDescription _query = new QueryDescription().WithAll<KnockoutComponent, CombatMovementComponent, TransformComponent>();
    private readonly List<Entity> _scratch = new();
    private Dictionary<string, Entity> _bones = new(StringComparer.Ordinal);  // the shared per-rig map (SkeletonHierarchy.BoneMap): read only

    /// <summary>Woozy stretches that ended back on the feet (tests, debug).</summary>
    public int Recovered { get; private set; }

    /// <summary>Daze over <see cref="KnockoutComponent.FallAt"/> a rung head starts with (so it goes down at the end of the
    /// woozy stretch, unless it is hit again harder).</summary>
    public float RungDazeMargin { get; set; } = 0.2f;
    /// <summary>Head blows that rang the head instead of dropping the body (tests, debug).</summary>
    public int Rung { get; private set; }

    /// <summary>Last head hits counted (target, daze added) for tests.</summary>
    public readonly List<(Entity Target, float Daze)> RecentDaze = new();

    [Event]
    public void OnDamageDealt(ref DamageDealtEvent ev)
    {
        if (ev.Zone is not (HitZone.Head or HitZone.Neck) || ev.Result.Impulse <= 0f) return;
        Entity rig = ev.Target;
        if (!SkeletonHierarchy.IsAlive(rig) || !rig.Has<CombatMovementComponent>()) return;
        if (!rig.Has<KnockoutComponent>()) AddComponent(rig, new KnockoutComponent());
        ref var ko = ref rig.Get<KnockoutComponent>();
        // A body already lying there (its head hitting the floor, or a kick while down) is not rocked by it.
        if (ev.Attacker == Entity.Null && ko.State == KnockoutState.None) return;
        float add = ev.Result.Impulse * ko.DazePerImpulse * (ev.Zone == HitZone.Neck ? 0.5f : 1f);
        ko.Daze += add;
        // A knockdown-level blow to the head (HitReactionSystem rang it instead of dropping it): the head rings, it
        // stumbles about for a few seconds losing its legs, then goes out cold. Only a blow massive enough on its own
        // (InstantAt) drops it at once.
        if (rig.Has<HitReactionComponent>() && rig.Get<HitReactionComponent>().HeadRung)
        {
            rig.Get<HitReactionComponent>().HeadRung = false;
            float floor = ko.FallAt + RungDazeMargin;
            if (ko.Daze < floor) { add += floor - ko.Daze; ko.Daze = floor; }
            ko.Rung = true;
            Rung++;
        }
        RecentDaze.Add((rig, add));
        if (RecentDaze.Count > 32) RecentDaze.RemoveAt(0);
    }

    /// <summary>Rocks the character now as if by a blow worth <paramref name="daze"/> (console, tests).</summary>
    public void Daze(Entity rig, float daze)
    {
        if (!SkeletonHierarchy.IsAlive(rig) || !rig.Has<CombatMovementComponent>()) return;
        if (!rig.Has<KnockoutComponent>()) AddComponent(rig, new KnockoutComponent());
        rig.Get<KnockoutComponent>().Daze += daze;
    }

    public override void Update(float deltaTime)
    {
        if (deltaTime <= 0f) return;
        _scratch.Clear();
        Core.World.Query(in _query, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch) Step(e, deltaTime);
        StepDazed(deltaTime);
    }

    private static bool IsDead(Entity e) =>
        e.Has<DeadComponent>() || (e.Has<HitReactionComponent>() && (e.Get<HitReactionComponent>().Dead || e.Get<HitReactionComponent>().Dying));

    private static bool IsDown(Entity e) =>
        e.Has<HitReactionComponent>() && e.Get<HitReactionComponent>().KnockedDown;

    private void Step(Entity e, float dt)
    {
        ref var ko = ref e.Get<KnockoutComponent>();
        bool down = IsDown(e);
        if (IsDead(e))
        {
            if (ko.State != KnockoutState.None) End(e, ref ko);
            ko.Daze = 0f;
            return;
        }

        switch (ko.State)
        {
            case KnockoutState.None:
                // Still stumbling from the blow (on its feet, stepping to catch itself): the ringing waits until it has
                // caught itself, or until it falls.
                if (down && e.Get<HitReactionComponent>().Stumbling) return;
                ko.Daze = MathF.Max(0f, ko.Daze - ko.DazeDecay * dt);
                if (ko.Daze < ko.WoozyAt) return;
                if (e.Has<CombatActionComponent>()) ko.SavedAutoDefend = e.Get<CombatActionComponent>().AutoDefend;
                if (down) { Enter(e, ref ko, KnockoutState.Out); return; }
                if (ko.Daze >= ko.InstantAt) { Fall(e); return; }
                StartWoozy(e, ref ko);
                break;

            case KnockoutState.Woozy:
                if (down) { Enter(e, ref ko, KnockoutState.Out); return; }
                ko.Time += dt;
                if (!ko.Rung) ko.Daze = MathF.Max(0f, ko.Daze - ko.DazeDecay * dt);
                if (ko.Daze >= ko.InstantAt) { Fall(e); return; }
                if (ko.Time >= ko.Duration)
                {
                    // Euphoria-style: it either rights itself or the legs go, by how rocked it still is. A rung head
                    // always goes down.
                    if (ko.Rung || ko.Daze >= ko.FallAt) Fall(e);
                    else { Recovered++; End(e, ref ko); }
                    return;
                }
                StepWoozy(e, ref ko, dt);
                break;

            case KnockoutState.Falling:
            {
                ko.Time += dt;
                if (!down || !e.Has<RagdollComponent>()) { End(e, ref ko); return; }
                float t = Math.Clamp(ko.Time / MathF.Max(0.05f, ko.CollapseTime), 0f, 1f);
                float hold = 1f - t * t * (3f - 2f * t);
                ref var r = ref e.Get<RagdollComponent>();
                r.PoseMatch = ko.StartPoseMatch * hold;
                r.Balance = ko.StartBalance * hold;
                r.Muscle = ko.OutMuscle + (ko.StartMuscle - ko.OutMuscle) * hold;
                ref var hr = ref e.Get<HitReactionComponent>();
                hr.HeldDown = true;
                hr.StillTime = 0f;
                if (t >= 1f) Enter(e, ref ko, KnockoutState.Out);
                break;
            }

            case KnockoutState.Out:
            {
                ko.Time += dt;
                if (!down) { StartGroggy(e); End(e, ref ko); return; }
                ref var hr = ref e.Get<HitReactionComponent>();
                if (e.Has<RagdollComponent>()) e.Get<RagdollComponent>().Muscle = ko.OutMuscle;
                hr.HeldDown = ko.Time < ko.OutTime;
                if (ko.Time < ko.OutTime) hr.StillTime = 0f;
                else { StartGroggy(e); End(e, ref ko); } // the usual get-up from here, coming round dazed
                break;
            }
        }
    }

    private void StartWoozy(Entity e, ref KnockoutComponent ko)
    {
        float over = Math.Clamp((ko.Daze - ko.WoozyAt) / MathF.Max(0.01f, ko.InstantAt - ko.WoozyAt), 0f, 1f);
        ko.Duration = ko.WoozyMaxTime + (ko.WoozyMinTime - ko.WoozyMaxTime) * over;
        ko.Duration *= 0.85f + 0.3f * Random.Shared.NextSingle();
        // Rocked back the way the blow went is the usual start; any small lean will do.
        float a = Random.Shared.NextSingle() * MathF.Tau;
        ko.Sway = new Vector3(MathF.Cos(a), 0f, MathF.Sin(a)) * 0.25f;
        ko.SwayVelocity = Vector3.Zero;
        ko.NoisePhase = Random.Shared.NextSingle() * 100f;
        if (e.Has<CombatActionComponent>()) e.Get<CombatActionComponent>().AutoDefend = false;
        ko.Count++;
        Enter(e, ref ko, KnockoutState.Woozy);
    }

    private void StepWoozy(Entity e, ref KnockoutComponent ko, float dt)
    {
        float p = Math.Clamp(ko.Time / MathF.Max(0.1f, ko.Duration), 0f, 1f);
        float weight = MathF.Min(1f, ko.Time / 0.25f); // eases in over a quarter second

        // The sway: a wandering lean (two incommensurate sines per axis, so it never repeats), loosely sprung to upright and
        // widening as the legs go.
        ko.NoisePhase += dt;
        float n = ko.NoisePhase;
        Vector3 push = new(MathF.Sin(n * 1.7f) + 0.6f * MathF.Sin(n * 3.1f + 1.3f), 0f, MathF.Sin(n * 1.3f + 2.1f) + 0.6f * MathF.Sin(n * 2.7f + 0.4f));
        float k = 6f * (1f - 0.6f * p), c = 2.2f;
        ko.SwayVelocity += (push * (2.5f + 3f * p) - ko.Sway * k - ko.SwayVelocity * c) * dt;
        ko.Sway += ko.SwayVelocity * dt;
        ko.Sway.Y = 0f;
        float len = ko.Sway.Length();
        if (len > 1.3f) ko.Sway *= 1.3f / len;

        var rotation = e.Get<TransformComponent>().Rotation;
        Quaternion inv = Quaternion.Inverse(rotation);
        Vector3 local = Vector3.Transform(ko.Sway, inv); // body frame: +Z forward, +X left

        ref var move = ref e.Get<CombatMovementComponent>();
        move.Woozy = weight;
        move.StumbleVelocity = ko.Sway * ko.StumbleSpeed; // the feet go where the body is falling
        move.WoozyCrouch = ko.WoozyCrouchStart + (ko.WoozyCrouchEnd - ko.WoozyCrouchStart) * p;
        float lean = ko.SwayDegrees * (0.6f + 0.6f * p) * weight;
        move.LeanOffset = new Vector2(local.Z, local.X) * lean;
        // Little control left; no jumping, rolling or fighting; no squaring up to anyone (the head is not on them).
        float control = Math.Clamp(ko.Control, 0f, 1f);
        move.Intent.Move *= control + (1f - control) * (1f - weight);
        move.Intent.Jump = false;
        move.Intent.Roll = false;
        move.HasFaceTarget = false;
        move.HasLookTarget = false;
        if (e.Has<CombatActionComponent>())
        {
            ref var act = ref e.Get<CombatActionComponent>();
            act.Intent = default;
            act.AutoDefend = false;
        }
    }

    /// <summary>The legs give way: into the active ragdoll with the hold on the pose still there, fading out.</summary>
    private void Fall(Entity e)
    {
        ref var ko0 = ref e.Get<KnockoutComponent>();
        ClearMovement(e);
        if (ko0.State == KnockoutState.None) ko0.Count++;
        if (!e.Has<RagdollComponent>()) { End(e, ref ko0); ko0.Daze = 0f; return; }
        var before = e.Get<RagdollComponent>();
        // KnockDown may add components (storage moves): fetch refs again after it.
        if (!_reactions.KnockDown(e, before.Muscle))
        {
            ref var k = ref e.Get<KnockoutComponent>();
            End(e, ref k);
            return;
        }
        ref var ko = ref e.Get<KnockoutComponent>();
        ko.StartPoseMatch = MathF.Max(0.3f, before.PoseMatch);
        ko.StartBalance = MathF.Max(0.3f, before.Balance);
        ko.StartMuscle = MathF.Max(0.3f, before.Muscle);
        ref var r = ref e.Get<RagdollComponent>();
        r.PoseMatch = ko.StartPoseMatch;
        r.Balance = ko.StartBalance;
        e.Get<HitReactionComponent>().HeldDown = true;
        // A last nudge the way it was swaying, so it topples that way.
        if (ko.Sway.LengthSquared() > 1e-4f) _ragdolls.QueueVelocity(e, ko.Sway * 0.6f);
        Enter(e, ref ko, KnockoutState.Falling);
    }

    private static void Enter(Entity e, ref KnockoutComponent ko, KnockoutState state)
    {
        ko.State = state;
        ko.Time = 0f;
    }

    private static void ClearMovement(Entity e)
    {
        ref var move = ref e.Get<CombatMovementComponent>();
        move.Woozy = 0f;
        move.StumbleVelocity = Vector3.Zero;
        move.WoozyCrouch = 0f;
        move.LeanOffset = Vector2.Zero;
    }

    private static void End(Entity e, ref KnockoutComponent ko)
    {
        if (ko.State != KnockoutState.None && e.Has<CombatActionComponent>()) e.Get<CombatActionComponent>().AutoDefend = ko.SavedAutoDefend;
        ClearMovement(e);
        ko.State = KnockoutState.None;
        ko.Time = 0f;
        ko.Rung = false;
        ko.Daze = MathF.Min(ko.Daze, ko.WoozyAt * 0.3f); // came round: the slate is (mostly) clean
        ko.Sway = Vector3.Zero;
        ko.SwayVelocity = Vector3.Zero;
    }

    // =========================================================================================================
    // The head lolls (OverlayAdditive stage, on top of whatever else plays)
    // =========================================================================================================

    [Event]
    public void OnPoseEvaluation(ref PoseEvaluationEvent ev)
    {
        if (ev.Stage != PoseEvaluationStage.OverlayAdditive) return;
        Entity rig = ev.RootEntity;
        PoseDazedLook(rig, ev);
        if (!rig.Has<KnockoutComponent>()) return;
        var ko = rig.Get<KnockoutComponent>();
        if (ko.State != KnockoutState.Woozy || !rig.Has<TransformComponent>()) return;
        float weight = MathF.Min(1f, ko.Time / 0.25f);
        Vector3 local = Vector3.Transform(ko.Sway, Quaternion.Inverse(rig.Get<TransformComponent>().Rotation));
        float n = ko.NoisePhase;
        // Lags the sway (heavy head on a loose neck) and drops a little forward overall.
        float pitch = (local.Z * 0.8f + 0.35f + 0.25f * MathF.Sin(n * 2.3f)) * ko.HeadLollDegrees * weight;
        float roll = (-local.X * 0.9f + 0.3f * MathF.Sin(n * 1.9f + 0.7f)) * ko.HeadLollDegrees * weight;
        const float deg = MathF.PI / 180f;
        var loll = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitX, pitch * deg) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, roll * deg));
        _bones = SkeletonHierarchy.BoneMap(rig);
        var half = Quaternion.Slerp(Quaternion.Identity, loll, 0.5f);
        if (_bones.TryGetValue("neck", out var neck)) RigPoseMath.RotateBoneInCharSpace(rig, neck, ev.WorkingBones, half);
        if (_bones.TryGetValue("head", out var head)) RigPoseMath.RotateBoneInCharSpace(rig, head, ev.WorkingBones, half);
    }
}
