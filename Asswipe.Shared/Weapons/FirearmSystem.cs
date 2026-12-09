using Asswipe.Shared.Components.Body;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Movement;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Weapons;

/// <summary>Raised when a trigger press did something (a shot or a click). Origin/Direction are the aim ray.</summary>
public record struct FirearmTriggerEvent(Entity Shooter, TriggerResult Result, Vector3 Origin, Vector3 Direction, string Ammo, int ShotIndex);

/// <summary>Raised when a handling step starts and when it completes (visuals, sounds, tests).</summary>
public record struct FirearmStepEvent(Entity Owner, FirearmStep Step, bool Completed);

/// <summary>A character hit by a server-resolved shot.</summary>
public record struct FirearmHitEvent(Entity Shooter, Entity Target, Vector3 Point, bool Head, float Damage, bool Killed);

/// <summary>
/// Runs every <see cref="FirearmComponent"/>: starts the requested handling step, advances the one in progress, pulls the
/// trigger, applies recoil to the shooter's <see cref="AimComponent"/> and raises <see cref="FirearmTriggerEvent"/>.
///
/// <para>Shared: the server runs it for every character (authoritative); a client runs it only for characters it owns
/// (single player, or its predicted character), like CombatMovementSystem. Replicated characters of other players just
/// receive the server's state.</para>
///
/// <para>Hits: on the server a shot is resolved here against character capsules, occluded by map geometry
/// (<see cref="Core.WorldQuery"/>). The server has no organ entities, so it only decides the clear case: a head shot that
/// out-damages the brain (the body's Brain organ) kills, adding <see cref="DeadComponent"/>, which replicates. In single
/// player the client's FirearmEffectsSystem sends the shot through DamageSystem.Fire instead (bone colliders, armor, hit
/// reactions, organs, bleeding and pain).</para>
///
/// Main / -66: after input (-75), the aim camera (-77) and the network input capture (-72), so the step and trigger
/// edges are sent before this consumes them; before CombatActionSystem (-65).
/// </summary>
public sealed class FirearmSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -66;

    /// <summary>Server hit capsule (characters have no physics bodies on the server).</summary>
    public float CapsuleRadius = 0.32f;
    public float CapsuleBottom = 0.15f;
    public float CapsuleTop = 1.8f;
    /// <summary>Hits above this height (from the feet) count as head shots.</summary>
    public float HeadHeight = 1.5f;
    public float HeadMultiplier = 2.5f;

    private static readonly QueryDescription Firearms = new QueryDescription().WithAll<FirearmComponent>();
    private static readonly QueryDescription Targets = new QueryDescription().WithAll<BodyComponent, TransformComponent, CombatMovementComponent>();
    private readonly List<Entity> _scratch = new();

    public override void RegisterSystem()
    {
        // The server has no bone colliders: aim traces use the same capsules its shots do. (The client's DamageSystem
        // provides bone-collider traces instead; see FirearmEffectsSystem.)
        if (Core.IsServer)
            Core.CharacterQuery = (Vector3 o, Vector3 d, float max, Entity ignore, out float dist) => NearestCapsule(o, d, max, ignore, out dist, out _, out _);
    }

    public override void Update(float deltaTime)
    {
        float dt = MathF.Min(deltaTime, 0.1f);
        _scratch.Clear();
        Core.World.Query(in Firearms, (Entity e) => _scratch.Add(e));

        foreach (var e in _scratch)
        {
            if (!e.IsAlive() || !e.Has<FirearmComponent>()) continue;
            if (!Core.IsServer && e.Has<NetworkIdComponent>() && !e.Has<PredictedLocallyComponent>()) continue;
            Step(e, dt);
        }
    }

    private void Step(Entity e, float dt)
    {
        ref var f = ref e.Get<FirearmComponent>();
        if (!f.Initialized)
        {
            // Tuning authored in the Weapon Editor (capacity, chambering, cycle time, recoil, step lengths).
            if (DefinitionFor(e, Proto) is { } def) WeaponActions.ApplyTo(ref f, def);
            FirearmMechanics.Initialize(ref f);
        }

        var intent = f.Intent;
        f.Intent.Step = FirearmStep.None; // edges consumed
        f.Intent.Pull = false;

        if (f.Drawn != intent.Drawn)
        {
            f.Drawn = intent.Drawn;
            if (!f.Drawn && f.Busy) FirearmMechanics.Cancel(ref f);
        }

        var completed = FirearmMechanics.Advance(ref f, dt);
        if (completed != FirearmStep.None)
        {
            var ev = new FirearmStepEvent(e, completed, true);
            EventBus.Send(ref ev);
            f = ref e.Get<FirearmComponent>();
        }

        if (intent.Step != FirearmStep.None && FirearmMechanics.TryStart(ref f, intent.Step))
        {
            var ev = new FirearmStepEvent(e, intent.Step, false);
            EventBus.Send(ref ev);
            f = ref e.Get<FirearmComponent>();
        }

        if (!intent.Pull) return;
        var result = FirearmMechanics.PullTrigger(ref f);
        if (result == TriggerResult.Blocked) return;

        AimRay(e, out var origin, out var direction);
        string ammo = f.Ammo.Id ?? string.Empty;
        int shot = f.ShotsFired;
        float range = f.Range;
        if (result == TriggerResult.Fired)
            ApplyRecoil(e, f);

        var trig = new FirearmTriggerEvent(e, result, origin, direction, ammo, shot);
        EventBus.Send(ref trig);

        if (result == TriggerResult.Fired && Core.IsServer)
            ResolveServerShot(e, origin, direction, ammo, range);
    }

    /// <summary>
    /// The <see cref="WeaponDefinitionPrototype"/> of the firearm a character carries: the first loadout slot holding a
    /// firearm that has one (the current slot first), or null.
    /// </summary>
    public static WeaponDefinitionPrototype? DefinitionFor(Entity e, YAML.PrototypeManager proto)
    {
        if (!e.Has<LoadoutComponent>()) return null;
        var l = e.Get<LoadoutComponent>();
        if (l.Slots == null) return null;
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < l.Slots.Count; i++)
            {
                if (pass == 0 && i != l.Current) continue;
                var id = l.Slots[i].Id;
                if (id == null || proto.TryIndex<CombatWeaponPrototype>(id)?.Kind != WeaponKind.Firearm) continue;
                if (proto.TryIndex<WeaponDefinitionPrototype>(id) is { } def) return def;
            }
        }
        return null;
    }

    /// <summary>The shooter's aim ray (shoulder to the crosshair target), or straight ahead from the chest without a rig.</summary>
    public static void AimRay(Entity e, out Vector3 origin, out Vector3 direction)
    {
        if (e.Has<AimComponent>())
        {
            var aim = e.Get<AimComponent>();
            if (aim.Initialized && aim.Direction.LengthSquared() > 0.5f)
            {
                origin = aim.Origin;
                direction = Vector3.Normalize(aim.Direction);
                return;
            }
        }
        var t = e.Get<TransformComponent>();
        Vector3 up = Vector3.Transform(Vector3.UnitY, t.Rotation);
        Vector3 fwd = Vector3.Transform(Vector3.UnitZ, t.Rotation);
        origin = t.Position.ToFloat() + up * 1.4f + fwd * 0.3f;
        direction = fwd;
    }

    /// <summary>Muzzle climb plus a sideways kick that varies per shot (seeded by the shot count, so every machine agrees).</summary>
    private static void ApplyRecoil(Entity e, in FirearmComponent f)
    {
        if (!e.Has<AimComponent>()) return;
        ref var aim = ref e.Get<AimComponent>();
        uint h = (uint)f.ShotsFired * 2654435761u;
        float side = ((h >> 8) & 0xFFFF) / 65535f * 2f - 1f;
        float climb = 0.8f + 0.4f * (((h >> 3) & 0xFF) / 255f);
        float scale = aim.Aiming ? f.AdsRecoilScale : 1f;
        aim.Pitch += f.RecoilPitch * climb * scale;
        aim.Yaw += f.RecoilYaw * side * scale;
        if (e.Has<CharacterRigComponent>())
        {
            var rig = e.Get<CharacterRigComponent>();
            aim.Pitch = Math.Clamp(aim.Pitch, rig.MinPitch * MathF.PI / 180f, rig.MaxPitch * MathF.PI / 180f);
        }
    }

    // ------------------------------------------------------------------ server hits

    private readonly List<(Entity Target, float Distance, Vector3 Point, bool Head)> _hits = new();

    /// <summary>Nearest character capsule along the ray, unless map geometry is in the way; damage from the ammo.</summary>
    public bool ResolveServerShot(Entity shooter, Vector3 origin, Vector3 direction, string ammoId, float range)
    {
        float wall = range;
        if (Core.WorldQuery.RaycastWorld(origin, direction, range, out var hitWorld)) wall = hitWorld.Distance;
        if (!NearestCapsule(origin, direction, wall, shooter, out float bestDist, out Entity best, out bool bestHead)) return false;
        Vector3 bestPoint = origin + direction * bestDist;

        var ammo = Proto.TryIndex<AmmoPrototype>(ammoId);
        float damage = (ammo?.BaseDamage ?? 30f) * (bestHead ? HeadMultiplier : 1f);
        bool killed = bestHead && damage >= BrainHealth(best);
        if (killed && !best.Has<DeadComponent>()) AddComponent(best, new DeadComponent("shot in the head"));
        LogInfo($"Shot by #{shooter.Id} hit #{best.Id}{(bestHead ? " (head)" : string.Empty)} at {bestDist:0.0} m for {damage:0}{(killed ? ", killed" : string.Empty)}.");
        var ev = new FirearmHitEvent(shooter, best, bestPoint, bestHead, damage, killed);
        EventBus.Send(ref ev);
        return true;
    }

    /// <summary>Health of the body's brain (its Brain organ in the Body plan); a body without one cannot be shot dead here.</summary>
    private static float BrainHealth(Entity e)
    {
        foreach (var organ in e.Get<BodyComponent>().Organs ?? new List<OrganDefinition>())
            if (organ.Kind == OrganKind.Brain) return organ.MaxHealth;
        return float.PositiveInfinity;
    }

    /// <summary>Nearest living character capsule along a ray (closer than <paramref name="maxDistance"/>).</summary>
    public bool NearestCapsule(Vector3 origin, Vector3 direction, float maxDistance, Entity ignore, out float distance, out Entity target, out bool head)
    {
        Entity best = Entity.Null;
        float bestDist = maxDistance;
        bool bestHead = false;
        Core.World.Query(in Targets, (Entity e, ref TransformComponent t) =>
        {
            if (e == ignore || e.Has<DeadComponent>()) return;
            Vector3 feet = t.Position.ToFloat();
            Vector3 up = Vector3.Transform(Vector3.UnitY, t.Rotation);
            if (RayCapsule(origin, direction, feet + up * CapsuleBottom, feet + up * CapsuleTop, CapsuleRadius, out float d) && d < bestDist)
            {
                bestDist = d;
                best = e;
                bestHead = Vector3.Dot(origin + direction * d - feet, up) > HeadHeight;
            }
        });
        distance = bestDist;
        target = best;
        head = bestHead;
        return best != Entity.Null;
    }

    /// <summary>Ray against a capsule (segment a-b, radius r); distance to the first surface hit.</summary>
    public static bool RayCapsule(Vector3 o, Vector3 d, Vector3 a, Vector3 b, float r, out float t)
    {
        t = float.MaxValue;
        Vector3 ba = b - a, oa = o - a;
        float baba = Vector3.Dot(ba, ba), bard = Vector3.Dot(ba, d), baoa = Vector3.Dot(ba, oa);
        float rdoa = Vector3.Dot(d, oa), oaoa = Vector3.Dot(oa, oa);
        float qa = baba - bard * bard, qb = baba * rdoa - baoa * bard, qc = baba * oaoa - baoa * baoa - r * r * baba;
        float h = qb * qb - qa * qc;
        if (h >= 0f && qa > 1e-8f)
        {
            float tt = (-qb - MathF.Sqrt(h)) / qa;
            float y = baoa + tt * bard;
            if (y > 0f && y < baba && tt >= 0f) { t = tt; return true; }
        }
        // caps
        foreach (var c in new[] { a, b })
        {
            Vector3 oc = o - c;
            float hb = Vector3.Dot(oc, d), hc = Vector3.Dot(oc, oc) - r * r;
            float hh = hb * hb - hc;
            if (hh < 0f) continue;
            float tt = -hb - MathF.Sqrt(hh);
            if (tt >= 0f && tt < t) t = tt;
        }
        return t < float.MaxValue;
    }
}
