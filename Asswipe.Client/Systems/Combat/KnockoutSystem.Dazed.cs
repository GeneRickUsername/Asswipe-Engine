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

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Dazed and fading characters on their feet (<see cref="NerveComponent.Dazed"/>), after the knockouts in the same
/// update so the woozy stretch keeps the body while it lasts:
/// <list type="bullet">
/// <item><b>How dazed</b>: the most of a fading consciousness (<see cref="FadingFrom"/> down to <see cref="FadingTo"/>), the
/// brain's concussion (<see cref="NerveComponent.Daze"/>) and coming round from being knocked out cold
/// (<see cref="NerveComponent.Groggy"/>, <see cref="GroggySeconds"/>).</item>
/// <item><b>Dazed</b> (at <see cref="DazedAt"/>): it gets up off the floor but can't fight or steer. The combat layer gets
/// no intent and no auto-defence, the keys and the AI's steering are ignored, and every so often the wander picks where
/// its feet go next: a random direction at a shuffle, or standing still. Nothing checks where that leads, a wall or an
/// edge included. The head looks about (OverlayAdditive stage).</item>
/// <item><b>A slight stumble</b> under that (a concussion, a knock that built up daze): a small wandering sway the feet
/// drift after on top of whatever the keys do, so the body is unsteady but still fights.</item>
/// </list>
/// </summary>
public sealed partial class KnockoutSystem
{
    /// <summary>Dazed share at which the character can't fight or steer, and the share it has to fall under to come out of it.</summary>
    public float DazedAt { get; set; } = 0.5f;
    public float DazedUntil { get; set; } = 0.4f;
    /// <summary>Consciousness where fading starts to daze (0) and where it is fully dazed (1).</summary>
    public float FadingFrom { get; set; } = 0.8f;
    public float FadingTo { get; set; } = 0.5f;
    /// <summary>Concussion (NerveComponent.Daze) where it starts to daze and where it is fully dazed.</summary>
    public float ConcussionFrom { get; set; } = 0.2f;
    public float ConcussionTo { get; set; } = 0.6f;
    /// <summary>Seconds of coming round after being out cold: fully dazed, fading out over the last <see cref="GroggyFade"/>.</summary>
    public float GroggySeconds { get; set; } = 6f;
    public float GroggyFade { get; set; } = 2.5f;

    /// <summary>The wander: shuffle speed (m/s) range, seconds per leg range, and the share of legs spent standing still.</summary>
    public float WanderMinSpeed { get; set; } = 0.5f;
    public float WanderMaxSpeed { get; set; } = 1.1f;
    public float WanderMinTime { get; set; } = 1.2f;
    public float WanderMaxTime { get; set; } = 3.5f;
    public float WanderStillChance { get; set; } = 0.3f;
    /// <summary>How much the wander takes the feet (the movement's Woozy weight), and the knee bend while dazed.</summary>
    public float WanderHold { get; set; } = 0.85f;
    public float DazedCrouch { get; set; } = 0.12f;
    /// <summary>Looking about: how far the head turns (degrees, yaw and pitch) and the seconds between glances.</summary>
    public float LookYawDegrees { get; set; } = 70f;
    public float LookPitchDegrees { get; set; } = 18f;
    public float LookMinTime { get; set; } = 0.7f;
    public float LookMaxTime { get; set; } = 2f;

    /// <summary>
    /// The slight stumble: the most it takes the feet (kept under the 0.25 at which the movement and combat count it as
    /// woozy, so the body still fights), its sway speed (m/s) and lean (degrees) at full; reached at
    /// <see cref="StumbleConcussion"/> concussion or <see cref="StumbleDaze"/> of the knockout's woozy line.
    /// </summary>
    public float StumbleHold { get; set; } = 0.2f;
    public float SlightStumbleSpeed { get; set; } = 0.9f;
    public float SlightLeanDegrees { get; set; } = 6f;
    public float StumbleConcussion { get; set; } = 0.35f;
    public float StumbleDaze { get; set; } = 0.8f;

    public sealed class DazedState
    {
        public bool Dazed;
        /// <summary>Driving the movement's woozy fields this frame (so they are cleared once it stops).</summary>
        public bool Driving;
        public bool SavedAutoDefend = true;
        public float Time;
        /// <summary>The wander: where the feet go (world, across the ground; zero: standing) and seconds left of it.</summary>
        public Vector3 Wander;
        public float WanderLeft;
        public int Wanders;
        /// <summary>Head: the glance it turns toward (yaw, pitch, radians), where it is now, and seconds to the next glance.</summary>
        public Vector2 Glance, Look;
        public float GlanceLeft;
        /// <summary>The slight stumble's sway (world, across the ground) and its velocity, and its weight now.</summary>
        public Vector3 Sway, SwayVelocity;
        public float Phase;
        public float Stumble;
    }

