using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Body;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Systems.Spills;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Body;

/// <summary>
/// Gives every blow that gets through its wound (<see cref="WoundList"/>), and lets wounds clot, heal, open again and get
/// infected. The bleeding itself is CirculationSystem's; a wound only knows which bleed is its own.
/// </summary>
public sealed class WoundSystem : EntitySystem
{
    [Dependency] private SpillSystem _spills = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -51; // after the circulation

    private const float DirtSeconds = 1f;

    private static readonly QueryDescription Wounded = new QueryDescription().WithAll<WoundsComponent>();
    private static readonly QueryDescription Whole = new QueryDescription().WithAny<CirculationComponent, LimbConditionComponent>().WithNone<WoundsComponent>();

    private readonly List<Entity> _scratch = [];
    private readonly Random _dice = new();
    private List<WoundPrototype>? _types;
    private WoundHealingPrototype? _rules;
    private float _dirt;

    /// <summary>The blow being dealt with: its wound, and an organ it reached before the wound was there.</summary>
    private (Entity Body, Wound Wound)? _blow;
    private (Entity Body, string Organ)? _reached;

    private WoundHealingPrototype Rules => _rules ??= Proto.TryIndex<WoundHealingPrototype>(WoundHealingPrototype.DefaultId) ?? new();

    private WoundList NewList() => new(Rules, id => Proto.TryIndex<WoundPrototype>(id), id => Proto.TryIndex<LayerMaterialPrototype>(id));

    // ------------------------------------------------------------------ blows

    [Event]
    public void OnCharacterHit(ref CharacterHitEvent ev) => (_blow, _reached) = (null, null);

    [Event]
    public void OnDamageDealt(ref DamageDealtEvent ev)
    {
        var body = ev.Target;
        float damage = ev.Result.BodyDamage;
        if (damage <= 0f || !SkeletonHierarchy.IsAlive(body)) return;
        if (!body.Has<WoundsComponent>())
        {
            if (!body.Has<CirculationComponent>() && !body.Has<LimbConditionComponent>()) return;
            AddComponent(body, new WoundsComponent { List = NewList() });
        }
        var list = body.Get<WoundsComponent>().List;
        string bone = ev.Bone ?? string.Empty;
        var limb = LimbConditionComponent.LimbOf(bone, ev.Zone);
        Reopen(body, list, bone, damage);

        // A hard blow can do more than bruise.
        _types ??= [.. Proto.EnumeratePrototypes<WoundPrototype>().OrderByDescending(t => t.AtLeast).ThenBy(t => t.ID, StringComparer.Ordinal)];
        Wound? wound = null;
        var layers = ev.Result.Layers;
        float[]? harm = layers == null ? null : [.. layers.Harm];
        foreach (var type in _types)
        {
            if (layers != null && type.Breaks.IsValid)
            {
                float broken = type.On(bone) ? Break(layers, type.Breaks, harm!) : 0f;
                if (broken <= 0f) continue;
                wound = list.Add(type, bone, limb, broken, layers.Part, Shares(_taken, broken));
                damage -= broken;
                if (damage <= Nothing) break;
                continue;
            }
            if (!type.Fits(ev.Result.Wound, bone, ev.Result.BodyDamage) || type.Chance < 1f && _dice.NextSingle() >= type.Chance) continue;
            float part = damage * Math.Clamp(type.Share, 0f, 1f);
            // The rest is the same mix of layers in each wound it is split over.
            wound = list.Add(type, bone, limb, part, layers?.Part, harm == null ? null : Shares(harm, damage));
            for (int i = 0; i < harm?.Length; i++) harm[i] *= 1f - part / damage;
            damage -= part;
            if (damage <= Nothing) break;
        }
        if (wound == null) return;
        if (wound.Type.Open && Rules.Missiles.TryGetValue(ev.Type, out var missile) && (layers == null ? ev.Result.ResidualVelocityMps <= missile.Through : ev.Result.ResidualVelocityMps <= 0f)) wound.Stuck.Add(missile.Name);
        if (LastBleed(body, bone) is { } bleed && !list.All.Any(w => w.BleedId == bleed.Id)) wound.BleedId = bleed.Id;
        if (_reached is { } reached && reached.Body == body) wound.Organ = reached.Organ;
        (_blow, _reached) = ((body, wound), null);
        WoundWork.Sync(body);
    }

