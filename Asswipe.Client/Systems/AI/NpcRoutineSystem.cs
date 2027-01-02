using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.AI;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Dialogue;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Movement;
using Asswipe.Shared.Systems.Movement;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.AI;

/// <summary>
/// Quest-safe scheduled NPC routine controller running at <c>Order = -74</c> (immediately before <see cref="AiSystem"/>
/// at <c>-73</c>). Enforces a strict 5-level priority stack so NPCs never break quests or jitter-fight over smart objects:
/// <list type="number">
/// <item>Essential NPC downed / off-screen recovery (<c>SHOT_RETURN</c> anti-softlock).</item>
/// <item>Active combat (yields completely to <see cref="AiSystem"/>).</item>
/// <item>Physical grab chase (<c>TRY_GRAB_PLAYER</c> — grab on contact or abort with <c>DODGED_GRAB_PISSED</c>).</item>
/// <item>Conversation lock (stops walking and faces the player while talking).</item>
/// <item>World event override or scheduled <see cref="SmartObjectComponent"/> activity with exclusive leasing &amp; zone tether.</item>
/// </list>
/// </summary>
public sealed class NpcRoutineSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -74;

    public WorldClockState Clock { get; } = new();

    private readonly QueryDescription _smartObjects = new QueryDescription()
        .WithAll<SmartObjectComponent, TransformComponent>();
    private readonly QueryDescription _routineNpcs = new QueryDescription()
        .WithAll<NpcRoutineComponent, CombatMovementComponent, TransformComponent>()
        .WithNone<Asswipe.Shared.Components.PossessedComponent>();
    private readonly QueryDescription _players = new QueryDescription()
        .WithAll<CombatMovementComponent, TransformComponent>();

    private readonly List<Entity> _smartObjectCache = new();
    private readonly List<Entity> _npcCache = new();

    public override void Update(float deltaTime)
    {
        float dt = Math.Clamp(deltaTime, 0f, 0.1f);

        if (Clock.Advance(dt, out int prevH, out int curH))
        {
            var ev = new WorldClockHourChangedEvent { PreviousHour = prevH, CurrentHour = curH, Day = Clock.Day };
            EventBus.Send(ref ev);
        }

        _smartObjectCache.Clear();
        Core.World.Query(in _smartObjects, (Entity e, ref SmartObjectComponent so) =>
        {
            if (so.OccupiedBy != Entity.Null)
            {
                so.LeaseSecondsLeft -= dt;
                if (so.LeaseSecondsLeft <= 0f || !so.OccupiedBy.IsAlive())
                {
                    so.OccupiedBy = Entity.Null;
                    so.LeaseSecondsLeft = 0f;
                }
            }
            _smartObjectCache.Add(e);
        });

        Entity player = FindPlayer();
        Vector3D<double> playerPos = player != Entity.Null ? player.Get<TransformComponent>().Position : default;

        _npcCache.Clear();
        Core.World.Query(in _routineNpcs, (Entity e) => _npcCache.Add(e));

        for (int i = 0; i < _npcCache.Count; i++)
        {
            Entity npc = _npcCache[i];
            if (!npc.IsAlive()) continue;
            TickNpc(npc, player, playerPos, dt);
        }
    }

    [Event]
    public void OnDialogueAction(ref DialogueActionEvent ev)
    {
        if (!ev.Npc.IsAlive() || !ev.Npc.Has<NpcRoutineComponent>()) return;
        ref var r = ref ev.Npc.Get<NpcRoutineComponent>();

        if (ev.Action.Equals("TRY_GRAB_PLAYER", StringComparison.OrdinalIgnoreCase))
        {
            StartGrabChase(ev.Npc, ev.Player);
        }
        else if (ev.Action.Equals("START_DEADLOCK_ESCAPE", StringComparison.OrdinalIgnoreCase))
        {
            r.EventOverrideTag = string.IsNullOrWhiteSpace(ev.Argument) ? "AirstripPad" : ev.Argument;
            r.EventOverrideTimer = 600f;
        }
        else if (ev.Action.Equals("TRIGGER_RIOT", StringComparison.OrdinalIgnoreCase))
        {
            r.EventOverrideTag = string.IsNullOrWhiteSpace(ev.Argument) ? "RiotGather" : ev.Argument;
            r.EventOverrideTimer = 180f;
        }
    }

    [Event]
    public void OnDamageDealt(ref DamageDealtEvent ev)
    {
        if (!ev.Target.IsAlive() || !ev.Target.Has<NpcRoutineComponent>()) return;
        ref var r = ref ev.Target.Get<NpcRoutineComponent>();
        if (r.Essential) r.TimesShot++;
    }

    [Event]
    public void OnBodyDied(Entity uid, ref BodyDiedEvent ev)
    {
        if (!uid.IsAlive() || !uid.Has<NpcRoutineComponent>()) return;
        ref var r = ref uid.Get<NpcRoutineComponent>();
        ReleaseSmartObject(uid, ref r);
        if (r.Essential)
        {
            r.Mode = NpcRoutineMode.DownedEssential;
            r.DownedElapsed = 0f;
            r.TimesShot = Math.Max(1, r.TimesShot);
        }
    }

    public void StartGrabChase(Entity npc, Entity target)
    {
        if (!npc.IsAlive() || !npc.Has<NpcRoutineComponent>() || !target.IsAlive()) return;
        ref var r = ref npc.Get<NpcRoutineComponent>();
        ReleaseSmartObject(npc, ref r);
        r.Mode = NpcRoutineMode.Grabbing;
        r.GrabTarget = target;
        r.GrabElapsed = 0f;
        if (r.GrabReachMeters <= 0f) r.GrabReachMeters = 1.45f;
        if (r.GrabLeashRadius <= 0f) r.GrabLeashRadius = 14f;
        if (r.GrabTimeoutSeconds <= 0f) r.GrabTimeoutSeconds = 12f;
    }

    private void TickNpc(Entity npc, Entity player, Vector3D<double> playerPos, float dt)
    {
        ref var r = ref npc.Get<NpcRoutineComponent>();
        ref var move = ref npc.Get<CombatMovementComponent>();
        ref var t = ref npc.Get<TransformComponent>();

        if (!r.HomeInitialized)
        {
            r.HomePosition = t.Position;
            r.HomeInitialized = true;
            if (r.TetherRadius <= 0f) r.TetherRadius = 28f;
        }

        // Priority 1: Essential NPC downed -> off-screen recovery
        bool dead = npc.Has<DeadComponent>() || (npc.Has<HitReactionComponent>() && (npc.Get<HitReactionComponent>().Dead || npc.Get<HitReactionComponent>().Dying));
        if (dead || r.Mode == NpcRoutineMode.DownedEssential)
        {
            ReleaseSmartObject(npc, ref r);
            if (!r.Essential) return;

            r.Mode = NpcRoutineMode.DownedEssential;
            r.DownedElapsed += dt;
            double distToPlayer = player != Entity.Null ? (t.Position - playerPos).Length : double.MaxValue;
            float delay = r.RecoveryDelaySeconds > 0f ? r.RecoveryDelaySeconds : 20f;
            float minDist = r.MinRecoveryPlayerDistance > 0f ? r.MinRecoveryPlayerDistance : 14f;
            if (r.DownedElapsed >= delay && distToPlayer >= minDist)
            {
                RecoverEssentialNpc(npc, ref r, ref t);
            }
            return;
        }

        // Priority 2: Combat — yield completely to AiSystem when a combat target is active
        if (npc.Has<AiComponent>() && npc.Get<AiComponent>().Target != Entity.Null)
        {
            ReleaseSmartObject(npc, ref r);
            r.Mode = NpcRoutineMode.Combat;
            return;
        }

        Vector3 up = Vector3.Transform(Vector3.UnitY, t.Rotation);

        // Priority 3: Physical grab chase
        if (r.Mode == NpcRoutineMode.Grabbing)
        {
            TickGrabChase(npc, ref r, ref move, t, up, dt);
            return;
        }

        // Priority 4: Conversation lock
        if (npc.Has<DialogueNpcComponent>() && npc.Get<DialogueNpcComponent>().InConversation)
        {
            r.Mode = NpcRoutineMode.Talking;
            move.Intent.Move = Vector2.Zero;
            move.Intent.Run = false;
            if (player != Entity.Null)
                FaceDirection(ref move, up, (playerPos - t.Position).ToFloat(), dt, 360f);
            return;
        }

        // Priority 5: Event override or scheduled Smart Object activity
        if (r.EventOverrideTimer > 0f)
        {
            r.EventOverrideTimer -= dt;
            if (r.EventOverrideTimer <= 0f) r.EventOverrideTag = string.Empty;
        }

        string desiredTag = string.Empty;
        string desiredZone = r.HomeZone ?? string.Empty;
        float speed = 0.72f;

        if (!string.IsNullOrWhiteSpace(r.EventOverrideTag))
        {
            r.Mode = NpcRoutineMode.EventOverride;
            desiredTag = r.EventOverrideTag;
            desiredZone = string.Empty;
            speed = 1.1f;
        }
        else
        {
            r.Mode = NpcRoutineMode.Scheduled;
            if (!string.IsNullOrWhiteSpace(r.ScheduleId) &&
                Proto.TryIndex<NpcSchedulePrototype>(r.ScheduleId) is { } schedule &&
                schedule.BlockAt(Clock.HourOfDay) is { } block)
            {
                desiredTag = block.SmartObjectTag;
                if (!string.IsNullOrWhiteSpace(block.Zone)) desiredZone = block.Zone;
                speed = block.MoveSpeed > 0f ? block.MoveSpeed : 0.72f;
            }
        }

        if (string.IsNullOrWhiteSpace(desiredTag))
        {
            if ((t.Position - r.HomePosition).Length > r.TetherRadius)
                SteerToward(ref move, t.Position, r.HomePosition, up, 0.7f, dt);
            else
                move.Intent.Move = Vector2.Zero;
            return;
        }

        Entity targetSo = AcquireOrKeepSmartObject(npc, ref r, t.Position, desiredTag, desiredZone);
        if (targetSo == Entity.Null || !targetSo.IsAlive())
        {
            move.Intent.Move = Vector2.Zero;
            return;
        }

        ref var so = ref targetSo.Get<SmartObjectComponent>();
        so.LeaseSecondsLeft = 3.0f;
        var soPos = targetSo.Get<TransformComponent>().Position;
        float radius = so.InteractionRadius > 0.1f ? so.InteractionRadius : 1.1f;

        Vector3 toSo = (soPos - t.Position).ToFloat();
        toSo -= up * Vector3.Dot(toSo, up);
        if (toSo.Length() > radius)
        {
            SteerToward(ref move, t.Position, soPos, up, speed, dt);
        }
        else
        {
            move.Intent.Move = Vector2.Zero;
            move.Intent.Run = false;
            if (so.UseFacing)
            {
                float diff = LaneMath.WrapAngle(so.FacingYaw - move.Yaw);
                float maxTurn = 180f * MathF.PI / 180f * dt;
                move.Yaw = LaneMath.WrapAngle(move.Yaw + Math.Clamp(diff, -maxTurn, maxTurn));
            }
        }
    }

    private void TickGrabChase(Entity npc, ref NpcRoutineComponent r, ref CombatMovementComponent move, in TransformComponent t, Vector3 up, float dt)
    {
        if (!r.GrabTarget.IsAlive())
        {
            r.Mode = NpcRoutineMode.Scheduled;
            r.GrabTarget = Entity.Null;
            return;
        }

        r.GrabElapsed += dt;
        var targetPos = r.GrabTarget.Get<TransformComponent>().Position;
        double distToTarget = (targetPos - t.Position).Length;
        double distFromHome = (t.Position - r.HomePosition).Length;
        string npcId = npc.Has<DialogueNpcComponent>() ? npc.Get<DialogueNpcComponent>().NpcId : string.Empty;

        if (distToTarget <= r.GrabReachMeters)
        {
            move.Intent.Move = Vector2.Zero;
            move.Intent.Run = false;
            r.Mode = NpcRoutineMode.Scheduled;
            Entity grabbed = r.GrabTarget;
            r.GrabTarget = Entity.Null;

            var ev = new NpcGrabbedPlayerEvent { Npc = npc, Player = grabbed, NpcId = npcId };
            EventBus.Send(ref ev);
            return;
        }

        if (r.GrabElapsed >= r.GrabTimeoutSeconds || distToTarget > r.GrabLeashRadius || distFromHome > r.TetherRadius + r.GrabLeashRadius)
        {
            move.Intent.Move = Vector2.Zero;
            move.Intent.Run = false;
            r.Mode = NpcRoutineMode.Scheduled;
            Entity escaped = r.GrabTarget;
            r.GrabTarget = Entity.Null;

            if (npc.Has<DialogueNpcComponent>())
            {
                ref var dlg = ref npc.Get<DialogueNpcComponent>();
                dlg.CurrentState = "DODGED_GRAB_PISSED";
                dlg.Disposition = Math.Max(0, dlg.Disposition - 25);
            }

            var ev = new NpcGrabDodgedEvent { Npc = npc, Player = escaped, NpcId = npcId };
            EventBus.Send(ref ev);
            return;
        }

        SteerToward(ref move, t.Position, targetPos, up, 1.25f, dt);
    }

    private void RecoverEssentialNpc(Entity npc, ref NpcRoutineComponent r, ref TransformComponent t)
    {
        if (npc.Has<DeadComponent>())
            npc.Remove<DeadComponent>();
        if (npc.Has<HitReactionComponent>())
        {
            ref var hr = ref npc.Get<HitReactionComponent>();
            hr.Dead = false;
            hr.Dying = false;
            hr.KnockedDown = false;
            hr.Stumbling = false;
        }

        t.Position = r.HomePosition;
        r.Mode = NpcRoutineMode.Scheduled;
        r.DownedElapsed = 0f;

        var rev = new BodyRevivedEvent();
        EventBus.Raise(npc, ref rev, broadcast: true);

        string npcId = string.Empty;
        if (npc.Has<DialogueNpcComponent>())
        {
            ref var dlg = ref npc.Get<DialogueNpcComponent>();
            npcId = dlg.NpcId;
            dlg.CurrentState = "SHOT_RETURN";
            dlg.Disposition = Math.Max(0, dlg.Disposition - 40);
        }

        var ev = new EssentialNpcRecoveredEvent { Npc = npc, NpcId = npcId, TimesShot = r.TimesShot };
        EventBus.Send(ref ev);
    }

    private Entity AcquireOrKeepSmartObject(Entity npc, ref NpcRoutineComponent r, Vector3D<double> pos, string tag, string zone)
    {
        if (r.ActiveSmartObject.IsAlive() && r.ActiveSmartObject.Has<SmartObjectComponent>())
        {
            ref readonly var cur = ref r.ActiveSmartObject.Get<SmartObjectComponent>();
            bool tagOk = string.Equals(cur.Tag, tag, StringComparison.OrdinalIgnoreCase);
            bool zoneOk = string.IsNullOrEmpty(zone) || string.Equals(cur.Zone, zone, StringComparison.OrdinalIgnoreCase);
            if (tagOk && zoneOk && (cur.OccupiedBy == npc || cur.OccupiedBy == Entity.Null))
            {
                r.ActiveSmartObject.Get<SmartObjectComponent>().OccupiedBy = npc;
                return r.ActiveSmartObject;
            }
        }

        ReleaseSmartObject(npc, ref r);

        Entity best = Entity.Null;
        double bestD2 = double.MaxValue;
        for (int i = 0; i < _smartObjectCache.Count; i++)
        {
            Entity cand = _smartObjectCache[i];
            if (!cand.IsAlive()) continue;
            ref readonly var so = ref cand.Get<SmartObjectComponent>();
            if (so.OccupiedBy != Entity.Null && so.OccupiedBy != npc) continue;
            if (!string.Equals(so.Tag, tag, StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.IsNullOrEmpty(zone) && !string.IsNullOrEmpty(so.Zone) &&
                !string.Equals(so.Zone, zone, StringComparison.OrdinalIgnoreCase)) continue;

            double d2 = (cand.Get<TransformComponent>().Position - pos).LengthSquared;
            if (d2 < bestD2) { bestD2 = d2; best = cand; }
        }

        if (best != Entity.Null)
        {
            ref var chosen = ref best.Get<SmartObjectComponent>();
            chosen.OccupiedBy = npc;
            chosen.LeaseSecondsLeft = 3.0f;
            r.ActiveSmartObject = best;
        }
        return best;
    }

    private static void ReleaseSmartObject(Entity npc, ref NpcRoutineComponent r)
    {
        if (r.ActiveSmartObject.IsAlive() && r.ActiveSmartObject.Has<SmartObjectComponent>())
        {
            ref var so = ref r.ActiveSmartObject.Get<SmartObjectComponent>();
            if (so.OccupiedBy == npc)
            {
                so.OccupiedBy = Entity.Null;
                so.LeaseSecondsLeft = 0f;
            }
        }
        r.ActiveSmartObject = Entity.Null;
    }

    private static void SteerToward(ref CombatMovementComponent move, Vector3D<double> from, Vector3D<double> to, Vector3 up, float speedScale, float dt)
    {
        Vector3 delta = (to - from).ToFloat();
        delta -= up * Vector3.Dot(delta, up);
        float dist = delta.Length();
        if (dist < 1e-3f)
        {
            move.Intent.Move = Vector2.Zero;
            move.Intent.Run = false;
            return;
        }
        Vector3 dir = delta / dist;
        FaceDirection(ref move, up, dir, dt, 240f);
        Vector3 fwd = CombatMovementSystem.Forward(up, move.Yaw);
        Vector3 right = Vector3.Normalize(Vector3.Cross(fwd, up));
        float mag = Math.Clamp(speedScale, 0.25f, 1f);
        move.Intent.Move = new Vector2(Vector3.Dot(dir, right), Vector3.Dot(dir, fwd)) * mag;
        move.Intent.Run = speedScale > 1.0f;
    }

    private static void FaceDirection(ref CombatMovementComponent move, Vector3 up, Vector3 dir, float dt, float degPerSec)
    {
        dir -= up * Vector3.Dot(dir, up);
        if (dir.LengthSquared() < 1e-6f) return;
        dir = Vector3.Normalize(dir);
        float want = CombatMovementSystem.YawOf(up, dir);
        float diff = LaneMath.WrapAngle(want - move.Yaw);
        float maxTurn = degPerSec * MathF.PI / 180f * dt;
        move.Yaw = LaneMath.WrapAngle(move.Yaw + Math.Clamp(diff, -maxTurn, maxTurn));
    }

    private Entity FindPlayer()
    {
        Entity found = Entity.Null;
        Core.World.Query(in _players, (Entity e, ref CombatMovementComponent m) =>
        {
            if (m.PlayerControlled && found == Entity.Null) found = e;
        });
        return found;
    }
}
