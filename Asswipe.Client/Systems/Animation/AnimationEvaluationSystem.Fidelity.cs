using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Systems.Networking;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Systems.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.Weapons;

namespace Asswipe.Client.Systems.Animation;

public sealed partial class AnimationEvaluationSystem
{
    [Dependency] private NetworkPlayerSystem _players = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;

    public bool FidelityEnabled { get; set; } = true;
    public float FullRange = 6f, NearRange = 22f, MidRange = 65f;
    public int DeferredRigs { get; private set; }
    public int NearRigs { get; private set; }
    public int MidRigs { get; private set; }
    public int FarRigs { get; private set; }

    private sealed class Cadence
    {
        public float Elapsed, Credit, Period;
        public double BoostUntil;
        public int Frame;
        public bool Deferred;
        public Entity Root;
        public bool MotorDriven;
        public int Lost;
        public Matrix4x4[]? From, Display;
        public float BlendTime;
        public float DistSq;
        public bool SkipSecondaryIk;
        public bool DisplayActive;
    }

    private static readonly Limb[] TrackedLimbs = Enum.GetValues<Limb>();
    private readonly Dictionary<Entity, Cadence> _cadences = new();
    private int _frame;
    private double _clock;
    private int _eyeSlot;
    private readonly HashSet<Entity> _engaged = new();

    private bool NearCamera(Entity rig)
    {
        if (rig == _players.LocalPlayer || !SkeletonHierarchy.IsAlive(rig) || !rig.Has<TransformComponent>()) return true;
        var pos = rig.Get<TransformComponent>().Position;
        // Promote engaged combatants to full 60 Hz only within 5 m in large crowds (8 m normally); 5-22 m stays smooth at 30 Hz + TRS slerp!
        double engageRangeSq = _rigs.Count > 150 ? 4.0 * 4.0 : (_rigs.Count > 100 ? 5.0 * 5.0 : 8.0 * 8.0);
        return (pos - RenderFrameContext.Eye).LengthSquared <= engageRangeSq;
    }

    // Gather both sides before scheduling so entity iteration order cannot delay a defender.
    // Only promote fighters within NearRange of the camera so 300-player battles obey OptionalRigBudget!
    private void CollectEngagements()
    {
        _engaged.Clear();
        bool crowd = _rigs.Count > 60;
        foreach (var rig in _rigs)
        {
            if (!SkeletonHierarchy.IsAlive(rig)) continue;
            bool isLocal = rig == _players.LocalPlayer;
            bool near = isLocal || NearCamera(rig);
            if (crowd && !near) continue;
            if (rig.Has<CombatActionComponent>())
            {
                ref readonly var action = ref rig.Get<CombatActionComponent>();
                if (near && (action.State != CombatActionState.Idle || action.Blocking ||
                    SkeletonHierarchy.IsAlive(action.ClinchWith)))
                {
                    _engaged.Add(rig);
                    _engaged.Add(action.ClinchWith);
                    _engaged.Add(action.StrikeTarget);
                }
                if (isLocal) _engaged.Add(action.StrikeTarget);
            }
            if (near && rig.Has<BindComponent>() && rig.Get<BindComponent>().Bound)
            {
                _engaged.Add(rig);
                _engaged.Add(rig.Get<BindComponent>().Opponent);
            }
            if (near && rig.Has<CreatureBlowsComponent>() && rig.Get<CreatureBlowsComponent>().Now >= 0)
            {
                _engaged.Add(rig);
                _engaged.Add(rig.Get<CreatureBlowsComponent>().Target);
            }
        }
    }

    [Event]
    public void OnFidelityHit(ref CharacterHitEvent ev) => Promote(ev.Target);

    [Event]
    public void OnFidelityShot(ref FirearmTriggerEvent ev) => Promote(ev.Shooter);

    private void Promote(Entity rig)
    {
        if (!SkeletonHierarchy.IsAlive(rig) || !NearCamera(rig)) return;
        if (!_cadences.TryGetValue(rig, out var c)) _cadences.Add(rig, c = new Cadence());
        c.BoostUntil = _clock + 0.5;
    }

