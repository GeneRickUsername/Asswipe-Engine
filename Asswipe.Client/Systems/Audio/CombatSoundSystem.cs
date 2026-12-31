using System.Numerics;
using Silk.NET.Maths;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Prototypes.Physics;
using Asswipe.Shared.Prototypes.Audio;
using Asswipe.Shared.Weapons;
using Asswipe.Shared.YAML;

namespace Asswipe.Client.Systems.Audio;

/// <summary>Swings, hits, parries, body slams and touches, and guns, each from where it happened.</summary>
public sealed class CombatSoundSystem : EntitySystem
{
    [Dependency] private SoundSystem _sound = default!;
    [Dependency] private SoundCueSystem _cues = default!;
    [Dependency] private AcousticSurfaceSystem _surfaces = default!;

    /// <summary>PostPhysics / 49: after the fighters' states moved on, before SoundSystem.</summary>
    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 49;

    /// <summary>How far (m) from a slammed body the surface it hit is looked for.</summary>
    private const float ImpactProbe = 0.6f;
    /// <summary>How far (m) either side of a touch its surface's material is looked for.</summary>
    private const float ContactProbe = 0.25f;

    private static readonly QueryDescription Fighters = new QueryDescription().WithAll<CombatActionComponent, TransformComponent>();
    private readonly Dictionary<Entity, CombatActionState> _states = new();
    private readonly List<(Entity Fighter, bool Heavy)> _swings = new();

    private SoundCuesPrototype Cues => _cues.Cues;

    /// <summary>The last body touches heard (tests).</summary>
    public readonly List<BodyContactEvent> RecentContacts = new();

    public override void Update(float deltaTime)
    {
        _swings.Clear();
        Core.World.Query(in Fighters, (Entity e, ref CombatActionComponent action) =>
        {
            _states.TryGetValue(e, out var last);
            _states[e] = action.State;
            if (action.State == CombatActionState.Active && last != CombatActionState.Active) _swings.Add((e, action.HeavyAttack));
        });
        foreach (var (fighter, heavy) in _swings)
            _sound.PlayOn(fighter, heavy && Cues.HeavySwing.IsValid ? Cues.HeavySwing : Cues.Swing, offset: Vector3.UnitY * Cues.SwingHeight);
    }

    [Event]
    public void OnHit(ref CharacterHitEvent ev)
    {
        // A hit that does no harm is still heard, at the quietest.
        _sound.PlayAt(ev.Point, Cues.Wounds.TryGetValue(ev.Wound, out var sound) ? sound : Cues.BodyTap,
            SoundCueSystem.VolumeOf(ev.Damage, Cues.HitFullDamage, Cues.MinHitVolume));
    }

    [Event]
    public void OnDefended(ref HitDefendedEvent ev)
    {
        if (Cues.Defenses.TryGetValue(ev.Outcome, out var sound))
            _sound.PlayOn(ev.Target, sound, SoundCueSystem.VolumeOf(ev.Force, Cues.DefenseFullForce, Cues.MinHitVolume), offset: Vector3.UnitY * Cues.SwingHeight);
    }

    [Event]
    public void OnSlam(ref RagdollImpactEvent ev)
    {
        if (ev.Quiet) return;
        float volume = SoundCueSystem.VolumeOf(ev.Speed, Cues.ImpactFullSpeed, Cues.MinHitVolume);
        _sound.PlayAt(ev.Point, Cues.BodyImpact, volume);
        // What it landed on answers too: boards boom, metal rings.
        if (ev.Direction.LengthSquared() < 1e-6f) return;
        Vector3 into = Vector3.Normalize(ev.Direction);
        if (_surfaces.Trace(ev.Point - (into * ImpactProbe).ToDouble(), into, ImpactProbe * 2f, out var hit))
            _sound.PlayAt(ev.Point, hit.Material.Impact, volume);
    }

    /// <summary>Hands and feet sound like a step on what they touched; the rest of the body thuds.</summary>
    [Event]
    public void OnContact(ref BodyContactEvent ev)
    {
        RecentContacts.Add(ev);
        if (RecentContacts.Count > 64) RecentContacts.RemoveAt(0);
        float volume = SoundCueSystem.VolumeOf(ev.Speed, Cues.ContactFullSpeed, Cues.ContactMinVolume);
        ProtoId<SoundPrototype> sound = Cues.BodyTap;
        if (ev.Zone is HitZone.Hand or HitZone.Foot)
        {
            sound = Cues.Footstep;
            if (_surfaces.Trace(ev.Point + (ev.Normal * ContactProbe).ToDouble(), -ev.Normal, ContactProbe * 2f, out var hit) && hit.Material.Footstep.IsValid)
                sound = hit.Material.Footstep;
        }
        _sound.PlayAt(ev.Point, sound, volume);
    }

    [Event]
    public void OnTrigger(ref FirearmTriggerEvent ev)
    {
        ProtoId<SoundPrototype> sound = ev.Result switch
        {
            TriggerResult.Fired => Cues.AmmoShots.TryGetValue(ev.Ammo, out var shot) ? shot : Cues.Shot,
            TriggerResult.Click => Cues.DryFire,
            _ => default,
        };
        float volume = 1f;
        if (ev.Result == TriggerResult.Fired && SkeletonHierarchy.IsAlive(ev.Shooter) && ev.Shooter.Has<Asswipe.Shared.Components.Combat.NaturalWeaponsComponent>())
        {
            var held = new Asswipe.Shared.Components.Combat.WeaponView(ev.Shooter).Held;
            if (SkeletonHierarchy.IsAlive(held) && Asswipe.Client.Systems.Combat.WeaponPlacementSystem.TryGetAttachment(held, Asswipe.Shared.Components.Weapons.WeaponAttachmentKind.Suppressor, out var sup))
                volume = Math.Clamp(sup.NoiseMultiplier, 0.08f, 1f);
        }
        _sound.PlayAt(ev.Origin, sound, volume);
    }

    [Event]
    public void OnFirearmStep(ref FirearmStepEvent ev)
    {
        if ((ev.Completed ? Cues.StepDone : Cues.StepStarted).TryGetValue(ev.Step, out var sound))
            _sound.PlayOn(ev.Owner, sound, offset: Vector3.UnitY * Cues.SwingHeight);
    }

    [Event]
    public void OnDeleted(ref EntityBeforeDeletedEvent ev) => _states.Remove(ev.Entity);
}
