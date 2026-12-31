using System.Numerics;
using Silk.NET.Maths;
using Asswipe.Client.Components.Graphics;
using Asswipe.Client.Context;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.Spills;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Client.Systems.Particles;

/// <summary>
/// CPU particle simulation for rain and blood. Each frame it runs <see cref="ParticleEmitterComponent"/>s, moves and ages
/// every particle, and hands the live ones to <see cref="ParticleRenderPass"/>, which draws them all in one instanced
/// call at the end of the g-buffer pass (the whole g-buffer: albedo, the drop's normal and a wet liquid material). A map
/// unloading (<see cref="MapUnloadedEvent"/>) clears them all, so nothing carries over to the next map.
/// <list type="bullet">
/// <item>Rain: streaks spawned in a box above the emitter or the camera. Each drop finds the ground under it once (one
/// world raycast at spawn) and splashes there.</item>
/// <item>Blood: droplets sprayed from a point with gravity and drag. Each carries some litres of blood: where it lands
/// it pours them into a puddle (<see cref="SpillSyncSystem"/>) and is gone (with pooling off it leaves a stain that fades). Hits (<see cref="CharacterHitEvent"/>) spray blood on their own; <see cref="EmitBlood"/> does it by hand.</item>
/// </list>
/// </summary>
public sealed class ParticleSystem : EntitySystem
{
    [Dependency] private ParticleRenderPass _renderPass = default!;
    [Dependency] private SpillSyncSystem _spills = default!;
    [Dependency] private GravitySystem _gravity = default!;
    [Dependency] private SkinFluidSystem _skin = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 900; // after cameras and transforms settle

    public const int MaxParticles = ParticleRenderPass.MaxParticlesPerFrame;

    private const float Gravity = 9.81f;
    private const float RainStretch = 0.025f;   // a streak covers 25 ms of its fall
    private const float BloodStretch = 0.012f;
    /// <summary>How far ahead a drop looks for a wall (s of flight), and how level a surface is no wall any more.</summary>
    private const float WallSeconds = 0.4f, WallUp = 0.7f;
    private const float StainLifetime = 6f;
    // The liquid's g-buffer material (lit with the Liquid row of SurfaceLighting.yml).
    private const float DropRoughness = 0.08f;
    private const float StainRoughness = 0.15f;
    private const float DryRoughness = 0.55f;
    private const float LiquidSpecular = 0.5f;

    public static readonly Vector4 DefaultRainColor = new(0.7f, 0.74f, 0.82f, 0.45f);
    public static readonly Vector4 DefaultBloodColor = new(0.42f, 0.02f, 0.02f, 0.95f);

    /// <summary>Fluid a blood drop pools as: blood out of an artery is oxygenated, everything else that drips is venous.</summary>
    public const string ArterialBlood = "OxygenatedBlood";
    public const string VenousBlood = "DeoxygenatedBlood";
    /// <summary>Litres one spray droplet carries when the caller does not say (a hit's spatter).</summary>
    public float SprayDropLitres = 0.0005f;
    /// <summary>Landed drops pool into puddles (off: they only leave stains that fade).</summary>
    public bool Pooling = true;

    private enum Kind : byte { Rain, Splash, Blood, Stain }

    private struct Particle
    {
        public Vector3D<double> Position;
        public Vector3 Velocity;
        public Vector4 Color;
        public float Size;
        public float Age;
        public float Lifetime;
        public Vector3 Up;      // against the pull where it started
        public Vector3 Pull;    // what it falls with (m/s^2)
        public double Ground;   // dies (rain) or settles (blood) when its height along Up falls below this
        public bool OnGround;   // Ground is real ground (a raycast hit), not a fallback under the void
        public Kind Kind;
        public float Litres;    // fluid it carries: it is spilled where it lands (SpillSyncSystem)
        public string? Fluid;
        public Entity Source;   // the body it came out of
        public Vector3D<double> Start;
        public bool VisualOnly;
        public bool HasWall;    // a wall in its way, seen when it left
        public Vector3D<double> WallPoint;
        public Vector3 WallNormal;

