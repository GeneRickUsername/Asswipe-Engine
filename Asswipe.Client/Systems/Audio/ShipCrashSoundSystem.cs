using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Space;
using Asswipe.Shared.Prototypes.Audio;
using Asswipe.Shared.Systems.Space;

namespace Asswipe.Client.Systems.Audio;

/// <summary>Ships that crash, heard as <see cref="ShipHearingSystem"/> says.</summary>
public sealed class ShipCrashSoundSystem : EntitySystem
{
    [Dependency] private SoundSystem _sound = default!;
    [Dependency] private ShipHearingSystem _hearing = default!;
    [Dependency] private AcousticSurfaceSystem _surfaces = default!;
    [Dependency] private ImpactRulesSystem _impacts = default!;
    [Dependency] private ShipSystem _ships = default!;

    /// <summary>How the last crash was heard (tests).</summary>
    public (float Speed, bool Aboard, ShipCrashSound? Sound) Last { get; private set; }

    [Event]
    public void OnCrash(Entity ship, ref ShipCrashEvent ev)
    {
        var rules = _impacts.Rules;
        var sound = rules.ShipSound(ev.Speed);
        if (sound == null) return;
        float volume = rules.ShipVolume(ev.Speed), pitch = rules.ShipPitch(_ships.HullOf(ev.Slot)?.Volume ?? rules.ShipFullSize);
        var (aboard, at) = _hearing.Hear(ev.Slot, ev.Around, ev.Point, ev.Surface);
        Last = (ev.Speed, aboard, sound);
        _sound.PlayAt(at, aboard ? sound.Aboard : sound.Outside, volume, pitch, throughSolid: aboard);
        // What it hit answers too: rock cracks, metal rings.
        if (!aboard) _sound.PlayAt(at, _surfaces.MaterialOf(ev.Surface).Knock, volume, rules.StruckPitch);
    }
}
