using System.Numerics;
using Silk.NET.Maths;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Events.Body;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Weapons;

namespace Asswipe.Shared.Systems.Weapons;

/// <summary>
/// Runs every <see cref="FirearmComponent"/>: starts the requested handling step, advances the one in progress, pulls the
/// trigger, applies recoil to the shooter's <see cref="AimComponent"/> and raises <see cref="FirearmTriggerEvent"/>.
///
/// <para>Shared: the server runs it for every character (authoritative); a client runs it only for characters it owns
/// (single player, or its predicted character), like CombatMovementSystem. Replicated characters of other players just
/// receive the server's state.</para>
///
/// <para>Hits: clients work them out (FirearmEffectsSystem, DamageSystem.Fire: bone colliders, armor, hit reactions, organs,
/// bleeding and pain). The server has no organs; it passes each shot on to the other clients, and is told by a player's own
/// client when their body dies.</para>
///
/// Main / -66: after input (-75), the aim camera (-77) and the network input capture (-72), so the step and trigger
/// edges are sent before this consumes them; before CombatActionSystem (-65).
/// </summary>
public sealed partial class FirearmSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -66;

    /// <summary>What the server's aim traces stop on (characters have no physics bodies on the server).</summary>
    public float CapsuleRadius = 0.32f;
    public float CapsuleBottom = 0.15f;
    public float CapsuleTop = 1.8f;

    private static readonly QueryDescription Firearms = new QueryDescription().WithAll<FirearmComponent>();
    private static readonly QueryDescription Targets = new QueryDescription().WithAll<BodyComponent, TransformComponent, CombatMovementComponent>();
    private readonly List<Entity> _scratch = new();
    private readonly List<MechanismEvent> _happened = new();

    public override void RegisterSystem()
    {
        // The server has no bone colliders: aim traces use capsules. (The client's traces use them;
        // see FirearmEffectsSystem.)
        if (Core.IsServer)
            Core.CharacterQuery = (Vector3D<double> o, Vector3 d, float max, Entity ignore, out float dist) => NearestCapsule(o, d, max, ignore, out dist);
    }

    public override void Update(float deltaTime)
    {
        PrepareMagazines();
        float dt = MathF.Min(deltaTime, 0.1f);
        _scratch.Clear();
        Core.World.Query(in Firearms, (Entity e) => _scratch.Add(e));

        foreach (var e in _scratch)
        {
            if (!e.IsAlive() || !e.Has<FirearmComponent>()) continue;
            if (!Core.IsServer && e.Has<NetworkIdComponent>() && !e.Has<PredictedLocallyComponent>()) continue;
            Step(e, dt);
            if (e.IsAlive() && e.Has<FirearmComponent>() && e.Get<FirearmComponent>().Feed is { } feed)
                Discharge(e, feed);
        }
    }

    private void Step(Entity e, float dt)
    {
        ref var f = ref e.Get<FirearmComponent>();
        if (!f.Initialized)
        {
            // Tuning authored in the Weapon Editor (capacity, chambering, cycle time, recoil, step lengths).
            if (DefinitionFor(e, Proto) is { } def) MechanismHandling.Initialize(ref f, def);
            else FirearmMechanics.Initialize(ref f);
        }

        Bind(e, ref f);
        var intent = f.Intent;
        if (!ActRules.CanAct(e)) intent.Step = FirearmStep.None;
        if (!e.Has<AimComponent>() || !e.Get<AimComponent>().Aiming || !CanPullTrigger(e)) intent.Pull = intent.Trigger = false;
        f.Intent.Step = FirearmStep.None; // edges consumed
        f.Intent.Pull = false;

        // Do not consume a round before the newly equipped gun has a valid barrel pose.
        if (intent.Drawn && (intent.Pull || intent.Trigger) && !TryMuzzle(e, out _))
            intent.Pull = intent.Trigger = false;

        if (f.Mechanism != null)
        {
            if (DefinitionFor(e, Proto)?.Mechanism is { } mechanism) Work(e, ref f, mechanism, intent, dt);
            return;
        }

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
        if (result != TriggerResult.Blocked) Shoot(e, result);
    }

    /// <summary>A gun with working parts: the hands move them, and whatever comes of it is told on.</summary>
    private void Work(Entity e, ref FirearmComponent f, WeaponMechanism mechanism, in FirearmIntent intent, float dt)
    {
        if (f.Drawn && !intent.Drawn) MechanismHandling.Cancel(ref f, mechanism);
        f.Drawn = intent.Drawn;

        bool started = intent.Step != FirearmStep.None && MechanismHandling.TryStart(ref f, mechanism, intent.Step);
        _happened.Clear();
        var completed = MechanismHandling.Advance(ref f, mechanism, intent.Trigger, intent.Pull, dt, _happened, e.Has<HeldPartComponent>() ? e.Get<HeldPartComponent>() : null);

        // The listeners may add components, so the reference isn't used any more.
        if (started)
        {
            var ev = new FirearmStepEvent(e, intent.Step, false);
            EventBus.Send(ref ev);
        }
        if (completed != FirearmStep.None)
        {
            var ev = new FirearmStepEvent(e, completed, true);
            EventBus.Send(ref ev);
        }
        foreach (var happened in _happened.ToArray())
        {
            if (happened == MechanismEvent.Fired) Shoot(e, TriggerResult.Fired);
            else if (happened == MechanismEvent.Click) Shoot(e, TriggerResult.Click);
            else
            {
                float speed = f.Mechanism?.LastImpactSpeed ?? 1.5f;
                float mass = f.Mechanism?.LastImpactMass ?? 0.25f;
                var mechEv = new MechanismSoundEvent(e, happened, speed, mass);
                EventBus.Send(ref mechEv);
            }
        }
    }

    private void Shoot(Entity e, TriggerResult result)
    {
        ref var f = ref e.Get<FirearmComponent>();
        Entity bullet = Entity.Null;
        string ammo = f.Ammo.Id ?? string.Empty;
        if (result == TriggerResult.Fired && f.Feed != null && f.Feed.Fired.TryDequeue(out var fired))
            (bullet, ammo) = fired;
        if (!TryMuzzle(e, out var muzzle))
        {
            if (bullet != Entity.Null) Core.World.Destroy(bullet);
            return;
        }
        int shot = f.ShotsFired;
        if (result == TriggerResult.Fired)
            ApplyRecoil(e, f, WeaponTug.Recoil(DefinitionFor(e, Proto), e.Has<HeldPartComponent>() ? e.Get<HeldPartComponent>() : null));

        var trig = new FirearmTriggerEvent(e, result, muzzle.Origin, muzzle.Direction, ammo, shot) { Projectile = bullet };
        EventBus.Send(ref trig);
        if (Core.IsServer && bullet != Entity.Null) Core.World.Destroy(bullet);
    }

    public void EmitShot(Entity e, in MuzzleRay muzzle, string ammo, int shot, TriggerResult result = TriggerResult.Fired)
    {
        var trig = new FirearmTriggerEvent(e, result, muzzle.Origin, muzzle.Direction, ammo, shot);
        EventBus.Send(ref trig);
    }

    /// <summary>
    /// The <see cref="WeaponDefinitionPrototype"/> of the firearm a character carries: the first loadout slot holding a
    /// firearm that has one (the current slot first), or null.
    /// </summary>
    public static WeaponDefinitionPrototype? DefinitionFor(Entity e, YAML.PrototypeManager proto)
    {
        if (!e.Has<NaturalWeaponsComponent>()) return null;
        var l = new WeaponView(e);
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < l.Count; i++)
            {
                if (pass == 0 && i != l.Current) continue;
                var id = l.IdAt(i);
                if (id == null || proto.TryIndex<CombatWeaponPrototype>(id)?.Kind != WeaponKind.Firearm) continue;
                if (proto.TryIndex<WeaponDefinitionPrototype>(id) is { } def) return def;
            }
        }
        return null;
    }

    private bool CanPullTrigger(Entity e)
    {
        // The server does not load the client body event handlers.
        if (Core.IsServer && (e.Has<DeadComponent>() ||
            e.Has<NerveComponent>() && e.Get<NerveComponent>() is { Unconscious: true } or { InPain: true } ||
            e.Has<HitReactionComponent>() && e.Get<HitReactionComponent>() is { Dead: true } or { Dying: true })) return false;
        return ActRules.CanAct(e, ActKind.PullTrigger);
    }

    public bool TryMuzzle(Entity e, out MuzzleRay muzzle)
    {
        muzzle = default;
        var item = new WeaponView(e).Held;
        if (item == Entity.Null) return false;
        if (Core.IsServer)
        {
            if (!e.Has<AimComponent>() || !e.Has<TransformComponent>()) return false;
            ref readonly var aim = ref e.Get<AimComponent>();
            if (!aim.HasGunTarget || aim.GunItem != item) return false;
            var shoulder = aim.Origin;
            var to = (aim.GunOrigin - shoulder).ToFloat();
            float length = to.Length();
            if (!float.IsFinite(length) || length > MaxMuzzleReach ||
                (Vector3.Dot(aim.GunDirection, Vector3.Transform(Vector3.UnitZ, e.Get<TransformComponent>().Rotation)) <= 0f && !(e.Has<NerveComponent>() && e.Get<NerveComponent>().InPain)) ||
                (length > 1e-4f && Core.WorldQuery.RaycastWorld(shoulder, to / length, length, out _))) return false;
            muzzle = new MuzzleRay(aim.GunOrigin, aim.GunDirection);
            return muzzle.Valid;
        }
        var query = new GetMuzzleEvent(e, item);
        EventBus.Send(ref query);
        muzzle = query.Ray;
        return muzzle.Valid;
    }

    /// <summary>Maximum shoulder-to-muzzle reach accepted from a remote player, in metres.</summary>
    public float MaxMuzzleReach = 2f;

    /// <summary>
    /// Recoil kicks only the physical weapon/hands in <c>FirearmViewSystem</c> and never mutates the player's camera
    /// (<see cref="AimComponent.Pitch"/> / <see cref="AimComponent.Yaw"/> stay steady).
    /// </summary>
    private static void ApplyRecoil(Entity e, in FirearmComponent f, float held)
    {
        // Intentionally weapon-only: camera/aim orientation is unaffected by firearm recoil.
    }

    // ------------------------------------------------------------------ aiming on the server

    /// <summary>Nearest living character capsule along a ray (closer than <paramref name="maxDistance"/>).</summary>
    public bool NearestCapsule(Vector3D<double> origin, Vector3 direction, float maxDistance, Entity ignore, out float distance)
    {
        bool found = false;
        float bestDist = maxDistance;
        Core.World.Query(in Targets, (Entity e, ref TransformComponent t) =>
        {
            if (e == ignore || e.Has<DeadComponent>()) return;
            Vector3 feet = (t.Position - origin).ToFloat();
            Vector3 up = Vector3.Transform(Vector3.UnitY, t.Rotation);
            if (RayCapsule(Vector3.Zero, direction, feet + up * CapsuleBottom, feet + up * CapsuleTop, CapsuleRadius, out float d) && d < bestDist)
            {
                bestDist = d;
                found = true;
            }
        });
        distance = bestDist;
        return found;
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
        // caps (inline without heap array allocation)
        for (int cap = 0; cap < 2; cap++)
        {
            Vector3 oc = o - (cap == 0 ? a : b);
            float hb = Vector3.Dot(oc, d), hc = Vector3.Dot(oc, oc) - r * r;
            float hh = hb * hb - hc;
            if (hh < 0f) continue;
            float tt = -hb - MathF.Sqrt(hh);
            if (tt >= 0f && tt < t) t = tt;
        }
        return t < float.MaxValue;
    }
}