        public readonly double Height => Vector3D.Dot(Position, Up.ToDouble());
    }

    private readonly Particle[] _particles = new Particle[MaxParticles];
    private readonly GpuParticle[] _gpu = new GpuParticle[MaxParticles];
    private int _count;
    private readonly Random _rng = new(12345);
    private readonly Dictionary<Entity, float> _emitAccumulator = new();

    private readonly QueryDescription _emitterQuery = new QueryDescription().WithAll<ParticleEmitterComponent, TransformComponent>();

    /// <summary>Live particles (all kinds).</summary>
    public int Count => _count;

    /// <summary>Blood drops that landed, poured into a puddle and vanished.</summary>
    public int DropsPooled { get; private set; }

    /// <summary>
    /// Blood left on the floor as particles: stains (none while pooling). A drop counts once it has gone below its floor
    /// without being taken; one still falling, however close to the floor, is in flight.
    /// </summary>
    public int Landed
    {
        get
        {
            int n = 0;
            for (int i = 0; i < _count; i++)
                if (_particles[i].Kind == Kind.Stain || (_particles[i].Kind == Kind.Blood && _particles[i].Height < _particles[i].Ground)) n++;
            return n;
        }
    }

    /// <summary>Blood drops still in the air.</summary>
    public int BloodInFlight
    {
        get
        {
            int n = 0;
            for (int i = 0; i < _count; i++) if (_particles[i].Kind == Kind.Blood) n++;
            return n;
        }
    }

    /// <summary>Blood from character hits. Off: hits spray nothing (EmitBlood still works).</summary>
    public bool BloodOnHit = true;

    public int CountOf(bool rain)
    {
        int n = 0;
        for (int i = 0; i < _count; i++)
            if ((_particles[i].Kind is Kind.Rain or Kind.Splash) == rain) n++;
        return n;
    }

    public override void RegisterSystem() { }

    public override void Update(float deltaTime)
    {
        float dt = Math.Clamp(deltaTime, 0f, 0.1f);
        var camera = RenderFrameContext.Eye;

        RunEmitters(dt, camera);
        Simulate(dt);
        Upload();
    }

    // =========================================================================================================
    // Emitting
    // =========================================================================================================

    /// <summary>
    /// Sprays blood from <paramref name="point"/>. <paramref name="direction"/> is the way the blood leaves (usually
    /// along the blow); <paramref name="amount"/> scales the droplet count (about 6 + 1.5 per point of damage).
    /// <paramref name="litres"/> is the blood they carry between them, pooled where they land (negative:
    /// <see cref="SprayDropLitres"/> each); <paramref name="fluid"/> is what it pools as.
    /// </summary>
    public void EmitBlood(Vector3D<double> point, Vector3 direction, float amount, float speed = 3.2f, float litres = -1f, string fluid = VenousBlood, Entity source = default)
    {
        // One physical drop can carry several spray samples. Never multiply a
        // failed skin landing into six new drops when it falls back to the ground.
        int samples = (int)Math.Clamp(6f + amount * 1.5f, 4f, 160f);
        int count = amount <= 0f ? 1 : Math.Min(samples, 24);
        Vector3 dir = direction.LengthSquared() > 1e-6f ? Vector3.Normalize(direction) : Vector3.UnitY;
        var (up, pull) = PullAt(point);
        bool visualOnly = !_spills.SupportsPuddles(point), onGround = false;
        double ground = visualOnly ? 0 : GroundBelow(point, up, 3f, out onGround, localOnly: true);
        float each = (litres < 0f ? samples * SprayDropLitres : litres) / count;
        // Blood is the default look; any other fluid sprays in its own colour (a toxin the liver spills).
        Vector4 baseColor = fluid is VenousBlood or ArterialBlood ? DefaultBloodColor
            : Proto.TryIndex<FluidPrototype>(fluid) is { } fp ? fp.Color : DefaultBloodColor;

        for (int i = 0; i < count; i++)
        {
            // Cone around the blow, plus a little back-spatter toward the attacker.
            Vector3 d = i % 5 == 0 ? -dir : dir;
            d = Vector3.Normalize(d + RandomInSphere() * 0.55f + up * 0.35f);
            float s = speed * (0.35f + _rng.NextSingle() * 0.9f);
            SpawnDrop(new Particle
            {
                Kind = Kind.Blood,
                Source = source,
                Position = point + (RandomInSphere() * 0.03f).ToDouble(),
                Velocity = d * s,
                Color = baseColor * new Vector4(0.8f + _rng.NextSingle() * 0.4f, 1f, 1f, 1f),
                Size = 0.012f + _rng.NextSingle() * 0.022f,
                Lifetime = 2.5f,
                Up = up,
                Pull = pull,
                Ground = ground,
                VisualOnly = visualOnly,
                OnGround = onGround,
                Litres = each,
                Fluid = fluid,
            });
        }
    }

