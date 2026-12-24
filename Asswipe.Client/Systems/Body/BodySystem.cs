using Asswipe.Shared.Events.Body;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Physics;
using Silk.NET.Maths;
using Asswipe.Shared.Systems.Body;

namespace Asswipe.Client.Systems.Body;

/// <summary>
/// Organs for characters with a <see cref="BodyComponent"/>:
/// <list type="bullet">
/// <item>Spawns one entity per <see cref="OrganDefinition"/>, parented to its bone (so it follows animation and ragdoll),
/// with an <see cref="OrganComponent"/> ellipsoid hitbox in the bone's frame.</item>
/// <item>Routes damage: a penetrating hit (bullet, arrow, blade that got through) damages every organ its path crosses
/// within <see cref="PenetrationDepth"/>; a blunt hit or an impact bruises organs near the hit point, and any head blow
/// shakes the brain.</item>
/// <item>Death: characters have no hit points; the one rule is "the brain is at 0%". Whatever takes it there (a blow, oxygen
/// starvation in CirculationSystem, overpressure or a toxin in BodyFluidSystem) kills: <see cref="Kill"/> adds
/// <see cref="DeadComponent"/> and sends a lethal hit so the body goes limp. The organ remembers what last hurt it, which
/// is the death's cause.</item>
/// </list>
/// Query a character's organs with <see cref="Organs"/>, <see cref="TryGetOrgan"/> and <see cref="OrganWorldCenter"/>.
/// Runs at Main / -54 (after DamageSystem and HitReactionSystem).
/// </summary>
public sealed class BodySystem : EntitySystem
{
    [Dependency] private EntityHierarchySystem _hierarchy = default!;
    [Dependency] private FluidSystem _fluids = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -54;

    /// <summary>How deep a penetrating hit reaches into the body (m), by outcome.</summary>
    public float PenetrationDepth { get; set; } = 0.45f;
    public float PartialPenetrationDepth { get; set; } = 0.12f;
    /// <summary>
    /// How deep (m) a crushing blow's force carries into the body: organs within the blunt radius of the line from the hit
    /// point this far in take it, so a punch to the gut bruises what is under the muscle, not only what touches the skin.
    /// </summary>
    public float CrushDepth { get; set; } = 0.12f;
    /// <summary>Share of a head or neck blow (or impact) that reaches the brain as concussion damage.</summary>
    public float HeadBlowShare { get; set; } = 0.25f;

    /// <summary>Last organ hits (tests, console).</summary>
    public readonly List<OrganDamagedEvent> RecentOrganHits = new();

    private readonly record struct HitRay(Vector3D<double> Point, Vector3 Direction, ulong Frame);

    private readonly Dictionary<Entity, HitRay> _lastHit = new();
    private readonly List<Entity> _toSpawn = new();
    private readonly List<Entity> _bodies = new();
    private readonly List<(Entity Rig, string Cause)> _pendingDeaths = new();
    private readonly Dictionary<string, Entity> _bones = new(StringComparer.Ordinal);
    private readonly QueryDescription _bodyQuery = new QueryDescription().WithAll<BodyComponent, TransformComponent>();
    private ulong _frame;

    public override void Update(float deltaTime)
    {
        _frame++;
        _toSpawn.Clear();
        Core.World.Query(in _bodyQuery, (Entity rig, ref BodyComponent body) =>
        {
            if (!body.Spawned) _toSpawn.Add(rig);
        });
        foreach (var rig in _toSpawn) SpawnOrgans(rig);

        // The one death rule: a character is dead when its brain is at 0%, whatever took it there (a blow, oxygen
        // starvation, overpressure, a toxin). The organ remembers what last hurt it.
        _bodies.Clear();
        Core.World.Query(in _bodyQuery, (Entity rig, ref BodyComponent body) => { if (body.Spawned) _bodies.Add(rig); });
        foreach (var rig in _bodies)
            if (!rig.Has<DeadComponent>() && TryGetOrgan(rig, OrganKind.Brain, out var brain) && brain.Get<OrganComponent>().Destroyed)
                RequestDeath(rig, brain.Get<OrganComponent>().LastCause ?? "brain destroyed");

        foreach (var (rig, cause) in _pendingDeaths) Kill(rig, cause);
        _pendingDeaths.Clear();

        if (_lastHit.Count > 64)
            foreach (var dead in _lastHit.Keys.Where(k => !SkeletonHierarchy.IsAlive(k)).ToList()) _lastHit.Remove(dead);
    }

