using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.Systems.Ocean;
using Asswipe.Shared.YAML;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// The strokes of a swimmer: treading water upright, a breaststroke lying on the front, and a sidestroke lying on the side with the
/// head the way it goes, and flailing when it goes under. Which one it is comes from how the body goes through the water, so that everyone sees the same.
/// ManeuverAnimationSystem calls it, and leaves its other layers out while it says true.
/// </summary>
public sealed class SwimAnimationSystem : EntitySystem
{
    [Dependency] private SeaSystem _sea = default!;
    [Dependency] private RigGroundingSystem _grounding = default!;

    private const float Degrees = MathF.PI / 180f;

    public bool PoseSwim(Entity rig, in CombatMovementComponent move, in PoseEvaluationEvent ev)
    {
        if (!rig.Has<SwimPoseConfigComponent>() || !rig.Has<SwimPoseStateComponent>()) return false;
        ref readonly var cfg = ref rig.Get<SwimPoseConfigComponent>();
        ref var state = ref rig.Get<SwimPoseStateComponent>();
        bool swims = move.Mode == MovementMode.Swim;
        if (!swims && state.Weight.X < 1e-3f) { state = new SwimPoseStateComponent(); return false; }
        if (Proto.TryIndex<SwimStrokePrototype>(cfg.Tread) is not { } tread || Proto.TryIndex<SwimStrokePrototype>(cfg.Breast) is not { } breast
            || Proto.TryIndex<SwimStrokePrototype>(cfg.Side) is not { } side || Proto.TryIndex<SwimStrokePrototype>(cfg.Flail) is not { } flail) return false;

        // The way through the water as the body sees it: +X is its left.
        ref readonly var transform = ref rig.Get<TransformComponent>();
        Vector3 through = move.Velocity - (_sea.Into(transform.Position, true)?.Speed ?? Vector3.Zero);
        through = swims ? Vector3.Transform(through, Quaternion.Conjugate(transform.Rotation)) : Vector3.Zero;
        float level = MathF.Sqrt(through.X * through.X + through.Z * through.Z), speed = through.Length(), dt = MathF.Max(0f, ev.DeltaTime);
        bool sinks = swims && rig.Has<SwimmingComponent>() && rig.Get<SwimmingComponent>().Sinking;
        // Straight up or down there is no stroke to it.
        float stroking = sinks || level < cfg.Still ? 0f : Math.Clamp((speed - cfg.Still) / MathF.Max(cfg.Swims - cfg.Still, 0.01f), 0f, 1f);
        bool aside = MathF.Abs(through.X) > MathF.Abs(through.Z);
        Follow(ref state.Weight, swims ? 1f : 0f, cfg.Frequency, dt);
        Follow(ref state.Stroking, stroking, cfg.Frequency, dt);
        Follow(ref state.Flailing, sinks ? 1f : 0f, cfg.Frequency, dt);
        if (stroking > 0f)
        {
            Follow(ref state.Aside, aside ? -MathF.Sign(through.X) : 0f, cfg.Frequency, dt);
            Follow(ref state.Down, MathF.Atan2(-through.Y, level), cfg.TurnFrequency, dt);
        }
        float swimming = Math.Clamp(state.Weight.X, 0f, 1f), strokes = Math.Clamp(state.Stroking.X, 0f, 1f), onSide = Math.Clamp(state.Aside.X, -1f, 1f);
        float turned = MathF.Abs(onSide);
        state.Tread = Round(state.Tread, tread, speed, dt);
        state.Stroke = Round(state.Stroke, turned > 0.5f ? side : breast, speed, dt);
        state.Flail = Round(state.Flail, flail, speed, dt);

        Blend(ev, tread, state.Tread, swimming, false);
        Blend(ev, breast, state.Stroke, swimming * strokes, false);
        Blend(ev, side, state.Stroke, swimming * strokes * turned, onSide < 0f);
        Blend(ev, flail, state.Flail, swimming * Math.Clamp(state.Flailing.X, 0f, 1f), false);

        // Lies down about the hips, the head the way it goes.
        float lies = swimming * strokes, slant = float.Lerp(breast.Short, side.Short, turned) * Degrees;
        float forward = (MathF.PI / 2f - slant + state.Down.X) * lies * (1f - turned), over = (MathF.PI / 2f - slant + state.Down.X) * lies * onSide;
        var turn = Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, over), Quaternion.CreateFromAxisAngle(Vector3.UnitX, forward));
        var hips = new Vector3(0f, _grounding.HipHeight(rig, ev.WorkingBones), 0f);
        if (_grounding.RootBone(rig) is var root && root != Entity.Null)
            RigPoseMath.TransformRoot(rig, root, ev.WorkingBones, turn, hips, Vector3.UnitY * (float.Lerp(breast.Lift, side.Lift, turned) * lies));
        return swims;
    }

    private static void Follow(ref Vector2 value, float to, float frequency, float dt)
    {
        var (at, rate) = (value.X, value.Y);
        SpringDamper.Step(ref at, ref rate, to, frequency, 1f, dt);
        value = new Vector2(at, rate);
    }

    private static float Round(float phase, SwimStrokePrototype stroke, float speed, float dt) =>
        (phase + dt * (stroke.Metres > 0f ? speed / stroke.Metres : 1f / MathF.Max(stroke.Seconds, 0.1f))) % 1f;

    private static void Blend(in PoseEvaluationEvent ev, SwimStrokePrototype stroke, float phase, float weight, bool mirrored)
    {
        if (weight < 1e-3f || stroke.Keys.Count == 0) return;
        var (from, to, share) = stroke.At(phase);
        ProtoId<PosePrototype> Id(int key) => mirrored ? PoseCache.MirroredId(stroke.Keys[key].Pose.Id!) : stroke.Keys[key].Pose;
        if (ev.Bake(Id(from)) is { } a && ev.Bake(Id(to)) is { } b) PoseBaking.BlendBaked(ev.WorkingBones, ev.Baked!.Skeleton, a, b, share, weight);
        else
        {
            ev.Blend(Id(from), weight);
            ev.Blend(Id(to), weight * share);
        }
    }
}