    /// <summary>A few slow drops that fall off a body.</summary>
    public void Drip(Vector3D<double> point, string fluid, float litres, Entity source) => EmitBlood(point, PullAt(point).Pull, 0f, 0.2f, litres, fluid, source);

    /// <summary>
    /// A jet of blood from an open artery: <paramref name="count"/> drops in a tight stream along
    /// <paramref name="direction"/> at about <paramref name="speed"/> m/s (no back-spatter), so it arcs out and falls.
    /// Each drop carries <paramref name="litresPerDrop"/> of oxygenated blood to pool where it lands.
    /// </summary>
    public void EmitBloodJet(Vector3D<double> point, Vector3 direction, int count, float speed, float spread = 0.08f, float litresPerDrop = 0.0005f, Entity source = default)
    {
        Vector3 dir = direction.LengthSquared() > 1e-6f ? Vector3.Normalize(direction) : Vector3.UnitY;
        var (up, pull) = PullAt(point);
        bool visualOnly = !_spills.SupportsPuddles(point), onGround = false;
        double ground = visualOnly ? 0 : GroundBelow(point, up, 3f, out onGround, localOnly: true);
        for (int i = 0; i < count; i++)
        {
            Vector3 d = Vector3.Normalize(dir + RandomInSphere() * spread);
            SpawnDrop(new Particle
            {
                Kind = Kind.Blood,
                Source = source,
                Position = point + (RandomInSphere() * 0.006f).ToDouble(),
                Velocity = d * speed * (0.85f + _rng.NextSingle() * 0.3f),
                Color = DefaultBloodColor * new Vector4(0.9f + _rng.NextSingle() * 0.3f, 1f, 1f, 1f),
                Size = 0.008f + _rng.NextSingle() * 0.012f,
                Lifetime = 2.5f,
                Up = up,
                Pull = pull,
                Ground = ground,
                VisualOnly = visualOnly,
                OnGround = onGround,
                Litres = litresPerDrop,
                Fluid = ArterialBlood,
            });
        }
    }

    [Event]
    public void OnCharacterHit(ref CharacterHitEvent ev)
    {
        if (!BloodOnHit || ev.Damage <= 0f || (ev.Flags & HitFlags.Blocked) != 0) return;
        float amount = (ev.Flags & HitFlags.Glancing) != 0 ? ev.Damage * 0.3f : ev.Damage;
        EmitBlood(ev.Point, ev.Direction, amount, source: ev.Target);
    }

    private void RunEmitters(float dt, Vector3D<double> camera)
    {
        if (_emitAccumulator.Count > 64)
            foreach (var dead in _emitAccumulator.Keys.Where(k => !SkeletonHierarchy.IsAlive(k)).ToList())
                _emitAccumulator.Remove(dead);

        Core.World.Query(in _emitterQuery, (Entity e, ref ParticleEmitterComponent emitter, ref TransformComponent transform) =>
        {
            if (!emitter.Enabled || emitter.Rate <= 0f) return;

            _emitAccumulator.TryGetValue(e, out float pending);
            pending += emitter.Rate * dt;
            int n = (int)pending;
            _emitAccumulator[e] = pending - n;
            if (n == 0) return;

            var origin = transform.WorldMatrix.GetTranslation();
            if (emitter.Kind == ParticleEmitterKind.Rain)
                EmitRain(in emitter, emitter.FollowCamera ? camera : origin, n);
            else
                EmitBloodStream(in emitter, origin, n);
        });
    }