    // =========================================================================================================
    // Organs
    // =========================================================================================================

    private void SpawnOrgans(Entity rig)
    {
        if (!SkeletonHierarchy.IsAlive(rig)) return;
        var definitions = rig.Get<BodyComponent>().Organs;
        SkeletonHierarchy.BuildBoneNameMap(rig, _bones);
        if (_bones.Count == 0) return; // skeleton not spawned yet: try next frame

        var spawned = new List<Entity>();
        foreach (var def in definitions ?? new List<OrganDefinition>())
        {
            if (!_bones.TryGetValue(def.Bone, out var bone))
            {
                LogWarning($"Organ '{def.Id}' of #{rig.Id}: no bone '{def.Bone}'.");
                continue;
            }
            // Offsets are metres in the bone's rotation frame (bone scale ignored, like the colliders): undo the bone's
            // world scale in the organ's local position so its own transform lands on the same point.
            var boneWorld = SkeletonHierarchy.ComputeWorldMatrix(bone);
            var scale = new Vector3(
                (float)new Vector3D<double>(boneWorld.M11, boneWorld.M12, boneWorld.M13).Length,
                (float)new Vector3D<double>(boneWorld.M21, boneWorld.M22, boneWorld.M23).Length,
                (float)new Vector3D<double>(boneWorld.M31, boneWorld.M32, boneWorld.M33).Length);
            scale = Vector3.Max(scale, new Vector3(1e-4f));
            var organ = SpawnEntity();
            AddComponent(organ, new TransformComponent { Position = (def.Offset / scale).ToDouble(), Rotation = Quaternion.Identity, Scale = Vector3.One });
            AddComponent(organ, Grown(rig, def));
            if (def.Kind == OrganKind.Lung) AddComponent(organ, new LungComponent { Kind = def.Lung });
            _hierarchy.AttachChild(bone, organ);
            spawned.Add(organ);
        }

        ref var body = ref rig.Get<BodyComponent>();
        body.OrganEntities = spawned;
        body.Spawned = true;

        // Each fluid container that lives in an organ is attached to it: the organ tells it how whole it is.
        foreach (var container in _fluids.Containers(rig))
        {
            if (container.Definition.Organ == OrganKind.Other) continue;
            foreach (var organ in spawned)
                if (organ.Get<OrganComponent>().Kind == container.Definition.Organ) { container.Attached = organ; break; }
        }
    }

    private static OrganComponent Grown(Entity rig, OrganDefinition def) => new()
    {
        Id = string.IsNullOrEmpty(def.Id) ? def.Kind.ToString() : def.Id,
        Kind = def.Kind,
        Owner = rig,
        Bone = def.Bone,
        Offset = def.Offset,
        HalfExtents = Vector3.Max(def.HalfExtents, new Vector3(0.005f)),
        Health = def.MaxHealth,
        MaxHealth = def.MaxHealth,
        Strength = 1f,
        Item = string.Empty,
        PainScale = def.Pain,
        BleedScale = def.Bleed,
        OxygenDemand = def.OxygenDemand >= 0f ? def.OxygenDemand : OrganDefaults.Demand(def.Kind),
        ShockSensitivity = def.ShockSensitivity >= 0f ? def.ShockSensitivity : OrganDefaults.Shock(def.Kind),
        PressureSensitivity = def.PressureSensitivity >= 0f ? def.PressureSensitivity : OrganDefaults.Pressure(def.Kind),
    };

    /// <summary>The character's organ entities (empty until spawned).</summary>
    public IReadOnlyList<Entity> Organs(Entity rig)
    {
        if (!SkeletonHierarchy.IsAlive(rig) || !rig.Has<BodyComponent>()) return Array.Empty<Entity>();
        return (IReadOnlyList<Entity>?)rig.Get<BodyComponent>().OrganEntities ?? Array.Empty<Entity>();
    }

    /// <summary>First organ of <paramref name="kind"/> (alive entity), if the character has one.</summary>
    public bool TryGetOrgan(Entity rig, OrganKind kind, out Entity organ)
    {
        foreach (var o in Organs(rig))
            if (SkeletonHierarchy.IsAlive(o) && o.Get<OrganComponent>().Kind == kind) { organ = o; return true; }
        organ = Entity.Null;
        return false;
    }