    private readonly Dictionary<Entity, DazedState> _dazed = new();
    private readonly QueryDescription _dazedQuery = new QueryDescription().WithAll<NerveComponent, CombatMovementComponent, TransformComponent>();
    private readonly List<Entity> _dazedScratch = new();
    private readonly Random _wanderRandom = new(4127);

    /// <summary>Dazed state of a character (tests, debug).</summary>
    public DazedState? DazedOf(Entity rig) => _dazed.TryGetValue(rig, out var s) ? s : null;

    /// <summary>Starts coming round from being knocked out: dazed for <see cref="GroggySeconds"/>.</summary>
    private void StartGroggy(Entity e)
    {
        if (e.Has<NerveComponent>()) e.Get<NerveComponent>().Groggy = GroggySeconds;
    }

    private void StepDazed(float dt)
    {
        _dazedScratch.Clear();
        Core.World.Query(in _dazedQuery, (Entity e) => _dazedScratch.Add(e));
        foreach (var e in _dazedScratch)
        {
            if (!SkeletonHierarchy.IsAlive(e)) continue;
            if (!_dazed.TryGetValue(e, out var s)) _dazed[e] = s = new DazedState();
            StepDazed(e, s, dt);
        }
        if (_dazed.Count > _dazedScratch.Count + 8)
            foreach (var gone in _dazed.Keys.Where(k => !SkeletonHierarchy.IsAlive(k)).ToList()) _dazed.Remove(gone);
    }

    private static float Smooth(float a, float b, float x)
    {
        float t = Math.Clamp((x - a) / (b - a), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private void StepDazed(Entity e, DazedState s, float dt)
    {
        ref var n = ref e.Get<NerveComponent>();
        bool dead = IsDead(e);
        n.Groggy = MathF.Max(0f, n.Groggy - dt);
        float fading = Smooth(FadingFrom, FadingTo, n.Consciousness);
        float concussion = Smooth(ConcussionFrom, ConcussionTo, n.Daze);
        float groggy = n.Groggy > 0f ? MathF.Min(1f, 0.45f + 0.55f * n.Groggy / MathF.Max(0.1f, GroggyFade)) : 0f;
        n.Dazed = dead ? 0f : MathF.Max(fading, MathF.Max(concussion, groggy));
        float dazedNow = n.Dazed;

        var ko = e.Has<KnockoutComponent>() ? e.Get<KnockoutComponent>() : default;
        bool knockout = e.Has<KnockoutComponent>() && ko.State != KnockoutState.None;
        ref var move = ref e.Get<CombatMovementComponent>();
        bool standing = !dead && !knockout && !IsDown(e) && move.Mode != MovementMode.Disabled && !move.GettingUp
                        && !(e.Has<RagdollComponent>() && e.Get<RagdollComponent>().Mode is RagdollMode.Active or RagdollMode.Limp)
                        && !(e.Has<HitReactionComponent>() && e.Get<HitReactionComponent>() is { Staggering: true } or { Dying: true });

        bool wasDazed = s.Dazed;
        s.Dazed = dazedNow >= (wasDazed ? DazedUntil : DazedAt) && !dead;
        if (wasDazed && !s.Dazed && e.Has<CombatActionComponent>()) e.Get<CombatActionComponent>().AutoDefend = s.SavedAutoDefend;
        if (!wasDazed && s.Dazed)
        {
            if (e.Has<CombatActionComponent>()) s.SavedAutoDefend = e.Get<CombatActionComponent>().AutoDefend;
            s.Time = 0f;
            s.WanderLeft = 0f;
        }

        // The slight stumble: a concussion, or daze from knocks that hasn't rocked it yet.
        float koShare = e.Has<KnockoutComponent>() && ko.State == KnockoutState.None ? ko.Daze / MathF.Max(0.01f, ko.WoozyAt) : 0f;
        float stumble = MathF.Max(Smooth(0.03f, StumbleConcussion, n.Daze), Smooth(0.3f, StumbleDaze, koShare));
        s.Stumble += (stumble - s.Stumble) * MathF.Min(1f, dt * 3f);

        if (!standing)
        {
            // The knockout (woozy, falling, out) or the floor has the body.
            if (s.Driving && !knockout) ClearMovement(e);
            s.Driving = false;
            return;
        }

        if (!s.Dazed && s.Stumble < 0.02f)
        {
            if (s.Driving) ClearMovement(e);
            s.Driving = false;
            return;
        }

        StepSway(s, dt, s.Dazed ? 0.6f : 1f);
        var rotation = e.Get<TransformComponent>().Rotation;
        Vector3 local = Vector3.Transform(s.Sway, Quaternion.Inverse(rotation)); // body frame: +Z forward, +X left
        Vector3 up = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, rotation));
        s.Driving = true;

        if (!s.Dazed)
        {
            // Unsteady, still fighting: the feet drift after the sway on top of what the keys do.
            float w = s.Stumble;
            Vector3 v = move.Velocity - up * Vector3.Dot(move.Velocity, up);
            move.Woozy = StumbleHold * w;
            move.StumbleVelocity = v + s.Sway * SlightStumbleSpeed * w;
            move.WoozyCrouch = 0.08f * w;
            move.LeanOffset = new Vector2(local.Z, local.X) * SlightLeanDegrees * w;
            return;
        }

        // Dazed: no say over the feet or the fists. The wander picks where the feet go next, whatever is there.
        s.Time += dt;
        s.WanderLeft -= dt;
        if (s.WanderLeft <= 0f)
        {
            s.Wanders++;
            s.WanderLeft = WanderMinTime + (WanderMaxTime - WanderMinTime) * _wanderRandom.NextSingle();
            if (_wanderRandom.NextSingle() < WanderStillChance) s.Wander = Vector3.Zero;
            else
            {
                float a = _wanderRandom.NextSingle() * MathF.Tau;
                Vector3 fwd = Vector3.Transform(Vector3.UnitZ, rotation);
                fwd -= up * Vector3.Dot(fwd, up);
                fwd = fwd.LengthSquared() > 1e-6f ? Vector3.Normalize(fwd) : Vector3.UnitZ;
                Vector3 left = Vector3.Normalize(Vector3.Cross(up, fwd));
                float speed = WanderMinSpeed + (WanderMaxSpeed - WanderMinSpeed) * _wanderRandom.NextSingle();
                s.Wander = (fwd * MathF.Cos(a) + left * MathF.Sin(a)) * speed;
            }
        }
        float weight = MathF.Min(1f, s.Time / 0.4f);
        move.Woozy = WanderHold * weight;
        move.StumbleVelocity = s.Wander + s.Sway * 0.35f;
        move.WoozyCrouch = DazedCrouch * weight;
        move.LeanOffset = new Vector2(local.Z, local.X) * (SlightLeanDegrees * 0.8f) * weight;
        move.Intent.Move = Vector2.Zero;
        move.Intent.Run = false;
        move.Intent.Jump = false;
        move.Intent.Roll = false;
        move.Intent.Duck = false;
        move.Intent.Grip = false;
        move.HasFaceTarget = false;
        move.HasLookTarget = false;
        if (e.Has<CombatActionComponent>())
        {
            ref var act = ref e.Get<CombatActionComponent>();
            act.Intent = default;
            act.AutoDefend = false;
        }

        // Glances: the head turns toward somewhere new every so often.
        s.GlanceLeft -= dt;
        if (s.GlanceLeft <= 0f)
        {
            s.GlanceLeft = LookMinTime + (LookMaxTime - LookMinTime) * _wanderRandom.NextSingle();
            const float deg = MathF.PI / 180f;
            s.Glance = new Vector2((_wanderRandom.NextSingle() * 2f - 1f) * LookYawDegrees * deg,
                                   (_wanderRandom.NextSingle() * 2f - 1f) * LookPitchDegrees * deg);
        }
        s.Look += (s.Glance - s.Look) * MathF.Min(1f, dt * 2.5f);
    }