    private void EmitRain(in ParticleEmitterComponent emitter, Vector3D<double> centre, int n)
    {
        Vector2 half = emitter.AreaHalfExtents == Vector2.Zero ? new Vector2(12f, 12f) : emitter.AreaHalfExtents;
        float height = emitter.Height > 0f ? emitter.Height : 12f;
        float speed = emitter.Speed > 0f ? emitter.Speed : 9f;
        float size = emitter.Size > 0f ? emitter.Size : 0.012f;
        Vector4 color = emitter.Color == Vector4.Zero ? DefaultRainColor : emitter.Color;
        var (up, pull) = PullAt(centre);
        Quaternion tilt = Upright.Tilt(up);
        Vector3 velocity = emitter.Wind - up * speed;

        for (int i = 0; i < n; i++)
        {
            // Spread spawn heights over the whole column so a fresh emitter does not drop one sheet of rain.
            var p = centre + Vector3.Transform(new Vector3((_rng.NextSingle() * 2f - 1f) * half.X, height * (0.5f + _rng.NextSingle() * 0.5f), (_rng.NextSingle() * 2f - 1f) * half.Y), tilt).ToDouble();
            double ground = GroundBelow(p, up, height * 2f, out _);
            Spawn(new Particle
            {
                Kind = Kind.Rain,
                Position = p,
                Velocity = velocity * (0.9f + _rng.NextSingle() * 0.2f),
                Color = color,
                Size = size,
                Lifetime = (float)(Vector3D.Dot(p, up.ToDouble()) - ground) / speed + 0.5f,
                Up = up,
                Pull = pull,
                Ground = ground,
            });
        }
    }

    private void EmitBloodStream(in ParticleEmitterComponent emitter, Vector3D<double> origin, int n)
    {
        Vector3 dir = emitter.Direction.LengthSquared() > 1e-6f ? Vector3.Normalize(emitter.Direction) : Vector3.UnitY;
        float speed = emitter.Speed > 0f ? emitter.Speed : 2.5f;
        float size = emitter.Size > 0f ? emitter.Size : 0.02f;
        Vector4 color = emitter.Color == Vector4.Zero ? DefaultBloodColor : emitter.Color;
        var (up, pull) = PullAt(origin);
        bool visualOnly = !_spills.SupportsPuddles(origin), onGround = false;
        double ground = visualOnly ? 0 : GroundBelow(origin, up, 3f, out onGround, localOnly: true);

        for (int i = 0; i < n; i++)
        {
            Spawn(new Particle
            {
                Kind = Kind.Blood,
                VisualOnly = visualOnly,
                OnGround = onGround,
                Litres = SprayDropLitres,
                Fluid = VenousBlood,
                Position = origin,
                Velocity = Vector3.Normalize(dir + RandomInSphere() * 0.25f) * speed * (0.7f + _rng.NextSingle() * 0.6f),
                Color = color,
                Size = size * (0.6f + _rng.NextSingle() * 0.8f),
                Lifetime = 2.5f,
                Up = up,
                Pull = pull,
                Ground = ground,
            });
        }
    }

    /// <summary>A drop that a wall may stop: the first one straight ahead, as far as it gets before it falls much.</summary>
    private void SpawnDrop(Particle p)
    {
        if (_count >= MaxParticles) return;
        float speed = p.Velocity.Length();
        // Slow runoff already has a ground probe. Reserve wall casts for sprays and jets.
        if (!p.VisualOnly && speed > 0.6f && LocalQuery is { } world && world.RaycastWorld(p.Position, p.Velocity / speed, speed * WallSeconds, out var hit) && MathF.Abs(Vector3.Dot(hit.Normal, p.Up)) < WallUp)
        {
            p.HasWall = true;
            p.WallPoint = p.Position + (p.Velocity / speed * hit.Distance).ToDouble();
            p.WallNormal = hit.Normal;
        }
        Spawn(p);
    }