    /// <summary>Average function (0..1) of the character's organs of <paramref name="kind"/>; 1 when it has none.</summary>
    public float Function(Entity rig, OrganKind kind)
    {
        float sum = 0f; int n = 0;
        foreach (var o in Organs(rig))
        {
            if (!SkeletonHierarchy.IsAlive(o)) continue;
            ref var c = ref o.Get<OrganComponent>();
            if (c.Kind != kind) continue;
            sum += c.Function; n++;
        }
        return n == 0 ? 1f : sum / n;
    }

    /// <summary>
    /// How well the character's organs of <paramref name="kind"/> work (0..1, average): integrity less pain shock
    /// (<see cref="OrganComponent.Efficiency"/>); 1 when it has none.
    /// </summary>
    public float Efficiency(Entity rig, OrganKind kind)
    {
        float shock = rig.Has<NerveComponent>() ? rig.Get<NerveComponent>().Shock : 0f;
        float sum = 0f; int n = 0;
        foreach (var o in Organs(rig))
        {
            if (!SkeletonHierarchy.IsAlive(o)) continue;
            var c = o.Get<OrganComponent>();
            if (c.Kind != kind) continue;
            sum += c.Efficiency(shock); n++;
        }
        return n == 0 ? 1f : sum / n;
    }

    /// <summary>World centre and rotation of an organ (follows its bone through animation and ragdoll; bone scale ignored).</summary>
    public Vector3D<double> OrganWorldCenter(Entity organ, out Quaternion rotation)
    {
        if (!SkeletonHierarchy.TryGetParent(organ, out var bone))
        {
            var own = SkeletonHierarchy.ComputeWorldMatrix(organ);
            rotation = BoneColliderMath.ExtractRotation(own);
            return own.GetTranslation();
        }
        var world = SkeletonHierarchy.ComputeWorldMatrix(bone);
        rotation = BoneColliderMath.ExtractRotation(world);
        var c = organ.Get<OrganComponent>();
        return world.GetTranslation() + Vector3.Transform(c.Offset, rotation).ToDouble();
    }

    /// <summary>Heals every organ and brings the character back to life (respawn, editor reset).</summary>
    public void Restore(Entity rig)
    {
        _pendingDeaths.RemoveAll(p => p.Rig == rig);
        if (IsDead(rig))
        {
            RemoveComponent<DeadComponent>(rig);
            var revived = new BodyRevivedEvent();
            EventBus.Raise(rig, ref revived);
        }
        foreach (var o in Organs(rig))
        {
            if (!SkeletonHierarchy.IsAlive(o)) continue;
            ref var c = ref o.Get<OrganComponent>();
            // Its own organs again, whatever was put in.
            string id = c.Id;
            if ((c.Out || c.Loose || c.Item.Length > 0 || c.Machine) && rig.Get<BodyComponent>().Organs?.Find(d => (string.IsNullOrEmpty(d.Id) ? d.Kind.ToString() : d.Id) == id) is { } grown)
            {
                c = Grown(rig, grown);
                if (o.Has<LungComponent>()) o.Get<LungComponent>().Kind = grown.Lung;
            }
            c.Health = c.MaxHealth;
        }
    }

    // =========================================================================================================
    // Damage routing
    // =========================================================================================================

    [Event]
    public void OnCanAct(Entity<DeadComponent> ent, ref CanActEvent ev)
    {
        if (ev.Cancelled) return;
        ev.Cancelled = true;
    }

    [Event]
    public void OnCharacterHit(ref CharacterHitEvent ev)
    {
        if (ev.Damage > 0f) _lastHit[ev.Target] = new HitRay(ev.Point, ev.Direction, _frame);
    }