    /// <summary>Too little damage to be a wound.</summary>
    private const float Nothing = 1e-3f;

    private float[] _taken = [];

    /// <summary>Takes the harm out of the layers of a material that this blow broke, into <see cref="_taken"/>. Returns how much.</summary>
    private float Break(LayerResult layers, string? material, float[] harm)
    {
        _taken = new float[harm.Length];
        float sum = 0f;
        for (int i = 0; i < harm.Length; i++)
        {
            if ((layers.Broke >> i & 1) == 0 || layers.Part.Layers[i].Material.Id != material) continue;
            sum += _taken[i] = harm[i];
            harm[i] = 0f;
        }
        return sum;
    }

    private static float[] Shares(float[] harm, float damage)
    {
        var shares = new float[harm.Length];
        for (int i = 0; i < shares.Length; i++) shares[i] = harm[i] / damage;
        return shares;
    }

    [Event]
    public void OnOrganDamaged(ref OrganDamagedEvent ev)
    {
        if (!SkeletonHierarchy.IsAlive(ev.Organ) || !ev.Organ.Has<OrganComponent>()) return;
        string id = ev.Organ.Get<OrganComponent>().Id;
        if (_blow is { } blow && blow.Body == ev.Owner) blow.Wound.Organ = id;
        else _reached = (ev.Owner, id);
    }

    /// <summary>The bleed this blow started, if any: the newest one, on the same bone.</summary>
    private static Bleed? LastBleed(Entity body, string bone)
    {
        if (!body.Has<CirculationComponent>()) return null;
        var c = body.Get<CirculationComponent>();
        return c.Bleeds?.Find(b => b.Id == c.NextBleedId - 1 && b.Bone == bone);
    }

    /// <summary>A wound made on purpose, or by a hand that slipped. It bleeds this much, against a blow as bad.</summary>
    public Wound? Make(Entity body, string wound, string bone, Vector3 local, Vector3 outward, float damage, float bleeds)
    {
        if (WoundWork.Of(body) is not { } list || list.Type(wound) is not { } type) return null;
        var made = list.Add(type, bone, LimbConditionComponent.LimbOf(bone), damage);
        if (!made.HasLocal) (made.Local, made.LocalOut, made.HasLocal) = (local, outward, true);
        Bleed(body, made, bleeds);
        WoundWork.Sync(body);
        return made;
    }

    /// <summary>Makes a wound that doesn't bleed do so.</summary>
    public void Bleed(Entity body, Wound wound, float share)
    {
        if (!wound.Type.Open || share <= 0f) return;
        var ev = new WoundReopenedEvent(wound, share);
        RaiseLocalEvent(body, ref ev);
    }

    private void Reopen(Entity body, WoundList list, string bone, float damage)
    {
        foreach (var w in list.All)
            if (w.Bone == bone && (damage >= (w.Shut && w.Care >= 0 ? Rules.ReopenClosedBlow : Rules.ReopenBlow) && (w.Shut || w.State == WoundState.Clotted)))
                Reopen(body, w);
    }

    private void Reopen(Entity body, Wound wound)
    {
        wound.Strain = 0f;
        if (!wound.Type.Open || wound.Damage < Rules.ReopenLeast) return;
        wound.Shut = false;
        Bleed(body, wound, Rules.ReopenBleed);
    }

    // ------------------------------------------------------------------ time

