using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Body;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Particles;

/// <summary>
/// Bleeding wounds: a hit that does damage (not one stopped by a guard) leaves a wound on the bone it struck, at the spot
/// it struck (kept in that bone's frame, so it moves with the body). The wound drips blood through
/// <see cref="ParticleSystem.EmitBlood"/> as small, slow bursts that fall away from it, so a character who keeps moving
/// leaves a trail. The spatter at the moment of the hit is ParticleSystem's own; this is what follows it.
/// <para>
/// On a character with a <see cref="CirculationComponent"/> the wounds bleed what the circulation actually loses: each
/// frame's drop in blood is shared between the character's open wounds (by how hard each was hit, clotting at the
/// circulation's own rate), and turned into drips (<see cref="DripsPerLitre"/>) and into blood on the skin, which
/// <see cref="BodyDamageSystem.AddBlood"/> pools at the wound and runs down the body in the damage texture. So a
/// character bleeds faster with a racing heart, slows to a seep when it stops, and stops with the clotting. Without a
/// circulation a wound bleeds in proportion to the hit's damage and eases off over <see cref="BleedSeconds"/>.
/// </para>
/// </summary>
public sealed class WoundBleedSystem : EntitySystem
{
    [Dependency] private ParticleSystem _particles = default!;
    [Dependency] private BodyDamageSystem _damage = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 899; // just before the particles simulate

    /// <summary>Off: no wounds are opened (the spatter on the hit stays).</summary>
    public bool Enabled = true;
    /// <summary>Drips per second per point of damage at the start (a 10-point hit drips about 6 times a second).</summary>
    public float DripsPerDamage = 0.6f;
    /// <summary>Most drips per second from one wound.</summary>
    public float MaxDripRate = 14f;
    /// <summary>Time constant (s) over which a wound stops bleeding.</summary>
    public float BleedSeconds = 6f;
    /// <summary>Wounds kept per character (the oldest closes first).</summary>
    public int MaxWoundsPerCharacter = 8;
    /// <summary>Speed (m/s) the drips leave the wound with.</summary>
    public float DripSpeed = 0.45f;
    /// <summary>Drips per litre lost (with a circulation): 0.1 L/s from a deep cut drips about 12 times a second.</summary>
    public float DripsPerLitre = 120f;

    private sealed class Wound
    {
        public Entity Target;
        public Entity Bone;
        public Vector3 Local;   // in the bone's frame
        public Vector3 Out;     // the way the blood runs out, in the bone's frame
        public float Rate;      // drips per second now (no circulation)
        public float Weight;    // share of the character's bleeding (with a circulation)
        public float Pending;
        public Vector2 Texel;   // on the damage texture (blood on the skin)
        public bool HasTexel;
    }

    private readonly Dictionary<Entity, float> _lastBlood = new();
    private readonly Dictionary<Entity, float> _weightSums = new();
    /// <summary>Litres the circulation lost through open wounds so far (tests, debug).</summary>
    public float LitresBled { get; private set; }

    private readonly List<Wound> _wounds = new();
    private readonly Dictionary<string, Entity> _bones = new(StringComparer.Ordinal);

    /// <summary>Open wounds (tests, debug).</summary>
    public int WoundCount => _wounds.Count;
    /// <summary>Drips emitted so far (tests, debug).</summary>
    public int Drips { get; private set; }
    /// <summary>Where the last drip came from (world; tests, debug).</summary>
    public Vector3 LastDrip { get; private set; }

    [Event]
    public void OnCharacterHit(ref CharacterHitEvent ev)
    {
        if (!Enabled || ev.Damage <= 0f || (ev.Flags & HitFlags.Blocked) != 0 || !SkeletonHierarchy.IsAlive(ev.Target)) return;
        _bones.Clear();
        SkeletonHierarchy.BuildBoneNameMap(ev.Target, _bones);
        if (!_bones.TryGetValue(ev.Bone, out var bone) || !SkeletonHierarchy.IsAlive(bone)) return;
        var world = SkeletonHierarchy.ComputeWorldMatrix(bone);
        if (!Matrix4X4.Invert(world, out var inv)) return;
        var local = Vector3D.Transform(ev.Point, inv);
        // The blood runs out the way the blow went in (a little back toward the attacker shows as the spatter).
        Vector3 dir = ev.Direction.LengthSquared() > 1e-6f ? Vector3.Normalize(ev.Direction) : Vector3.UnitY;
        var dirLocal = Vector3D.TransformNormal(new Vector3D<double>(-dir.X, -dir.Y, -dir.Z), inv).ToFloat();
        float amount = (ev.Flags & HitFlags.Glancing) != 0 ? ev.Damage * 0.3f : ev.Damage;
        bool hasTexel = _damage.TryFindTexel(ev.Target, ev.Point, out var texel);
        if (ev.Target.Has<CirculationComponent>() && !_lastBlood.ContainsKey(ev.Target))
            _lastBlood[ev.Target] = ev.Target.Get<CirculationComponent>().Blood;
        _wounds.Add(new Wound
        {
            Target = ev.Target,
            Bone = bone,
            Local = local.ToFloat(),
            Out = dirLocal.LengthSquared() > 1e-8f ? Vector3.Normalize(dirLocal) : Vector3.UnitY,
            Rate = MathF.Min(MaxDripRate, amount * DripsPerDamage),
            Weight = amount,
            Texel = texel,
            HasTexel = hasTexel,
        });
        // Too many on one character: the oldest closes.
        int count = 0;
        for (int i = _wounds.Count - 1; i >= 0; i--)
            if (_wounds[i].Target == ev.Target && ++count > MaxWoundsPerCharacter) _wounds.RemoveAt(i);
    }

