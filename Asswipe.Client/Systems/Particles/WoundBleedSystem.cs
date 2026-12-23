using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Body;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Events.Combat;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Particles;

/// <summary>
/// Bleeding wounds: where blood leaves a character, as drips (<see cref="ParticleSystem.EmitBlood"/>, small slow bursts
/// that fall away, so a character who keeps moving leaves a trail) and as blood on the skin
/// (<see cref="BodyDamageSystem.AddBlood"/>, which pools at the wound and runs down the body in the damage texture).
/// The spatter at the moment of the hit is ParticleSystem's own; this is what follows it.
/// <para>
/// On a character with a <see cref="CirculationComponent"/> every open bleed (<see cref="CirculationComponent.Bleeds"/>)
/// gets a wound here, kept in its bone's frame so it moves with the body, and drips exactly what that bleed lost in the
/// circulation's last step (<see cref="Bleed.LostLastStep"/>). So a wound bleeds faster with a racing heart, slows to a
/// seep when the heart stops, and stops as it clots. A hole (piercing) bleeds from one point; a cut (slashing) from
/// along its whole length; a bruise (crushing) barely at all. Bleeding inside (bruises, organs) drips nothing.
/// Without a circulation a hit's wound bleeds in proportion to its damage and eases off over <see cref="BleedSeconds"/>.
/// </para>
/// </summary>
public sealed class WoundBleedSystem : EntitySystem
{
    [Dependency] private ParticleSystem _particles = default!;
    [Dependency] private BodyDamageSystem _damage = default!;
    [Dependency] private GravitySystem _gravity = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 899; // just before the particles simulate

    /// <summary>Off: no wounds are opened (the spatter on the hit stays).</summary>
    public bool Enabled = true;
    /// <summary>Drips per second per point of damage at the start, without a circulation (a 10-point hit drips about 6 times a second).</summary>
    public float DripsPerDamage = 0.6f;
    /// <summary>Most drips per second from one wound.</summary>
    public float MaxDripRate = 14f;
    /// <summary>Time constant (s) over which a wound stops bleeding (without a circulation).</summary>
    public float BleedSeconds = 6f;
    /// <summary>Wounds kept per character without a circulation (the oldest closes first).</summary>
    public int MaxWoundsPerCharacter = 8;
    /// <summary>Speed (m/s) the drips leave the wound with.</summary>
    public float DripSpeed = 0.45f;
    /// <summary>Drips per litre lost (with a circulation): 0.1 L/s from a deep cut drips about 12 times a second.</summary>
    public float DripsPerLitre = 120f;
    /// <summary>Points along a cut that blood is put on the skin at.</summary>
    public int CutBloodPoints = 3;
    /// <summary>Jet drops per litre an open artery pushes out (each is a small particle in a tight stream).</summary>
    public float JetDropsPerLitre = 2000f;
    /// <summary>Speed (m/s) of an arterial jet at full pressure, bleeding <see cref="JetReferenceRate"/> litres/s.</summary>
    public float JetSpeed = 3.2f;
    public float JetReferenceRate = 0.08f;
    /// <summary>Share of an arterial wound's blood that stays on the skin (the rest leaves in the jet).</summary>
    public float JetSkinShare = 0.25f;
    /// <summary>Pressed fully, this much of an arterial bleed runs onto the skin instead (round the hand)...</summary>
    public float PressedSkinShare = 0.75f;
    /// <summary>...and the jet that still gets out is this much slower.</summary>
    public float PressedJetSlow = 0.6f;
    /// <summary>Jet drops emitted so far (tests, debug), and the speed of the last spurt.</summary>
    public int JetDrops { get; private set; }
    public float LastJetSpeed { get; private set; }

    private sealed class Wound
    {
        public Entity Target;
        public Entity Bone;
        public Vector3 Local;    // in the bone's frame
        public Vector3 CutLocal; // half the cut, in the bone's frame (zero: a point wound)
        public Vector3 Out;      // the way the blood runs out, in the bone's frame
        public float Rate;       // drips per second now (no circulation)
        public Bleed? Bleed;     // the circulation's bleed it shows
        public float Pending;
        public float JetPending;
        public SkinPoint[] Spots = Array.Empty<SkinPoint>(); // where blood goes on the skin
        public uint Seed;
    }

    /// <summary>Litres the circulation lost through open wounds so far (tests, debug).</summary>
    public float LitresBled { get; private set; }

    private readonly List<Wound> _wounds = new();
    private readonly Dictionary<(Entity, int), Wound> _byBleed = new();
    private readonly HashSet<(Entity, int)> _seen = new();
    private readonly Dictionary<string, Entity> _bones = new(StringComparer.Ordinal);
    private readonly QueryDescription _circulating = new QueryDescription().WithAll<CirculationComponent>();
    private readonly List<Entity> _scratch = new();