    private void BeginCadence(float dt)
    {
        _frame++;
        _clock += dt;
        DeferredRigs = NearRigs = MidRigs = FarRigs = 0;
        _eyeSlot = _spaces.Map.Several ? _spaces.SlotAt(RenderFrameContext.Eye) : 0;
        CollectEngagements();
        if ((_frame & 63) != 0) return;
        _deadRigs.Clear();
        foreach (var (rig, c) in _cadences)
            if (c.Frame != _frame - 1) _deadRigs.Add(rig);
        foreach (var rig in _deadRigs) _cadences.Remove(rig);
    }

    // Only presentation passes follow this schedule. Explicit editor and gameplay solves always run.
    public bool Deferred(Entity rig) => _cadences.TryGetValue(rig, out var c) && c.Frame == _frame && c.Deferred;

    /// <summary>True for distant AI rigs whose baked poses already solved effectors (skip redundant secondary world IK &amp; raycasts).</summary>
    public bool SkipSecondaryIk(Entity rig) => _cadences.TryGetValue(rig, out var c) && c.Frame == _frame && c.SkipSecondaryIk;

    public bool ReusePalette(Entity rig)
    {
        if (SkeletonHierarchy.IsAlive(rig) && rig.Has<RagdollComponent>() && rig.Get<RagdollComponent>().Asleep)
            return true;
        return _cadences.TryGetValue(rig, out var c) && c.Frame == _frame && !c.MotorDriven && c.Deferred;
    }

    public float PresentationPeriod(Entity rig) =>
        _cadences.TryGetValue(rig, out var c) && c.Frame == _frame ? c.Period : 0f;

    // Keep display smoothing out of the skeleton and the palette used for damage and IK.
    public Matrix4x4[] DisplayPalette(Entity rig, Matrix4x4[] current) =>
        _cadences.TryGetValue(rig, out var c) && c.Frame == _frame && c.DisplayActive && c.Display?.Length == current.Length
            ? c.Display : current;

    public void SmoothPalette(Entity rig, Matrix4x4[] current, float dt)
    {
        if (!_cadences.TryGetValue(rig, out var c) || c.Frame != _frame) return;
        // Only smooth near-camera rigs (<= 10 m) without nulling/re-allocating cached buffers on boundary crossings (zero GC churn!).
        if (c.MotorDriven || c.Period <= dt || c.Period == 0f || c.Period >= 1f / 16f || c.DistSq > 10f * 10f)
        {
            c.DisplayActive = false;
            return;
        }
        if (c.Display?.Length != current.Length || c.From == null)
        {
            c.Display = new Matrix4x4[current.Length];
            c.From = new Matrix4x4[current.Length];
            current.AsSpan().CopyTo(c.Display);
            current.AsSpan().CopyTo(c.From);
            c.BlendTime = c.Period;
            c.DisplayActive = true;
            return;
        }
        if (!c.DisplayActive)
        {
            current.AsSpan().CopyTo(c.Display);
            current.AsSpan().CopyTo(c.From);
            c.BlendTime = c.Period;
            c.DisplayActive = true;
            return;
        }
        if (!c.Deferred)
        {
            (c.From, c.Display) = (c.Display, c.From);
            c.BlendTime = 0f;
        }
        c.BlendTime += dt;
        float weight = Math.Clamp(c.BlendTime / c.Period, 0f, 1f);
        // Full TRS Decompose + Slerp close-up (<= 7 m); fast SIMD Matrix4x4.Lerp at 7-10 m.
        bool fullTrs = c.DistSq <= 7f * 7f;
        for (int i = 0; i < current.Length; i++)
        {
            if (fullTrs && Matrix4x4.Decompose(c.From[i], out var sA, out var rA, out var tA)
                && Matrix4x4.Decompose(current[i], out var sB, out var rB, out var tB))
            {
                if (Quaternion.Dot(rA, rB) < 0f) rB = -rB;
                var s = Vector3.Lerp(sA, sB, weight);
                var r = Quaternion.Normalize(Quaternion.Slerp(rA, rB, weight));
                var t = Vector3.Lerp(tA, tB, weight);
                c.Display[i] = Matrix4x4.CreateScale(s) * Matrix4x4.CreateFromQuaternion(r) * Matrix4x4.CreateTranslation(t);
            }
            else
            {
                c.Display[i] = Matrix4x4.Lerp(c.From[i], current[i], weight);
            }
        }
    }

    public int OptionalRigBudget { get; set; } = 10;
    private readonly List<(Entity Rig, Cadence State)> _optional = new();