    public override void Update(float deltaTime)
    {
        if (!(deltaTime > 0f)) return;
        float dt = MathF.Min(deltaTime, 0.1f);

        // Blood each circulating character lost since last frame, and its wounds' total weight.
        _weightSums.Clear();
        foreach (var w in _wounds)
            if (SkeletonHierarchy.IsAlive(w.Target) && w.Target.Has<CirculationComponent>())
                _weightSums[w.Target] = _weightSums.GetValueOrDefault(w.Target) + w.Weight;

        foreach (var (target, _) in _weightSums)
        {
            ref readonly var c = ref target.Get<CirculationComponent>();
            float before = _lastBlood.TryGetValue(target, out float b) ? b : c.Blood;
            float lost = MathF.Max(0f, before - c.Blood);
            _lastBlood[target] = c.Blood;
            _lostThisFrame[target] = lost;
        }

        for (int i = _wounds.Count - 1; i >= 0; i--)
        {
            var w = _wounds[i];
            if (!SkeletonHierarchy.IsAlive(w.Bone) || !SkeletonHierarchy.IsAlive(w.Target)) { _wounds.RemoveAt(i); continue; }

            if (w.Target.Has<CirculationComponent>())
            {
                ref readonly var c = ref w.Target.Get<CirculationComponent>();
                // Clots at the circulation's rate, so the shares follow its bleeding down.
                w.Weight *= MathF.Exp(-dt * 1.1f / MathF.Max(1f, c.ClotTime));
                float total = _weightSums.GetValueOrDefault(w.Target);
                float share = total > 0f ? _lostThisFrame.GetValueOrDefault(w.Target) * w.Weight / total : 0f;
                if (c.Bleeding < 1e-4f && w.Weight < 0.2f) { _wounds.RemoveAt(i); continue; }
                if (share <= 0f) continue;
                LitresBled += share;
                w.Pending += MathF.Min(share * DripsPerLitre, MaxDripRate * dt);
                if (w.HasTexel) _damage.AddBlood(w.Target, w.Texel, share);
            }
            else
            {
                if (w.Rate < 0.3f) { _wounds.RemoveAt(i); continue; }
                w.Pending += w.Rate * dt;
                w.Rate *= MathF.Exp(-dt / MathF.Max(0.1f, BleedSeconds));
            }

            if (w.Pending < 1f) continue;
            var world = SkeletonHierarchy.ComputeWorldMatrix(w.Bone);
            if (!SkeletonHierarchy.IsFinite(world)) continue;
            Vector3 point = Vector3D.Transform(new Vector3D<double>(w.Local.X, w.Local.Y, w.Local.Z), world).ToFloat();
            Vector3 outDir = Vector3D.TransformNormal(new Vector3D<double>(w.Out.X, w.Out.Y, w.Out.Z), world).ToFloat();
            if (outDir.LengthSquared() > 1e-8f) outDir = Vector3.Normalize(outDir);
            // Mostly down: the drips run off the wound and fall (the trail), with a little push out of it.
            Vector3 drip = Vector3.Normalize(outDir * 0.5f - Vector3.UnitY);
            while (w.Pending >= 1f)
            {
                w.Pending -= 1f;
                _particles.EmitBlood(point, drip, 0f, DripSpeed); // a few droplets per drip
                Drips++;
                LastDrip = point;
            }
        }

        // Forget characters with no wounds left.
        if (_lastBlood.Count > _weightSums.Count)
            foreach (var e in _lastBlood.Keys.ToList())
                if (!_weightSums.ContainsKey(e)) _lastBlood.Remove(e);
        _lostThisFrame.Clear();
    }

    private readonly Dictionary<Entity, float> _lostThisFrame = new();
}