    /// <summary>Open wounds (tests, debug).</summary>
    public int WoundCount => _wounds.Count;
    /// <summary>Drips emitted so far (tests, debug).</summary>
    public int Drips { get; private set; }
    /// <summary>Where the last drip came from (world; tests, debug).</summary>
    public Vector3 LastDrip { get; private set; }

    /// <summary>Without a circulation, the hit itself opens the wound.</summary>
    [Event]
    public void OnCharacterHit(ref CharacterHitEvent ev)
    {
        if (!Enabled || ev.Damage <= 0f || (ev.Flags & HitFlags.Blocked) != 0 || !SkeletonHierarchy.IsAlive(ev.Target)) return;
        if (ev.Target.Has<CirculationComponent>()) return; // opened from its bleed instead
        float amount = (ev.Flags & HitFlags.Glancing) != 0 ? ev.Damage * 0.3f : ev.Damage;
        if (ev.Wound == WoundKind.Crushing) amount *= 0.1f;
        var w = Open(ev.Target, ev.Bone, ev.Point, ev.Direction, ev.Wound == WoundKind.Hacking ? ev.CutAxis : Vector3.Zero,
            ev.Wound == WoundKind.Hacking ? CirculationSystem.CutLength(amount) : 0f);
        if (w == null) return;
        w.Rate = MathF.Min(MaxDripRate, amount * DripsPerDamage);
        _wounds.Add(w);
        // Too many on one character: the oldest closes.
        int count = 0;
        for (int i = _wounds.Count - 1; i >= 0; i--)
            if (_wounds[i].Target == ev.Target && _wounds[i].Bleed == null && ++count > MaxWoundsPerCharacter) _wounds.RemoveAt(i);
    }

    private Wound? Open(Entity target, string boneName, Vector3D<double> point, Vector3 direction, Vector3 cutAxis, float cutLength)
    {
        _bones.Clear();
        SkeletonHierarchy.BuildBoneNameMap(target, _bones);
        if (!_bones.TryGetValue(boneName, out var bone) || !SkeletonHierarchy.IsAlive(bone)) return null;
        var world = SkeletonHierarchy.ComputeWorldMatrix(bone);
        if (!Matrix4X4.Invert(world, out var inv)) return null;
        var local = Vector3D.Transform(point, inv);
        // The blood runs out the way the blow went in (a little back toward the attacker shows as the spatter).
        Vector3 dir = direction.LengthSquared() > 1e-6f ? Vector3.Normalize(direction) : Vector3.UnitY;
        var dirLocal = Vector3D.TransformNormal(new Vector3D<double>(-dir.X, -dir.Y, -dir.Z), inv).ToFloat();
        Vector3 half = cutAxis * (cutLength * 0.5f);
        var cutLocal = Vector3D.TransformNormal(new Vector3D<double>(half.X, half.Y, half.Z), inv).ToFloat();

        // Blood goes on the skin at the wound, or at points along a cut.
        int points = cutLength > 0f ? Math.Max(1, CutBloodPoints) : 1;
        var spots = new List<SkinPoint>(points);
        for (int k = 0; k < points; k++)
        {
            float t = points == 1 ? 0f : -1f + 2f * k / (points - 1);
            var at = point + new Vector3D<double>(half.X * t, half.Y * t, half.Z * t);
            if (_damage.TryFindSkin(target, at, out var spot)) spots.Add(spot);
        }
        return new Wound
        {
            Target = target,
            Bone = bone,
            Local = local.ToFloat(),
            CutLocal = cutLocal,
            Out = dirLocal.LengthSquared() > 1e-8f ? Vector3.Normalize(dirLocal) : Vector3.UnitY,
            Spots = spots.ToArray(),
            Seed = (uint)(_wounds.Count * 2654435761u + 12345u),
        };
    }