    private void RunOptional()
    {
        int baseLimit = Math.Max(1, OptionalRigBudget);
        int limit = _rigs.Count > 150 ? Math.Min(baseLimit, 2) : (_rigs.Count > 100 ? Math.Min(baseLimit, 4) : baseLimit);
        if (_optional.Count > limit)
            _optional.Sort(static (a, b) => b.State.Elapsed.CompareTo(a.State.Elapsed));
        int used = 0;
        foreach (var (rig, c) in _optional)
        {
            if (!SkeletonHierarchy.IsAlive(rig)) continue;
            if (used++ >= limit) { DeferredRigs++; continue; }
            c.Deferred = false;
            c.Credit = MathF.Max(0f, c.Credit - c.Period) % c.Period;
            float elapsed = c.Elapsed;
            c.Elapsed = 0f;
            EvaluateRig(rig, elapsed);
        }
    }

    private bool Due(Entity rig, ref float dt)
    {
        if (!_cadences.TryGetValue(rig, out var c)) _cadences.Add(rig, c = new Cadence());
        var root = rig.Has<SkeletonComponent>() ? rig.Get<SkeletonComponent>().RootBone : Entity.Null;
        bool fresh = c.Frame == 0 || c.Frame != _frame - 1 || root != c.Root;
        if ((fresh || ((rig.Id + _frame) & 7) == 0) && rig.Has<LimbsComponent>())
        {
            int lost = 0;
            foreach (var limb in TrackedLimbs)
                if (LimbSystem.StateOf(rig, limb) == LimbState.Gone) lost |= 1 << (int)limb;
            fresh |= c.Lost != lost;
            c.Lost = lost;
        }
        if (fresh) c.DisplayActive = false;
        c.Frame = _frame;
        c.Root = root;
        bool motors = rig.Has<RagdollComponent>() && rig.Get<RagdollComponent>().Mode == RagdollMode.Active;
        fresh |= motors != c.MotorDriven;
        c.MotorDriven = motors;
        float period = PeriodFor(rig, c);
        if (period > 0f)
        {
            if (period >= 0.1f) FarRigs++;
            else if (period >= 1f / 15f) MidRigs++;
            else NearRigs++;
        }
        c.Elapsed += dt;
        c.Credit += dt;
        if (fresh)
        {
            // Spread the next deadlines across frames even for a group spawned together.
            c.Credit = period * (unchecked((uint)rig.Id * 2654435761u) >> 8) / 16777216f;
            c.Period = period;
        }
        else if (period != c.Period)
        {
            // Smoothly update cadence without bypassing OptionalRigBudget (prevents 300-NPC thundering-herd spikes on mass pain/combat!).
            c.Period = period;
            if (period > 0f)
            {
                c.Credit = MathF.Min(c.Credit, period);
                DeferredRigs++;
                c.Deferred = true;
                return false;
            }
        }
        else if (period > 0f && c.Credit + 1e-6f < period)
        {
            DeferredRigs++;
            c.Deferred = true;
            return false;
        }
        else if (period > 0f)
        {
            c.Deferred = true;
            _optional.Add((rig, c));
            return false;
        }
        else c.Credit = 0f;
        c.Deferred = false;
        dt = c.Elapsed;
        c.Elapsed = 0f;
        return true;
    }

    public bool ReducePassiveJoints(Entity rig, in RagdollComponent rd, bool reduced)
    {
        if (!FidelityEnabled || RenderFrameContext.MapEditorView || !rd.HasRootBody ||
            rig == _players.LocalPlayer || _engaged.Contains(rig) ||
            (_cadences.TryGetValue(rig, out var c) && _clock < c.BoostUntil)) return false;
        if (!rd.PhysicsOwnsPose && !(rd.Mode == RagdollMode.Active && rd.PhysicsWeight >= 1f &&
            !rd.HoldRoot && rig.Has<NerveComponent>() && rig.Get<NerveComponent>().InPain)) return false;
        var point = rd.RootBodyPosition;
        int slot = _spaces.SlotAt(point);
        if (slot != _eyeSlot)
        {
            if (!_ships.Between(slot, _eyeSlot, out var pose)) return true;
            point = pose.Of(point);
        }
        float range = reduced ? FullRange : FullRange + 4f;
        return (point - RenderFrameContext.Eye).LengthSquared > range * range;
    }