    /// <summary>A wandering lean (two incommensurate sines per axis), loosely sprung to upright.</summary>
    private static void StepSway(DazedState s, float dt, float size)
    {
        s.Phase += dt;
        float p = s.Phase;
        Vector3 push = new(MathF.Sin(p * 1.3f) + 0.6f * MathF.Sin(p * 2.9f + 1.1f), 0f, MathF.Sin(p * 1.1f + 2.3f) + 0.6f * MathF.Sin(p * 2.3f + 0.2f));
        s.SwayVelocity += (push * 1.6f * size - s.Sway * 4f - s.SwayVelocity * 2f) * dt;
        s.Sway += s.SwayVelocity * dt;
        s.Sway.Y = 0f;
        float len = s.Sway.Length();
        if (len > 1f) s.Sway /= len;
    }

    /// <summary>Overlay: a dazed head looks about (on top of whatever else plays; the woozy loll has its own).</summary>
    private void PoseDazedLook(Entity rig, in PoseEvaluationEvent ev)
    {
        if (!_dazed.TryGetValue(rig, out var s) || !s.Dazed || !s.Driving) return;
        float w = MathF.Min(1f, s.Time / 0.4f);
        if (w <= 0.001f) return;
        _bones.Clear();
        SkeletonHierarchy.BuildBoneNameMap(rig, _bones);
        // Turn about the body's up axis, then nod: split between the neck and the head. A little droop under it.
        var look = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, s.Look.X * w)
                                        * Quaternion.CreateFromAxisAngle(Vector3.UnitX, (s.Look.Y + 0.12f) * w));
        var half = Quaternion.Slerp(Quaternion.Identity, look, 0.5f);
        if (_bones.TryGetValue("neck", out var neck)) RigPoseMath.RotateBoneInCharSpace(rig, neck, ev.WorkingBones, half);
        if (_bones.TryGetValue("head", out var head)) RigPoseMath.RotateBoneInCharSpace(rig, head, ev.WorkingBones, half);
    }
}
