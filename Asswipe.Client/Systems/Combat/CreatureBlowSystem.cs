using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Systems.Body;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Creatures that are made of parts strike with them (<see cref="CreatureBlowsComponent"/>): the bone draws back, goes for the
/// enemy that its brain has picked, and hits whatever of it is in the way. It needs no poses, only the reach of the part.
/// </summary>
public sealed class CreatureBlowSystem : EntitySystem
{
    [Dependency] private DamageSystem _damage = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    /// <summary>After the brain and the movement, before the pose.</summary>
    public override int Order => -60;

    private readonly QueryDescription _query = new QueryDescription().WithAll<CreatureBlowsComponent, TransformComponent>();
    private readonly List<Entity> _list = new();
    private readonly Random _random = new(77);

    /// <summary>Every blow that got there (tests, debug).</summary>
    public readonly List<AppliedHit> RecentHits = new();

    public override void Update(float deltaTime)
    {
        float dt = Math.Clamp(deltaTime, 0f, 0.1f);
        _list.Clear();
        Core.World.Query(in _query, (Entity e) => _list.Add(e));
        foreach (var e in _list) if (SkeletonHierarchy.IsAlive(e)) Step(e, dt);
    }

    private void Step(Entity e, float dt)
    {
        ref var blows = ref e.Get<CreatureBlowsComponent>();
        if (!Able(e)) { blows.Now = -1; return; }
        blows.Wait -= dt;
        if (blows.Now < 0)
        {
            if (blows.Wait > 0f || !e.Has<AiComponent>() || e.Get<AiComponent>().Target is var enemy && !SkeletonHierarchy.IsAlive(enemy)) return;
            Start(e, e.Get<AiComponent>().Target);
            return;
        }

        var now = blows.Blows[blows.Now];
        blows.Time += dt;
        // It can still follow while it draws back, not once it is on its way.
        if (blows.Time < now.Blow.Windup && SkeletonHierarchy.IsAlive(blows.Target) && TryAim(e, now, blows.Target, out var aim)) blows.Aim = aim;
        if (!blows.Landed && blows.Time >= now.Blow.Windup + now.Blow.Out)
        {
            blows.Landed = true;
            Land(e, now, blows.Aim);
            // What it hit can have ended it.
            if (!SkeletonHierarchy.IsAlive(e) || !e.Has<CreatureBlowsComponent>()) return;
            blows = ref e.Get<CreatureBlowsComponent>();
        }
        if (blows.Time < now.Blow.Windup + now.Blow.Out + now.Blow.Back) return;
        blows.Now = -1;
        if (!e.Has<AiComponent>()) return;
        var ai = e.Get<AiComponent>();
        blows.Wait = (ai.AttackIntervalMin + (ai.AttackIntervalMax - ai.AttackIntervalMin) * _random.NextSingle()) * (1f - 0.5f * Math.Clamp(ai.Aggression, 0f, 1f));
    }

    private static bool Able(Entity e) => !e.Has<DeadComponent>()
        && !(e.Has<RagdollComponent>() && e.Get<RagdollComponent>().Mode is RagdollMode.Active or RagdollMode.Limp)
        && !(e.Has<HitReactionComponent>() && e.Get<HitReactionComponent>() is var hurt && (hurt.KnockedDown || hurt.Dying || hurt.Dead));

    /// <summary>Strikes with the next blow that gets to the enemy. False when none does.</summary>
    public bool Start(Entity e, Entity enemy)
    {
        ref var blows = ref e.Get<CreatureBlowsComponent>();
        for (int i = 1; i <= blows.Blows.Count; i++)
        {
            int at = (blows.Last + i) % blows.Blows.Count;
            if (LimbSystem.Gone(e, blows.Blows[at].Bone) || !TryAim(e, blows.Blows[at], enemy, out var aim)) continue;
            (blows.Now, blows.Last, blows.Time, blows.Landed, blows.Target, blows.Aim) = (at, at, 0f, false, enemy, aim);
            return true;
        }
        return false;
    }

