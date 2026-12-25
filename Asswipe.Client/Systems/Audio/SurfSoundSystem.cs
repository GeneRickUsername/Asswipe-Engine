using Arch.Core.Extensions;
using Asswipe.Client.Audio.Synth;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Audio;
using Asswipe.Shared.Systems.Ocean;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Audio;

/// <summary>
/// The sea itself is heard. Every so often this looks for the nearest shores around the listener, and each sounds with the waves that really
/// come in there. Out at sea there is the water below and the crests that break around, and under water a rumble.
/// Aboard a ship or a car it is the sea around that: everything is looked for in the space of the sea, and heard from where that is seen from aboard.
/// </summary>
public sealed class SurfSoundSystem : EntitySystem
{
    [Dependency] private SoundSystem _sound = default!;
    [Dependency] private SeaSystem _sea = default!;
    [Dependency] private SoundWaterSystem _water = default!;
    [Dependency] private WaterSoundSystem _rules = default!;

    /// <summary>The first step (m) out from the listener to look for a shore, how much longer each one after is, and how often its place is halved.</summary>
    private const double FirstStep = 6, Longer = 1.35;
    private const int Halvings = 7;
    /// <summary>How high over the water its sounds are made (m), and how long (s) a loop takes to fade out.</summary>
    private const float Lift = 0.4f, Fade = 1.5f;
    /// <summary>Shores stay where they are, so they are only looked for again once the listener went this far (m).</summary>
    private const double Moved = 2;

    /// <summary>A place on a shore where waves break.</summary>
    public sealed class Shore
    {
        public Vector3D<double> Way { get; internal set; }
        /// <summary>In the space of the sea.</summary>
        public Vector3D<double> Place { get; internal set; }
        /// <summary>How far from the listener it is (m).</summary>
        public double Far { get; internal set; }
        /// <summary>How loud it is now (0..1), and how many waves broke there.</summary>
        public float Level { get; internal set; }
        public int Broke { get; internal set; }
        internal WaveSwell Swell;
        internal ActiveSound? Sound;
    }

    private readonly Dictionary<int, Shore> _shores = new();
    private readonly Random _random = new();
    private ActiveSound? _open, _rumble;
    private WaveSwell _under;
    private float _since = float.MaxValue, _looked;
    private Entity _planet = Entity.Null;
    /// <summary>From the space of the sea to that of the listener, who may be aboard something.</summary>
    private SpacePose _aboard = SpacePose.Same;
    /// <summary>Where the listener was, and how high the waves were, when shores were last looked for.</summary>
    private (Vector3D<double> Ear, float Waves) _from;

    /// <summary>The shores that are heard now, by the direction they were found in.</summary>
    public IReadOnlyDictionary<int, Shore> Shores => _shores;
    /// <summary>Crests that broke out at sea since the start.</summary>
    public int Crests { get; private set; }
    /// <summary>How loud the open sea is at the listener (0..1).</summary>
    public float Open { get; private set; }

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    /// <summary>After SoundSystem has moved the listener.</summary>
    public override int Order => 51;

    public override void Update(float deltaTime)
    {
        var rules = _rules.Rules;
        Loop(ref _rumble, rules.Rumble, _sound.Listener, _water.Ear);
        if (_sea.ShapeFrom(_sound.Listener, rules.SurfReach, out var toSea) is not { } sea)
        {
            foreach (var shore in _shores.Values) Silence(ref shore.Sound);
            _shores.Clear();
            Silence(ref _open);
            (_since, Open) = (float.MaxValue, 0f);
            _from = default;
            return;
        }
        _aboard = toSea.Back;
        var ear = toSea.Of(_sound.Listener);
        if (sea.Planet != _planet) (_planet, _since, _from) = (sea.Planet, float.MaxValue, default);
        float waves = sea.Waves.Spectrum.SignificantHeight, loud = rules.Loudness(waves), half = MathF.Max(waves * 0.5f, 0.01f);
        var under = sea.WayTo(ear);
        _since += deltaTime;
        if (_since >= rules.SurfEvery)
        {
            _since = 0f;
            if (_from.Waves != waves || Vector3D.Distance(_from.Ear, ear) > Moved)
            {
                _from = (ear, waves);
                Look(sea, rules, ear, under, waves);
            }
        }

        foreach (var shore in _shores.Values)
        {
            float crest = shore.Swell.Step(rules, sea.Height(shore.Way, rules.SwellDepth) / half, deltaTime);
            shore.Level = shore.Swell.Level * loud;
            Loop(ref shore.Sound, rules.Surf, _aboard.Of(shore.Place), shore.Level);
            if (crest <= 0f) continue;
            shore.Broke++;
            _sound.PlayAt(_aboard.Of(shore.Place), rules.Breaker, loud * MathF.Min(crest, 1.5f));
        }
        OpenSea(sea, rules, under, loud, half, deltaTime);
    }