    private void Spawn(in Particle p)
    {
        if (_count >= MaxParticles) return; // full: drop new ones rather than pop live ones
        _particles[_count++] = p with { Start = p.Position };
    }

    // =========================================================================================================
    // Simulation
    // =========================================================================================================

    /// <summary>How much harder than a body a drop is taken by the wind.</summary>
    private const float WindGrip = 4f;

    private void Simulate(float dt)
    {
        int i = 0;
        while (i < _count)
        {
            ref Particle p = ref _particles[i];
            p.Age += dt;
            if (p.Kind != Kind.Stain && _gravity.Field.Wind is { Any: true } wind) p.Velocity += wind.PushAt(p.Position, p.Velocity) * (WindGrip * dt);

            switch (p.Kind)
            {
                case Kind.Rain:
                    var above = p.Position;
                    p.Position += (p.Velocity * dt).ToDouble();
                    if (_skin.Catch(above, p.Position, p.Start, Entity.Null, BodyDamageSystem.Water, _skin.Rules.RainDropLitres))
                    {
                        Kill(i);
                        continue;
                    }
                    if (p.Height <= p.Ground)
                    {
                        Particle drop = p;
                        Kill(i);
                        Splash(drop);
                        continue;
                    }
                    break;

                case Kind.Splash:
                    p.Velocity += p.Pull * dt;
                    p.Position += (p.Velocity * dt).ToDouble();
                    p.Color.W = MathF.Max(0f, p.Color.W - dt * 1.2f);
                    break;

                case Kind.Blood:
                    p.Velocity += p.Pull * dt;
                    p.Velocity *= MathF.Max(0f, 1f - 0.6f * dt); // air drag
                    var before = p.Position;
                    p.Position += (p.Velocity * dt).ToDouble();
                    if (p.VisualOnly)
                    {
                        if (p.Age >= 0.55f) { Kill(i); continue; }
                        break;
                    }
                    // The first skin in its way.
                    if (p.Fluid != null && _skin.Catch(before, p.Position, p.Start, p.Source, p.Fluid, p.Litres))
                    {
                        Kill(i);
                        continue;
                    }
                    if (p.HasWall && p.Height > p.Ground && Vector3.Dot((p.Position - p.WallPoint).ToFloat(), p.WallNormal) is <= 0f and var through)
                    {
                        if (Pooling && p.Litres > 0f && p.Fluid != null) _spills.Landed(p.Position - (p.WallNormal * through).ToDouble(), p.WallNormal, p.Fluid, p.Litres, p.Source);
                        DropsPooled++;
                        Kill(i);
                        continue;
                    }
                    if (p.Height <= p.Ground)
                    {
                        // Pool what it carries and vanish: the puddle shows it from here on.
                        if (Pooling && p.OnGround && p.Litres > 0f && p.Fluid != null)
                        {
                            _spills.Landed(p.Position + p.Up.ToDouble() * (p.Ground - p.Height), p.Up, p.Fluid, p.Litres, p.Source);
                            DropsPooled++;
                            Kill(i);
                            continue;
                        }
                        if (!p.OnGround) { Kill(i); continue; }
                        // Nothing to pool (pooling off, or no fluid): settle as a stain just above the floor that fades.
                        p.Litres = 0f;
                        p.Kind = Kind.Stain;
                        p.Position += p.Up.ToDouble() * (p.Ground - p.Height + 0.004);
                        p.Velocity = Vector3.Zero;
                        p.Size *= 2.5f;
                        p.Age = 0f;
                        p.Lifetime = StainLifetime;
                    }
                    break;

                case Kind.Stain:
                    // Hold, then fade over the last two seconds.
                    float left = p.Lifetime - p.Age;
                    if (left < 2f) p.Color.W = DefaultBloodColor.W * MathF.Max(0f, left / 2f);
                    break;
            }

            if (p.Age >= p.Lifetime) { Kill(i); continue; }
            i++;
        }
    }