    private bool TryAim(Entity e, CreatureBlow blow, Entity enemy, out Vector3 aim)
    {
        aim = default;
        var bones = _damage.BoneMap(e);
        if (!bones.TryGetValue(blow.From, out var from) || !SkeletonHierarchy.IsAlive(from) || _damage.ProfileOf(enemy) is not { } body) return false;
        var start = from.Get<TransformComponent>().WorldMatrix.GetTranslation();
        // The nearest of it that is there.
        double best = blow.Reach + blow.Blow.Width;
        bool found = false;
        foreach (var shape in body.Bodies)
        {
            if (LimbSystem.Gone(enemy, shape.Bone) || !_damage.TryGetColliderPose(enemy, shape.Bone, out var pose, out _)) continue;
            var way = pose.Center - start;
            double off = way.Length - shape.Radius;
            if (off >= best) continue;
            (best, found) = (off, true);
            aim = (pose.Center - e.Get<TransformComponent>().Position).ToFloat();
        }
        return found;
    }

    private void Land(Entity e, CreatureBlow blow, Vector3 aim)
    {
        if (!_damage.BoneMap(e).TryGetValue(blow.From, out var from) || !SkeletonHierarchy.IsAlive(from)) return;
        var start = from.Get<TransformComponent>().WorldMatrix.GetTranslation();
        var way = (e.Get<TransformComponent>().Position + aim.ToDouble() - start).ToFloat();
        if (way.LengthSquared() < 1e-6f) return;
        way = Vector3.Normalize(way);
        if (!_damage.Raycast(start, way, blow.Reach + blow.Blow.Width, out var hit, e, blow.Blow.Width)) return;
        var input = DamageInput.Melee(blow.Blow.Type, blow.Blow.Mass, blow.Blow.Speed, blow.Blow.Damage, blow.Blow.Sharpness).WithDirection(way);
        input.Motion = way * blow.Blow.Speed;
        if (RecentHits.Count > 64) RecentHits.RemoveAt(0);
        RecentHits.Add(_damage.ApplyHit(hit, input, e));
    }

    [Event]
    public void OnPose(ref PoseEvaluationEvent ev)
    {
        if (ev.Stage != PoseEvaluationStage.IkOverrides || !ev.RootEntity.Has<CreatureBlowsComponent>() || !ev.RootEntity.Has<FabrikChainSourceComponent>()) return;
        var blows = ev.RootEntity.Get<CreatureBlowsComponent>();
        if (blows.Now < 0) return;
        var now = blows.Blows[blows.Now];
        var chains = ev.RootEntity.Get<FabrikChainSourceComponent>().Chains;
        int chain = chains?.FindIndex(c => c.EndEffectorBone == now.Bone) ?? -1;
        if (chain < 0 || !ev.Bones.TryGetValue(now.Bone, out var bone) || !ev.Bones.TryGetValue(now.From, out var from)) return;
        var root = ev.RootEntity.Get<TransformComponent>().Position;
        var rest = (bone.Get<TransformComponent>().WorldMatrix.GetTranslation() - root).ToFloat();
        var start = (from.Get<TransformComponent>().WorldMatrix.GetTranslation() - root).ToFloat();
        var spec = chains![chain];
        spec.TargetPosition = root + PathAt(now, blows.Time, rest, start, blows.Aim).ToDouble();
        spec.Claimed = true;
        chains[chain] = spec;
    }

    /// <summary>Where the bone is on its way: back, out to the aim, and home.</summary>
    public static Vector3 PathAt(CreatureBlow blow, float time, Vector3 rest, Vector3 from, Vector3 aim)
    {
        var way = aim - from;
        var ahead = way.LengthSquared() > 1e-8f ? Vector3.Normalize(way) : Vector3.UnitZ;
        var hit = from + ahead * MathF.Min(way.Length(), blow.Reach);
        var back = rest - ahead * (blow.Reach * blow.Blow.DrawBack);
        static float Soft(float t) => t * t * (3f - 2f * t);
        static float Share(float t, float of) => of > 0f ? Math.Clamp(t / of, 0f, 1f) : 1f;
        if (time < blow.Blow.Windup) return Vector3.Lerp(rest, back, Soft(Share(time, blow.Blow.Windup)));
        time -= blow.Blow.Windup;
        if (time < blow.Blow.Out) return Vector3.Lerp(back, hit, Share(time, blow.Blow.Out));
        return Vector3.Lerp(hit, rest, Soft(Share(time - blow.Blow.Out, blow.Blow.Back)));
    }
}
