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

    /// <summary>Fixed coastline cell size (m) so surf voices stay pinned to real beach spots instead of sliding with the player.</summary>
    private const double ShoreCellMeters = 28.0;
    /// <summary>Maximum distance (m) from a shoreline at which surf/breakers remain audible.</summary>
    private const float MaxSurfHearDistance = 95f;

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

        // Measure shoreline distance falloff both inland AND offshore so surf stays localized to real beaches.
        float depth = sea.Depth(under);
        float reach = MathF.Min(MaxSurfHearDistance, Math.Max(1f, rules.CrestReach));
        foreach (var shore in _shores.Values)
        {
            float dist = (float)(shore.Place - ear).Length;
            shore.Far = dist;
            float gain = Math.Clamp(1f - dist / reach, 0f, 1f);
            gain *= gain; // smooth inverse-square rolloff away from the beach
            float crest = shore.Swell.Step(rules, sea.Height(shore.Way, rules.SwellDepth) / half, deltaTime);
            shore.Level = gain > 0.01f ? shore.Swell.Level * loud * gain : 0f;
            Loop(ref shore.Sound, rules.Surf, _aboard.Of(shore.Place), shore.Level);
            if (crest <= 0f || gain <= 0.03f) continue;
            shore.Broke++;
            _sound.PlayAt(_aboard.Of(shore.Place), rules.Breaker, loud * gain * MathF.Min(crest, 1.5f), lightAcoustics: true);
        }
        OpenSea(sea, rules, ear, under, depth, loud, half, deltaTime);
    }

    private void OpenSea(in SeaShape sea, WaterSoundsPrototype rules, in Vector3D<double> ear, in Vector3D<double> under, float depth, float loud, float half, float dt)
    {
        float height = depth > 0f ? sea.Height(under, depth) : 0f;
        _under.Step(rules, height / half, dt);
        // Gentle open-water ambience ONLY when actually near the surface over deep open water (> 4 m deep, < 18 m altitude).
        var surfaceAt = sea.Place(under, height + Lift);
        float altitude = (float)(ear - surfaceAt).Length;
        float altFade = 1f - Math.Clamp((altitude - 4f) / 14f, 0f, 1f);
        float deepFade = Math.Clamp((depth - 3.5f) / MathF.Max(2f, rules.SwellDepth), 0f, 1f);
        Open = depth > 3.5f && altFade > 0.01f ? _under.Level * loud * deepFade * altFade * 0.28f : 0f;
        Loop(ref _open, rules.OpenSea, _aboard.Of(surfaceAt), Open);

        _looked += dt * rules.CrestLooks;
        if (_looked < 1f) return;
        _looked = 0f;
        if (depth <= 1f || altFade <= 0.05f || sea.Planet.Get<OceanComponent>().WindSpeed < rules.CrestWind) return;
        var (ahead, aside) = Level(under);
        double angle = _random.NextDouble() * Math.Tau, far = Math.Sqrt(_random.NextDouble()) * rules.CrestReach;
        var way = sea.Along(under, ahead * Math.Cos(angle) + aside * Math.Sin(angle), far);
        depth = sea.Depth(way);
        if (depth <= 1f) return;
        height = sea.Height(way, depth);
        if (height < half * rules.CrestsAt) return;
        Crests++;
        _sound.PlayAt(_aboard.Of(sea.Place(way, height + Lift)), rules.Crest, loud * altFade * MathF.Min(height / half - rules.CrestsAt + 0.5f, 1f), lightAcoustics: true);
    }

    /// <summary>Finds the nearest places around where the water is just deep enough for a wave to break, pinned to fixed world-space beach cells.</summary>
    private void Look(in SeaShape sea, WaterSoundsPrototype rules, in Vector3D<double> ear, in Vector3D<double> under, float waves)
    {
        float breaks = MathF.Max(waves * rules.BreakDepth, rules.LeastDepth);
        float searchReach = MathF.Min(rules.SurfReach, MaxSurfHearDistance + 15f);
        var (ahead, aside) = Level(under);
        var found = new Dictionary<int, (double Far, Vector3D<double> At, Vector3D<double> Place)>();
        bool deep = sea.Depth(under) > breaks;
        for (int i = 0; i < rules.SurfWays; i++)
        {
            double angle = i * Math.Tau / rules.SurfWays, from = 0;
            var along = ahead * Math.Cos(angle) + aside * Math.Sin(angle);
            int guard = 0;
            for (double step = FirstStep, to = step; from < searchReach && ++guard <= 32; step *= Longer, to = from + step)
            {
                to = Math.Min(to, searchReach);
                if (sea.Depth(sea.Along(under, along, to)) > breaks == deep) { from = to; continue; }
                for (int n = 0; n < Halvings; n++)
                {
                    double middle = (from + to) / 2;
                    if (sea.Depth(sea.Along(under, along, middle)) > breaks == deep) from = middle; else to = middle;
                }
                // Verify this crossing actually reaches dry land rather than a submerged mid-ocean shoal.
                double pastDist = Math.Min(searchReach, to + 12.0);
                var past = sea.Along(under, along, pastDist);
                if (deep && sea.Depth(past) > 0.15f)
                {
                    // Skip past the entire shoal (never shrink back into Zeno's paradox at searchReach).
                    if (pastDist >= searchReach) break;
                    from = pastDist;
                    continue;
                }
                var at = sea.Along(under, along, to);
                var place = sea.Place(at, Lift);
                int cellKey = ShoreCellKey(place);
                double dist = (place - ear).Length;
                if (!found.TryGetValue(cellKey, out var existing) || dist < existing.Far)
                    found[cellKey] = (dist, at, place);
                break;
            }
        }
        var nearest = found.OrderBy(kv => kv.Value.Far).Take(rules.SurfPlaces).ToList();
        var keep = new HashSet<int>(nearest.Select(kv => kv.Key));
        foreach (int gone in _shores.Keys.Where(k => !keep.Contains(k)).ToList())
        {
            Silence(ref _shores[gone].Sound);
            _shores.Remove(gone);
        }
        foreach (var (cellKey, item) in nearest)
        {
            // Keep existing beach anchors fixed at their original world coordinate so surf never slides with the player!
            if (!_shores.TryGetValue(cellKey, out var shore))
            {
                _shores[cellKey] = shore = new Shore { Way = item.At, Place = item.Place };
            }
            shore.Far = (shore.Place - ear).Length;
        }
    }

    private static int ShoreCellKey(in Vector3D<double> place)
    {
        int cx = (int)Math.Floor(place.X / ShoreCellMeters);
        int cy = (int)Math.Floor(place.Y / ShoreCellMeters);
        int cz = (int)Math.Floor(place.Z / ShoreCellMeters);
        return HashCode.Combine(cx, cy, cz);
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
        playing ??= _sound.PlayAt(at, sound, level: level, lightAcoustics: true);
        if (playing != null) (playing.Position, playing.Level) = (at, level);
    }

    private void Silence(ref ActiveSound? playing)
    {
        if (playing != null) _sound.Stop(playing, Fade);
        playing = null;
    }
}
