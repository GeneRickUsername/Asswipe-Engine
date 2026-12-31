using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Audio;
using Asswipe.Shared.Systems.Body;
using Asswipe.Shared.Systems.Ocean;
using Asswipe.Shared.YAML;
using Asswipe.Systems.Physics;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Audio;

/// <summary>
/// Bodies in the sea are heard: they splash in, every stroke stirs the water, their breath bubbles up, and whoever was under for a while gasps
/// when they come up. So are things that fall in. Steps in shallow water are FootstepSoundSystem's.
/// </summary>
public sealed class WaterSoundSystem : EntitySystem
{
    [Dependency] private SoundSystem _sound = default!;
    [Dependency] private SeaSystem _sea = default!;
    [Dependency] private BuoyancySystem _buoyancy = default!;
    [Dependency] private SoundWaterSystem _water = default!;

    /// <summary>The middle of a body over its feet (m), and the parts of the way round at which a stroke pulls and at which each half of another comes.</summary>
    private const float Middle = 1.2f, Pull = 0.4f, Half = 0.5f;

    private struct Wet
    {
        public float Over, Tread, Stroke, Flail, Bubbles, Under;
    }

    private static readonly QueryDescription Bodies = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>();
    private readonly Dictionary<Entity, Wet> _wet = new();
    private readonly List<Entity> _near = [];
    private readonly HashSet<Entity> _nearSet = [];
    private readonly List<Entity> _gone = [];
    private WaterSoundsPrototype? _rules;

    public WaterSoundsPrototype Rules => _rules ??= Proto.TryIndex<WaterSoundsPrototype>(WaterSoundsPrototype.DefaultId) ?? new WaterSoundsPrototype();

    /// <summary>How often each sound was asked for since the start (tests).</summary>
    public Dictionary<string, int> Heard { get; } = new();

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 49;

    /// <summary>The step to hear for feet at a place, if they are in water.</summary>
    public ProtoId<SoundPrototype>? StepAt(in Vector3D<double> feet)
    {
        if (!_sea.Any || !Rules.Wade.IsValid || _sea.Into(feet, true) is not { } sea || sea.Over > -Rules.WadeDepth || _water.Under(feet) <= 0f) return null;
        Count(Rules.Wade);
        return Rules.Wade;
    }

    public override void Update(float deltaTime)
    {
        foreach (var fell in _buoyancy.Splashes) Splash(fell.Place, fell.Speed, fell.Mass >= Rules.BigMass);
        _buoyancy.Splashes.Clear();
        if (!_sea.Any || deltaTime <= 0f) { _wet.Clear(); return; }

        _near.Clear();
        _nearSet.Clear();
        var (ear, reach) = (_sound.Listener, Rules.Reach);
        double reachSq = (double)reach * reach;
        Core.World.Query(in Bodies, (Entity e, ref CombatMovementComponent move, ref TransformComponent t) =>
        {
            if (move.Mode != MovementMode.Disabled && (t.Position - ear).LengthSquared < reachSq)
            {
                _near.Add(e);
                _nearSet.Add(e);
            }
        });
        foreach (var body in _near) Listen(body, deltaTime);
        if (_wet.Count > 0)
        {
            _gone.Clear();
            foreach (var k in _wet.Keys) if (!_nearSet.Contains(k)) _gone.Add(k);
            for (int i = 0; i < _gone.Count; i++) _wet.Remove(_gone[i]);
        }
    }

    private void Listen(Entity body, float dt)
    {
        ref readonly var move = ref body.Get<CombatMovementComponent>();
        var at = body.Get<TransformComponent>().Position;
        if (_sea.Into(at, true) is not { } sea) { _wet.Remove(body); return; }
        bool known = _wet.TryGetValue(body, out var was);
        var now = was with { Over = sea.Over };
        float rises = Vector3.Dot(move.Velocity - sea.Speed, sea.Up);
        if (known && was.Over > 0f != sea.Over > 0f)
            Splash(at, sea.Over > 0f ? MathF.Max(0f, rises) * 0.5f : MathF.Max(0f, -rises), false);

        float middle = sea.Over + Middle;
        var stirs = at + (sea.Up * Middle).ToDouble();
        if (move.Mode == MovementMode.Swim && body.Has<SwimPoseStateComponent>())
        {
            ref readonly var pose = ref body.Get<SwimPoseStateComponent>();
            (now.Tread, now.Stroke, now.Flail) = (pose.Tread, pose.Stroke, pose.Flail);
            bool deep = middle < -Rules.UnderDepth;
            if (known)
            {
                if (pose.Flailing.X > 0.5f) { if (Passed(was.Flail, now.Flail, 0f) || Passed(was.Flail, now.Flail, Half)) Play(deep ? Rules.StrokeUnder : Rules.Flail, stirs, 1f); }
                else if (pose.Stroking.X > 0.5f) { if (Passed(was.Stroke, now.Stroke, Pull)) Play(deep ? Rules.StrokeUnder : Rules.Stroke, stirs, 1f); }
                else if (Passed(was.Tread, now.Tread, 0f) || Passed(was.Tread, now.Tread, Half)) Play(deep ? Rules.StrokeUnder : Rules.Stroke, stirs, Rules.TreadVolume);
            }
        }

        if (body.Has<BreathingComponent>() && !body.Has<DeadComponent>())
        {
            // Feet more than 0.5m above the sea surface: head cannot be underwater; skip BoneMap + ComputeWorldMatrix!
            if (sea.Over > 0.5f && now.Under <= 0f)
            {
                now.Under = now.Bubbles = 0f;
            }
            else
            {
                var mouth = Breath.HeadOf(body, body.Get<BreathingComponent>());
                if (_water.Under(mouth) > 0.5f)
                {
                    bool panics = body.Has<SwimmingComponent>() && body.Get<SwimmingComponent>().Sinking;
                    now.Under += dt;
                    now.Bubbles += dt;
                    if (now.Bubbles >= (panics ? Rules.PanicEvery : Rules.BubblesEvery))
                    {
                        now.Bubbles = 0f;
                        Play(Rules.Bubbles, mouth, panics ? 1f : 0.6f);
                    }
                }
                else
                {
                    bool awake = !body.Has<NerveComponent>() || !body.Get<NerveComponent>().Unconscious;
                    if (now.Under >= Rules.GaspAfter && awake) Play(Rules.Gasp, mouth, SoundCueSystem.VolumeOf(now.Under, Rules.GaspFull, Rules.GaspMinVolume));
                    now.Under = now.Bubbles = 0f;
                }
            }
        }
        _wet[body] = now;
    }

    /// <summary>Whether something that goes round from 0 to 1 got past a point.</summary>
    public static bool Passed(float was, float now, float point) => was != now && (now >= was ? was < point && now >= point : was < point || now >= point);

    private void Splash(in Vector3D<double> at, float speed, bool big)
    {
        if (speed >= Rules.SplashMinSpeed) Play(big ? Rules.BigSplash : Rules.Splash, at, SoundCueSystem.VolumeOf(speed, Rules.SplashFullSpeed, Rules.SplashMinVolume));
    }

    private void Play(ProtoId<SoundPrototype> sound, in Vector3D<double> at, float volume)
    {
        if (!sound.IsValid) return;
        Count(sound);
        _sound.PlayAt(at, sound, volume);
    }

    private void Count(ProtoId<SoundPrototype> sound) => Heard[sound.Id!] = Heard.GetValueOrDefault(sound.Id!) + 1;
}