    [Event]
    public void OnDamageDealt(ref DamageDealtEvent ev)
    {
        Entity rig = ev.Target;
        if (ev.Result.BodyDamage <= 0f || !SkeletonHierarchy.IsAlive(rig) || !rig.Has<BodyComponent>()) return;

        Vector3D<double> point;
        Vector3 dir;
        if (_lastHit.TryGetValue(rig, out var ray) && ray.Frame + 1 >= _frame)
        {
            point = ray.Point;
            dir = ray.Direction;
            _lastHit.Remove(rig);
        }
        else if (!BonePoint(rig, ev.Bone, out point, out dir)) return;

        bool penetrating = ev.Result.Layers != null ? ev.Result.Wound != WoundKind.Crushing : ev.Type is DamageType.Ballistic or DamageType.Arrow or DamageType.Blade or DamageType.Throwable &&
                           ev.Result.Outcome is PenetrationOutcome.Full or PenetrationOutcome.Partial or PenetrationOutcome.Unarmored;
        float depth = ev.Result.Outcome == PenetrationOutcome.Partial ? PartialPenetrationDepth : PenetrationDepth;
        RouteDamage(rig, point, dir, ev.Result.BodyDamage, penetrating ? depth : 0f, ev.Zone,
            !penetrating && ev.Result.Wound == WoundKind.Crushing ? CrushDepth : 0f, ev.Result.Layers);
    }

    [Event]
    public void OnRagdollImpact(ref RagdollImpactEvent ev) => _lastHit[ev.Target] = new HitRay(ev.Point, ev.Direction, _frame);

    /// <summary>
    /// Damages the organs a hit reaches. <paramref name="depth"/> &gt; 0: a penetrating path from <paramref name="point"/>
    /// along <paramref name="direction"/>; 0: blunt, organs near the point. Head and neck blows also concuss the brain.
    /// With <paramref name="layers"/> each organ only gets what came past the layers in front of it.
    /// Returns the total organ damage dealt.
    /// </summary>
    public float RouteDamage(Entity rig, Vector3D<double> point, Vector3 direction, float damage, float depth, HitZone zone, float bluntDepth = 0f, LayerResult? layers = null)
    {
        if (!rig.Has<BodyComponent>() || damage <= 0f) return 0f;
        var body = rig.Get<BodyComponent>();
        Vector3 dir = direction.LengthSquared() > 1e-8f ? Vector3.Normalize(direction) : -Vector3.UnitY;
        float total = 0f;

        foreach (var organ in Organs(rig))
        {
            if (!SkeletonHierarchy.IsAlive(organ)) continue;
            var c = organ.Get<OrganComponent>();
            float reaches = layers?.Reaching(c.Id) ?? damage;
            if (reaches <= 0f) continue;
            var center = OrganWorldCenter(organ, out var rot);
            Quaternion inv = Quaternion.Inverse(rot);
            Vector3 local = Vector3.Transform((point - center).ToFloat(), inv) / c.HalfExtents;
            float share;
            if (depth > 0f)
            {
                // Segment against the unit sphere in the ellipsoid's scaled frame.
                Vector3 d = Vector3.Transform(dir * depth, inv) / c.HalfExtents;
                share = SegmentHitsUnitSphere(local, d) ? body.PenetratingShare : 0f;
                // Grazing the organ from close by still bruises it.
                if (share == 0f && DistanceToEllipsoid(local, c.HalfExtents) < body.BluntRadius * 0.5f) share = body.BluntShare * 0.5f;
            }
            else
            {
                // A crushing blow's force carries in along the blow: the nearest the organ comes to that line.
                float dist = DistanceToEllipsoid(local, c.HalfExtents);
                if (bluntDepth > 0f)
                {
                    Vector3 step = Vector3.Transform(dir * bluntDepth, inv) / c.HalfExtents;
                    for (int k = 1; k <= 4; k++) dist = MathF.Min(dist, DistanceToEllipsoid(local + step * (k / 4f), c.HalfExtents));
                }
                share = dist < body.BluntRadius ? (layers == null ? body.BluntShare : 1f) * (1f - dist / body.BluntRadius) : 0f;
            }
            if (c.Kind == OrganKind.Brain && zone is HitZone.Head or HitZone.Neck) share = MathF.Max(share, HeadBlowShare);
            if (share <= 0f) continue;
            total += DamageOrgan(rig, organ, reaches * share);
        }
        return total;
    }