    /// <summary>Gives every new bleed of every circulating character its wound, and closes wounds whose bleed stopped.</summary>
    private void SyncBleeds()
    {
        _seen.Clear();
        _scratch.Clear();
        Core.World.Query(in _circulating, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
        {
            var bleeds = e.Get<CirculationComponent>().Bleeds;
            if (bleeds == null) continue;
            foreach (var b in bleeds)
            {
                var key = (e, b.Id);
                _seen.Add(key);
                if (_byBleed.ContainsKey(key)) continue;
                var w = Open(e, b.Bone, b.Point, b.Direction, b.CutAxis, b.CutLength);
                if (w == null) { _byBleed[key] = null!; continue; } // no bone to show it on: bleeds without a wound
                w.Bleed = b;
                b.Local = w.Local; b.LocalOut = w.Out; b.HasLocal = true; // the hand that presses it goes here
                _byBleed[key] = w;
                _wounds.Add(w);
            }
        }
        if (_byBleed.Count > _seen.Count)
            foreach (var key in _byBleed.Keys.ToList())
                if (!_seen.Contains(key))
                {
                    if (_byBleed[key] is { } w) _wounds.Remove(w);
                    _byBleed.Remove(key);
                }
    }

    private void Spurt(Wound w, float rate, float pressure, float press)
    {
        var world = SkeletonHierarchy.ComputeWorldMatrix(w.Bone);
        if (!SkeletonHierarchy.IsFinite(world)) return;
        w.Seed = w.Seed * 1664525u + 1013904223u;
        float t = w.CutLocal == Vector3.Zero ? 0f : (w.Seed >> 8) / 16777216f * 2f - 1f;
        Vector3 local = w.Local + w.CutLocal * t;
        Vector3 point = Vector3D.Transform(new Vector3D<double>(local.X, local.Y, local.Z), world).ToFloat();
        Vector3 outDir = Vector3D.TransformNormal(new Vector3D<double>(w.Out.X, w.Out.Y, w.Out.Z), world).ToFloat();
        outDir = outDir.LengthSquared() > 1e-8f ? Vector3.Normalize(outDir) : Vector3.UnitY;
        // Faster with a stronger beat (this frame's rate against the reference) and the pressure left.
        float speed = JetSpeed * Math.Clamp(MathF.Sqrt(rate / MathF.Max(1e-4f, JetReferenceRate)), 0.3f, 1.6f) * Math.Clamp(MathF.Sqrt(pressure), 0.15f, 1f);
        speed *= 1f - PressedJetSlow * press; // squirts out between the fingers
        int count = Math.Min(40, (int)w.JetPending);
        w.JetPending -= count;
        _particles.EmitBloodJet(point, Vector3.Normalize(outDir + new Vector3(0f, 0.15f, 0f)), count, speed, 0.08f + 0.45f * press, 1f / MathF.Max(1f, JetDropsPerLitre), w.Target);
        JetDrops += count;
        LastJetSpeed = speed;
    }

    public override void Update(float deltaTime)
    {
        if (!(deltaTime > 0f)) return;
        float dt = MathF.Min(deltaTime, 0.1f);
        if (Enabled) SyncBleeds();

        for (int i = _wounds.Count - 1; i >= 0; i--)
        {
            var w = _wounds[i];
            if (!SkeletonHierarchy.IsAlive(w.Bone) || !SkeletonHierarchy.IsAlive(w.Target)) { _wounds.RemoveAt(i); continue; }

            if (w.Bleed != null)
            {
                // What this bleed lost in the circulation's last step.
                float share = w.Bleed.LostLastStep;
                w.Bleed.LostLastStep = 0f; // counted once, even if the circulation skips a frame
                if (share <= 0f) continue;
                LitresBled += share;
                if (w.Bleed.Arterial)
                {
                    // An open artery: the blood leaves in a jet on each beat, at the pressure the heart still has.
                    ref readonly var c = ref w.Target.Get<CirculationComponent>();
                    // A hand on it: the blood wells out round the fingers onto the skin, and what still sprays is weaker.
                    float press = w.Bleed.Press;
                    float skin = share * (JetSkinShare + (PressedSkinShare - JetSkinShare) * press);
                    if (w.Spots.Length > 0)
                        foreach (var spot in w.Spots) _damage.AddBlood(w.Target, spot, skin / w.Spots.Length);
                    w.JetPending += (share - skin) * JetDropsPerLitre;
                    if (w.JetPending >= 1f) Spurt(w, share / dt, c.Pressure, press);
                    continue;
                }
                w.Pending += MathF.Min(share * DripsPerLitre, MaxDripRate * dt);
                if (w.Spots.Length > 0)
                    foreach (var spot in w.Spots) _damage.AddBlood(w.Target, spot, share / w.Spots.Length);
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
            Vector3 outDir = Vector3D.TransformNormal(new Vector3D<double>(w.Out.X, w.Out.Y, w.Out.Z), world).ToFloat();
            if (outDir.LengthSquared() > 1e-8f) outDir = Vector3.Normalize(outDir);
            // Mostly down: the drips run off the wound and fall (the trail), with a little push out of it.
            Vector3 drip = Vector3.Normalize(outDir * 0.5f - _gravity.UpAt(world.GetTranslation()));
            while (w.Pending >= 1f)
            {
                w.Pending -= 1f;
                // A cut drips from anywhere along it.
                w.Seed = w.Seed * 1664525u + 1013904223u;
                float t = w.CutLocal == Vector3.Zero ? 0f : (w.Seed >> 8) / 16777216f * 2f - 1f;
                Vector3 local = w.Local + w.CutLocal * t;
                Vector3 point = Vector3D.Transform(new Vector3D<double>(local.X, local.Y, local.Z), world).ToFloat();
                // A drip of a circulation's bleed carries its share of the litres lost; a wound without one, a nominal drip.
                _particles.EmitBlood(point, drip, 0f, DripSpeed, w.Bleed != null ? 1f / MathF.Max(1f, DripsPerLitre) : -1f, source: w.Target); // a few droplets per drip
                Drips++;
                LastDrip = point;
            }
        }
    }
}