    public override void Update(float deltaTime)
    {
        if (deltaTime <= 0f) return;
        (_blow, _reached) = (null, null);
        _scratch.Clear();
        Core.World.Query(in Whole, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch) AddComponent(e, new WoundsComponent { List = NewList() });

        _dirt += deltaTime;
        float dirt = _dirt >= DirtSeconds ? _dirt : 0f;
        if (dirt > 0f) _dirt = 0f;

        _scratch.Clear();
        Core.World.Query(in Wounded, (Entity e, ref WoundsComponent w) => { if (w.List is { All.Count: > 0 }) _scratch.Add(e); });
        bool crowd = _scratch.Count > 40;
        uint frame = Timing.CurFrame;
        for (int i = 0; i < _scratch.Count; i++)
        {
            var body = _scratch[i];
            float stepDt = deltaTime;
            if (crowd && !(body.Has<CombatMovementComponent>() && body.Get<CombatMovementComponent>().PlayerControlled))
            {
                if ((((uint)body.Id + frame) & 3u) != 0u) continue;
                stepDt = MathF.Min(0.15f, deltaTime * 4f);
            }
            var list = body.Get<WoundsComponent>().List;
            Follow(body, list);
            if (body.Has<DeadComponent>()) continue;
            Run(body, list, stepDt);
            list.Heal(stepDt, body.Has<LimbConditionComponent>() ? body.Get<LimbConditionComponent>().HealRate : Rules.Rate);
            if (dirt > 0f)
            {
                Soil(body, list, dirt);
                Poison(body, list.Fester(dirt));
            }
            WoundWork.Sync(body);
        }
    }

    /// <summary>Keeps up with the bleeds: where they are, and which have stopped.</summary>
    private static void Follow(Entity body, WoundList list)
    {
        var bleeds = body.Has<CirculationComponent>() ? body.Get<CirculationComponent>().Bleeds : null;
        foreach (var w in list.All)
        {
            if (w.BleedId < 0) continue;
            if (bleeds?.Find(b => b.Id == w.BleedId) is not { } bleed) w.BleedId = -1;
            else if (bleed.HasLocal && !w.HasLocal) (w.Local, w.LocalOut, w.HasLocal) = (bleed.Local, bleed.LocalOut, true);
        }
    }

    /// <summary>Running hard pulls clotted wounds open. An arm hardly notices.</summary>
    private void Run(Entity body, WoundList list, float seconds)
    {
        if (!body.Has<CombatMovementComponent>()) return;
        var move = body.Get<CombatMovementComponent>();
        bool hard = new Vector2(move.Velocity.X, move.Velocity.Z).Length() >= move.RunSpeed * Rules.RunShare;
        foreach (var w in list.All)
        {
            if (w.State != WoundState.Clotted || w.Limb is Limb.ArmL or Limb.ArmR) continue;
            w.Strain = MathF.Max(0f, w.Strain + (hard ? seconds : -seconds));
            if (w.Strain >= Rules.RunSeconds) Reopen(body, w);
        }
    }

    /// <summary>Open wounds near the floor get dirty, more so in something spilled.</summary>
    private void Soil(Entity body, WoundList list, float seconds)
    {
        if (!body.Has<TransformComponent>()) return;
        double floor = body.Get<TransformComponent>().Position.Y;
        foreach (var w in list.All)
        {
            if (w.State != WoundState.Open || !SkeletonHierarchy.BoneMap(body).TryGetValue(w.Bone, out var bone) || !SkeletonHierarchy.IsAlive(bone)) continue;
            var at = Vector3D.Transform(new Vector3D<double>(w.Local.X, w.Local.Y, w.Local.Z), bone.Get<TransformComponent>().WorldMatrix);
            if (at.Y - floor > Rules.FloorReach) continue;
            var point = new Vector3D<double>(at.X, floor, at.Z);
            w.Dirt = MathF.Min(1f, w.Dirt + (_spills.Messy(point) ? Rules.MessDirt : Rules.FloorDirt) * seconds / 60f);
        }
    }

    private void Poison(Entity body, float litres)
    {
        if (litres <= 0f || Rules.Toxin.Length == 0 || !body.Has<FluidContainersComponent>()) return;
        body.Get<FluidContainersComponent>().Get(FluidContainersComponent.Bloodstream)?.Add(Rules.Toxin, litres);
    }
}
