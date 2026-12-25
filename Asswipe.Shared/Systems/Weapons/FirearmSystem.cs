using System.Numerics;
using Silk.NET.Maths;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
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
public sealed class FirearmSystem : EntitySystem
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
            if (DefinitionFor(e, Proto) is { } def) MechanismHandling.Initialize(ref f, def);
            else FirearmMechanics.Initialize(ref f);
        }

        // Unable to act: the finger stays off the trigger and no handling step starts.
        var intent = ActRules.CanAct(e) ? f.Intent : new FirearmIntent { Drawn = f.Intent.Drawn };
        f.Intent.Step = FirearmStep.None; // edges consumed
        f.Intent.Pull = false;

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
        }
    }

    private void Shoot(Entity e, TriggerResult result)
    {
        ref var f = ref e.Get<FirearmComponent>();
        AimRay(e, out var origin, out var direction);
        string ammo = f.Ammo.Id ?? string.Empty;
        int shot = f.ShotsFired;
        if (result == TriggerResult.Fired)
            ApplyRecoil(e, f, WeaponTug.Recoil(DefinitionFor(e, Proto), e.Has<HeldPartComponent>() ? e.Get<HeldPartComponent>() : null));

        var trig = new FirearmTriggerEvent(e, result, origin, direction, ammo, shot);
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

    /// <summary>The shooter's aim ray (shoulder to the crosshair target), or straight ahead from the chest without a rig.</summary>
    public static void AimRay(Entity e, out Vector3D<double> origin, out Vector3 direction)
    {
        if (e.Has<AimComponent>())
        {
            var aim = e.Get<AimComponent>();
            if (aim.Initialized && aim.Direction.LengthSquared() > 0.5f)
            {
                origin = aim.Origin;
                direction = Vector3.Normalize(aim.Direction);
                // It goes where the gun points, not where the player looks. Too near, the line from the shoulder would go off to the side.
                if (aim.HasGunTarget && (aim.GunTarget - aim.Origin).ToFloat() is var to && to.Length() > 0.5f && Vector3.Dot(to, aim.Direction) > 0f) direction = Vector3.Normalize(to);
                return;
            }
        }
        var t = e.Get<TransformComponent>();
        Vector3 up = Vector3.Transform(Vector3.UnitY, t.Rotation);
        Vector3 fwd = Vector3.Transform(Vector3.UnitZ, t.Rotation);
        origin = t.Position + (up * 1.4f + fwd * 0.3f).ToDouble();
        direction = fwd;
    }

    /// <summary>Muzzle climb plus a sideways kick that varies per shot (seeded by the shot count, so every machine agrees).</summary>
    private static void ApplyRecoil(Entity e, in FirearmComponent f, float held)
    {
        if (!e.Has<AimComponent>()) return;
        ref var aim = ref e.Get<AimComponent>();
        uint h = (uint)f.ShotsFired * 2654435761u;
        float side = ((h >> 8) & 0xFFFF) / 65535f * 2f - 1f;
        float climb = 0.8f + 0.4f * (((h >> 3) & 0xFF) / 255f);
        float scale = (aim.Aiming ? f.AdsRecoilScale : 1f) * held;
        aim.Pitch += f.RecoilPitch * climb * scale;
        aim.Yaw += f.RecoilYaw * side * scale;
        if (e.Has<CharacterRigComponent>())
        {
            var rig = e.Get<CharacterRigComponent>();
            aim.Pitch = Math.Clamp(aim.Pitch, rig.MinPitch * MathF.PI / 180f, rig.MaxPitch * MathF.PI / 180f);
        }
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