    private void OpenSea(in SeaShape sea, WaterSoundsPrototype rules, in Vector3D<double> under, float loud, float half, float dt)
    {
        float depth = sea.Depth(under);
        float height = depth > 0f ? sea.Height(under, depth) : 0f;
        _under.Step(rules, height / half, dt);
        // It gets quieter toward the shore, where the surf takes over.
        Open = depth > 0f ? _under.Level * loud * Math.Clamp(depth / rules.SwellDepth, 0f, 1f) : 0f;
        Loop(ref _open, rules.OpenSea, _aboard.Of(sea.Place(under, height + Lift)), Open);

        _looked += dt * rules.CrestLooks;
        if (_looked < 1f) return;
        _looked = 0f;
        if (sea.Planet.Get<OceanComponent>().WindSpeed < rules.CrestWind) return;
        var (ahead, aside) = Level(under);
        double angle = _random.NextDouble() * Math.Tau, far = Math.Sqrt(_random.NextDouble()) * rules.CrestReach;
        var way = sea.Along(under, ahead * Math.Cos(angle) + aside * Math.Sin(angle), far);
        depth = sea.Depth(way);
        if (depth <= 1f) return;
        height = sea.Height(way, depth);
        if (height < half * rules.CrestsAt) return;
        Crests++;
        _sound.PlayAt(_aboard.Of(sea.Place(way, height + Lift)), rules.Crest, loud * MathF.Min(height / half - rules.CrestsAt + 0.5f, 1f));
    }

    /// <summary>Finds the nearest places around where the water is just deep enough for a wave to break.</summary>
    private void Look(in SeaShape sea, WaterSoundsPrototype rules, in Vector3D<double> ear, in Vector3D<double> under, float waves)
    {
        float breaks = MathF.Max(waves * rules.BreakDepth, rules.LeastDepth);
        var (ahead, aside) = Level(under);
        var found = new List<(int Way, double Far, Vector3D<double> At)>();
        bool deep = sea.Depth(under) > breaks;
        for (int i = 0; i < rules.SurfWays; i++)
        {
            double angle = i * Math.Tau / rules.SurfWays, from = 0;
            var along = ahead * Math.Cos(angle) + aside * Math.Sin(angle);
            for (double step = FirstStep, to = step; from < rules.SurfReach; step *= Longer, to += step)
            {
                if (sea.Depth(sea.Along(under, along, to)) > breaks == deep) { from = to; continue; }
                for (int n = 0; n < Halvings; n++)
                {
                    double middle = (from + to) / 2;
                    if (sea.Depth(sea.Along(under, along, middle)) > breaks == deep) from = middle; else to = middle;
                }
                found.Add((i, to, sea.Along(under, along, to)));
                break;
            }
        }
        var nearest = found.OrderBy(f => f.Far).Take(rules.SurfPlaces).ToList();
        foreach (int gone in _shores.Keys.Where(k => !nearest.Exists(n => n.Way == k)).ToList())
        {
            Silence(ref _shores[gone].Sound);
            _shores.Remove(gone);
        }
        foreach (var (way, _, at) in nearest)
        {
            if (!_shores.TryGetValue(way, out var shore)) _shores[way] = shore = new Shore();
            (shore.Way, shore.Place) = (at, sea.Place(at, Lift));
            shore.Far = (shore.Place - ear).Length;
        }
    }

    /// <summary>Two directions square to a way from the middle of a planet and to each other.</summary>
    private static (Vector3D<double> Ahead, Vector3D<double> Aside) Level(in Vector3D<double> way)
    {
        var ahead = Vector3D.Normalize(Vector3D.Cross(way, Math.Abs(way.Y) < 0.9 ? Vector3D<double>.UnitY : Vector3D<double>.UnitX));
        return (ahead, Vector3D.Cross(way, ahead));
    }

    private void Loop(ref ActiveSound? playing, ProtoId<SoundPrototype> sound, in Vector3D<double> at, float level)
    {
        if (playing != null && !_sound.IsPlaying(playing)) playing = null;
        if (level <= 0f) { Silence(ref playing); return; }
        playing ??= _sound.PlayAt(at, sound, level: level);
        if (playing != null) (playing.Position, playing.Level) = (at, level);
    }

    private void Silence(ref ActiveSound? playing)
    {
        if (playing != null) _sound.Stop(playing, Fade);
        playing = null;
    }
}