    private void Splash(in Particle drop)
    {
        Quaternion tilt = Upright.Tilt(drop.Up);
        Vector4 color = drop.Color;
        var at = drop.Position + drop.Up.ToDouble() * (drop.Ground - drop.Height + 0.01);
        for (int k = 0; k < 2; k++)
        {
            Vector3 v = new((_rng.NextSingle() - 0.5f) * 1.2f, 0.8f + _rng.NextSingle() * 0.8f, (_rng.NextSingle() - 0.5f) * 1.2f);
            Spawn(new Particle
            {
                Kind = Kind.Splash,
                Position = at,
                Velocity = Vector3.Transform(v, tilt),
                Color = new Vector4(color.X, color.Y, color.Z, color.W * 1.2f),
                Size = 0.01f,
                Lifetime = 0.25f,
                Up = drop.Up,
                Pull = drop.Pull,
                Ground = double.NegativeInfinity,
            });
        }
    }

    /// <summary>Swap-remove: order does not matter, and the array stays packed for the upload.</summary>
    private void Kill(int i) => _particles[i] = _particles[--_count];

    public void Clear()
    {
        _count = 0;
        _emitAccumulator.Clear();
        _renderPass.Stage(_gpu, 0, default); // nothing left to draw, even before the next update
    }

    /// <summary>Rain, blood in flight and stains belong to the map they were made on.</summary>
    [Event]
    public void OnMapUnloaded(ref MapUnloadedEvent ev) => Clear();

    [Event]
    public void OnMapLoaded(ref MapLoadedEvent ev) => Clear();

    private void Upload()
    {
        // The graphics card gets floats, so they are told from a point close by.
        var from = RenderFrameContext.Eye;
        for (int i = 0; i < _count; i++)
        {
            ref readonly Particle p = ref _particles[i];
            float stretch = p.Kind switch { Kind.Rain => RainStretch, Kind.Blood => BloodStretch, Kind.Stain => -1f, _ => 0f };
            // Wet and glossy in flight; a stain dulls as it dries.
            float roughness = p.Kind == Kind.Stain ? StainRoughness + (DryRoughness - StainRoughness) * Math.Clamp(p.Age / p.Lifetime, 0f, 1f) : DropRoughness;
            _gpu[i] = new GpuParticle
            {
                PositionSize = new Vector4((p.Position - from).ToFloat(), p.Size),
                VelocityStretch = new Vector4(p.Velocity, stretch),
                Color = p.Color,
                Material = new Vector4(roughness, LiquidSpecular, 0f, 0f),
            };
        }

        _renderPass.Stage(_gpu, _count, from);
    }

    // =========================================================================================================
    // Helpers
    // =========================================================================================================

    /// <summary>What a drop falls with somewhere, and which way is up there.</summary>
    private (Vector3 Up, Vector3 Pull) PullAt(in Vector3D<double> p) => (_gravity.UpAt(p), _gravity.At(p) * Gravity);

    /// <summary>How high along <paramref name="up"/> the static world under a point is, or <paramref name="drop"/> below the point when there is none.</summary>
    // Never project through a vehicle floor onto the planet in its parent space.
    private Asswipe.Shared.Physics.IWorldQuery? LocalQuery =>
        Core.WorldQuery is Asswipe.Shared.Physics.ShipWorldQuery ships ? ships.Inner : Core.WorldQuery;

    private double GroundBelow(in Vector3D<double> p, Vector3 up, float drop, out bool hitGround, bool localOnly = false)
    {
        hitGround = (localOnly ? LocalQuery : Core.WorldQuery) is { } query && query.RaycastWorld(p, -up, 200f, out var hit) && (drop = hit.Distance) >= 0f;
        return Vector3D.Dot(p, up.ToDouble()) - drop;
    }

    private Vector3 RandomInSphere()
    {
        while (true)
        {
            var v = new Vector3(_rng.NextSingle() * 2f - 1f, _rng.NextSingle() * 2f - 1f, _rng.NextSingle() * 2f - 1f);
            if (v.LengthSquared() <= 1f) return v;
        }
    }
}
