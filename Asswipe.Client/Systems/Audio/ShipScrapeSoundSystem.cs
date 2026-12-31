using Asswipe.Engine.Extensions;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Space;
using Asswipe.Shared.Prototypes.Audio;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Audio;

/// <summary>
/// The grinding of a hull that slides along something, one going sound for each ship, louder the faster it goes. Heard as
/// <see cref="ShipHearingSystem"/> says: outside as what it slides along, aboard as the hull.
///
/// PostPhysics / 49: after ShipScrapeSystem, before SoundSystem.
/// </summary>
public sealed class ShipScrapeSoundSystem : EntitySystem
{
    [Dependency] private SoundSystem _sound = default!;
    [Dependency] private ShipHearingSystem _hearing = default!;
    [Dependency] private AcousticSurfaceSystem _surfaces = default!;
    [Dependency] private ImpactRulesSystem _impacts = default!;
    [Dependency] private ShipSystem _ships = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 49;

    /// <summary>What is heard of one ship.</summary>
    public sealed class Scrape
    {
        public ProtoId<SoundPrototype> Sound { get; internal set; }
        public bool Aboard { get; internal set; }
        /// <summary>How loud it is, 0..1, on its way to what the speed asks for.</summary>
        public float Level { get; internal set; }
        internal float Wanted, Age;
        internal Vector3D<double> At, Moves;
        internal ActiveSound? Playing;
    }

    private readonly Dictionary<int, Scrape> _scrapes = [];

    /// <summary>The ships that scrape now, by their space.</summary>
    public IReadOnlyDictionary<int, Scrape> Scrapes => _scrapes;

    [Event]
    public void OnScrape(Entity ship, ref ShipScrapeEvent ev)
    {
        var rules = _impacts.Rules;
        var (aboard, at) = _hearing.Hear(ev.Slot, ev.Around, ev.Point, ev.Surface);
        var own = _surfaces.MaterialOf(ev.Surface).Scrape;
        var sound = aboard ? rules.ScrapeAboard : own.IsValid ? own : rules.ScrapeOutside;
        if (!_scrapes.TryGetValue(ev.Slot, out var scrape)) _scrapes[ev.Slot] = scrape = new Scrape();
        if (scrape.Sound != sound || scrape.Aboard != aboard)
        {
            // Another surface, or the listener went aboard: the one fades out while the other comes up.
            Silence(scrape);
            (scrape.Sound, scrape.Aboard, scrape.Level) = (sound, aboard, 0f);
        }
        (scrape.At, scrape.Moves) = (at, aboard ? default : ev.Along.ToDouble());
        (scrape.Wanted, scrape.Age) = (rules.ScrapeLevel(ev.Along.Length()), 0f);
    }

    public override void Update(float deltaTime)
    {
        var rules = _impacts.Rules;
        foreach (var (slot, scrape) in _scrapes)
        {
            scrape.Age += deltaTime;
            // Nothing new of it for a while: it stopped, or came off.
            if (scrape.Age > rules.ScrapeLook * 2f) scrape.Wanted = 0f;
            scrape.Level += (scrape.Wanted - scrape.Level) * (1f - MathF.Exp(-deltaTime / MathF.Max(rules.ScrapeSmooth, 1e-3f)));
            if (scrape.Wanted <= 0f && scrape.Level < rules.Silent)
            {
                Silence(scrape);
                _scrapes.Remove(slot);
                continue;
            }
            // Between two looks it goes on with the ship.
            if (scrape.Wanted > 0f) scrape.At += scrape.Moves * deltaTime;
            if (scrape.Playing != null && !_sound.IsPlaying(scrape.Playing)) scrape.Playing = null;
            scrape.Playing ??= _sound.PlayAt(scrape.At, scrape.Sound, pitch: rules.ShipPitch(_ships.HullOf(slot)?.Volume ?? rules.ShipFullSize), level: scrape.Level, throughSolid: scrape.Aboard);
            if (scrape.Playing != null) (scrape.Playing.Position, scrape.Playing.Level) = (scrape.At, scrape.Level);
        }
    }

    private void Silence(Scrape scrape)
    {
        if (scrape.Playing != null) _sound.Stop(scrape.Playing);
        scrape.Playing = null;
    }
}