    /// <summary>Applies damage to one organ and raises <see cref="OrganDamagedEvent"/>. A destroyed brain kills.</summary>
    public float DamageOrgan(Entity rig, Entity organ, float damage)
    {
        if (damage <= 0f || !SkeletonHierarchy.IsAlive(organ)) return 0f;
        ref var c = ref organ.Get<OrganComponent>();
        if (c.Health <= 0f) return 0f;
        // Constitution toughens the organs.
        damage /= AttributesComponent.ConstitutionOf(rig);
        float dealt = MathF.Min(c.Health, damage);
        c.Health -= dealt;
        bool destroyed = c.Health <= 0f;
        var ev = new OrganDamagedEvent(rig, organ, c.Kind, dealt, c.Health, destroyed);
        RecentOrganHits.Add(ev);
        if (RecentOrganHits.Count > 32) RecentOrganHits.RemoveAt(0);
        c.LastCause = "trauma";
        if (destroyed && c.Kind == OrganKind.Brain) _pendingDeaths.Add((rig, "brain destroyed"));
        EventBus.Send(ref ev);
        return dealt;
    }

    /// <summary>
    /// Takes health from an organ without a blow (oxygen starvation, overpressure, a toxin): no hit, no constitution, just
    /// <paramref name="damage"/> points, remembered as <paramref name="cause"/>. A brain at 0 kills at the next update.
    /// </summary>
    public static float Wear(Entity organ, float damage, string cause) => Asswipe.Shared.Systems.Body.OrganWork.Wear(organ, damage, cause);

    /// <summary>
    /// Kills the character: adds <see cref="DeadComponent"/> and sends a lethal hit so the body goes limp. Structural, so
    /// callers inside event handlers or queries use <see cref="RequestDeath"/>.
    /// </summary>
    public void Kill(Entity rig, string cause)
    {
        if (!SkeletonHierarchy.IsAlive(rig) || rig.Has<DeadComponent>()) return;
        AddComponent(rig, new DeadComponent(cause));
        LastDeathCause = cause;
        BonePoint(rig, "chest", out var point, out var dir);
        var hit = new CharacterHitEvent(rig, "chest", point, dir, 0f, 0f, HitFlags.Lethal);
        EventBus.Send(ref hit);
        var died = new BodyDiedEvent(cause);
        EventBus.Raise(rig, ref died);
    }

    /// <summary>True once the character is dead (<see cref="DeadComponent"/>).</summary>
    public static bool IsDead(Entity rig) => SkeletonHierarchy.IsAlive(rig) && rig.Has<DeadComponent>();

    /// <summary>Dead, or a death is queued for this system's next update (a destroyed brain, a failed circulation).</summary>
    public bool IsDeadOrDying(Entity rig)
    {
        if (IsDead(rig)) return true;
        if (TryGetOrgan(rig, OrganKind.Brain, out var brain) && brain.Get<OrganComponent>().Destroyed) return true;
        foreach (var p in _pendingDeaths) if (p.Rig == rig) return true;
        return false;
    }

    /// <summary>Kills at the start of this system's next update (safe from inside event handlers and queries).</summary>
    public void RequestDeath(Entity rig, string cause)
    {
        if (IsDead(rig)) return;
        foreach (var p in _pendingDeaths) if (p.Rig == rig) return;
        _pendingDeaths.Add((rig, cause));
    }

    /// <summary>Why the last character this system killed died (tests, console).</summary>
    public string LastDeathCause { get; private set; } = string.Empty;

    private bool BonePoint(Entity rig, string bone, out Vector3D<double> point, out Vector3 dir)
    {
        SkeletonHierarchy.BuildBoneNameMap(rig, _bones);
        dir = -Vector3.UnitZ;
        if (_bones.TryGetValue(bone, out var b) || _bones.TryGetValue("chest", out b))
        {
            point = SkeletonHierarchy.ComputeWorldMatrix(b).GetTranslation();
            return true;
        }
        point = rig.Has<TransformComponent>() ? rig.Get<TransformComponent>().Position : default;
        return false;
    }

    private static bool SegmentHitsUnitSphere(Vector3 start, Vector3 delta)
    {
        if (start.LengthSquared() <= 1f) return true;
        float len2 = delta.LengthSquared();
        if (len2 < 1e-10f) return false;
        float t = Math.Clamp(-Vector3.Dot(start, delta) / len2, 0f, 1f);
        return (start + delta * t).LengthSquared() <= 1f;
    }

    /// <summary>Approximate distance (m) from a point (in the ellipsoid's unit frame) to the ellipsoid surface; 0 inside.</summary>
    private static float DistanceToEllipsoid(Vector3 unitLocal, Vector3 halfExtents)
    {
        float r = unitLocal.Length();
        if (r <= 1f) return 0f;
        Vector3 surface = unitLocal / r;
        return ((unitLocal - surface) * halfExtents).Length();
    }
}