    private float PeriodFor(Entity rig, Cadence c)
    {
        c.DistSq = 0f;
        c.SkipSecondaryIk = false;
        if (!FidelityEnabled || RenderFrameContext.MapEditorView || rig == _players.LocalPlayer ||
            _engaged.Contains(rig) || rig.Has<PredictedLocallyComponent>() || _clock < c.BoostUntil ||
            !rig.Has<RagdollComponent>() || !rig.Has<TransformComponent>()) return 0f;

        ref readonly var rd = ref rig.Get<RagdollComponent>();
        bool pain = rig.Has<NerveComponent>() && rig.Get<NerveComponent>().InPain;
        bool painDrive = pain && rd.Mode == RagdollMode.Active && rd.PhysicsWeight >= 1f &&
            rd.HasRootBody && !rd.HoldRoot && rig.Has<HitReactionComponent>() &&
            rig.Get<HitReactionComponent>().HeldDown && !rig.Get<HitReactionComponent>().Stumbling;
        if (painDrive)
        {
            // Downed, writhing ragdolls only feed muscle targets: 20 Hz near the camera, slower farther away.
            var p = rd.RootBodyPosition;
            double pd2 = (p - RenderFrameContext.Eye).LengthSquared;
            c.DistSq = (float)pd2;
            c.SkipSecondaryIk = pd2 > 10.0 * 10.0;
            if (pd2 > 28.0 * 28.0) return 1f / 6f;
            if (pd2 > 14.0 * 14.0) return 1f / 12f;
            return 1f / 20f;
        }
        if (rd.Mode != RagdollMode.Animated)
        {
            var rpos = rd.HasRootBody ? rd.RootBodyPosition : rig.Get<TransformComponent>().Position;
            double rd2 = (rpos - RenderFrameContext.Eye).LengthSquared;
            c.DistSq = (float)rd2;
            c.SkipSecondaryIk = rd2 > 10.0 * 10.0;
            if (rd2 <= FullRange * FullRange) return 0f;
            if (rd2 <= 14.0 * 14.0) return 1f / 20f;
            if (rd2 <= 28.0 * 28.0) return 1f / 12f;
            return 1f / 6f;
        }
        // Distance-throttle even aiming/hand-reaching soldiers past FullRange so 300 aiming squadmates obey OptionalRigBudget!
        var point = rig.Get<TransformComponent>().WorldMatrix.GetTranslation();
        if (_spaces.Map.Several)
        {
            int slot = _spaces.SlotAt(point);
            if (slot != _eyeSlot)
            {
                if (!_ships.Between(slot, _eyeSlot, out var pose)) { c.DistSq = 1e6f; c.SkipSecondaryIk = true; return 1f / 8f; }
                point = pose.Of(point);
            }
        }
        var offset = (point - RenderFrameContext.Eye).ToFloat();
        float d2 = offset.LengthSquared();
        if (!float.IsFinite(d2)) return 0f;
        c.DistSq = d2;
        // Past 16 m, baked poses already have solved authored effectors: skip expensive secondary world IK target raycasts & FABRIK!
        bool climbing = rig.Has<Asswipe.Shared.Components.Movement.CombatMovementComponent>()
            && rig.Get<Asswipe.Shared.Components.Movement.CombatMovementComponent>().Mode is Asswipe.Shared.Components.Movement.MovementMode.Climb
                or Asswipe.Shared.Components.Movement.MovementMode.Scramble
                or Asswipe.Shared.Components.Movement.MovementMode.LedgeHang
                or Asswipe.Shared.Components.Movement.MovementMode.LedgeClimb;
        c.SkipSecondaryIk = d2 > 16f * 16f && !climbing && rig.Has<Asswipe.Shared.Components.AI.AiComponent>();
        if (pain)
        {
            // Sample the flail and clutch targets. The physical body still moves every step.
            if (d2 <= FullRange * FullRange) return 0f;
            if (d2 <= 16f * 16f) return 1f / 20f;
            return d2 <= 30f * 30f ? 1f / 10f : 1f / 6f;
        }
        if (d2 <= FullRange * FullRange) return 0f;
        // A generous rear margin avoids flicker at the edge of a wide view.
        if (Vector3.Dot(offset, RenderFrameContext.CameraForward) < -2f) { c.SkipSecondaryIk = rig.Has<Asswipe.Shared.Components.AI.AiComponent>(); return 1f / 4f; }
        if (d2 <= NearRange * NearRange) return 1f / 30f;
        return d2 <= MidRange * MidRange ? 1f / 15f : 1f / 8f;
    }
}
