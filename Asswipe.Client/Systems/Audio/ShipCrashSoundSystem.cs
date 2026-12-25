using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Space;
using Asswipe.Shared.Prototypes.Audio;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Audio;

/// <summary>
/// Ships that crash. Outside, the air carries it from where they hit, so in space there is nothing to hear. Aboard either one the
/// hull itself carries it, air or not, and the wall nearest to the crash is what one hears.
/// </summary>
public sealed class ShipCrashSoundSystem : EntitySystem
{
    [Dependency] private SoundSystem _sound = default!;
    [Dependency] private SoundAirSystem _air = default!;
    [Dependency] private AcousticSurfaceSystem _surfaces = default!;
    [Dependency] private ImpactRulesSystem _impacts = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private SpaceSystem _spaces = default!;

    /// <summary>How the last crash was heard (tests).</summary>
    public (float Speed, bool Aboard, ShipCrashSound? Sound) Last { get; private set; }

    [Event]
    public void OnCrash(Entity ship, ref ShipCrashEvent ev)
    {
        var rules = _impacts.Rules;
        var sound = rules.ShipSound(ev.Speed);
        if (sound == null) return;
        float volume = rules.ShipVolume(ev.Speed), pitch = rules.ShipPitch(_ships.HullOf(ev.Slot)?.Volume ?? rules.ShipFullSize);
        int here = _spaces.SlotAt(_sound.Listener);
        int struck = SkeletonHierarchy.IsAlive(ev.Surface) ? _spaces.SlotOf(ev.Surface) : ev.Around;
        // Whoever is on what was hit, without the air that would bring the sound, has it from the ground or wall all the same.
        bool aboard = here == ev.Slot || here == struck && (struck != ev.Around || _air.Share(ev.Point) <= 0f && (ev.Point - _sound.Listener).Length < rules.StruckReach);
        Last = (ev.Speed, aboard, sound);

        if (aboard)
        {
            if (_ships.Between(ev.Around, here, out var pose)) _sound.PlayAt(Wall(pose.Of(ev.Point)), sound.Aboard, volume, pitch, throughSolid: true);
            return;
        }
        _sound.PlayAt(ev.Point, sound.Outside, volume, pitch);
        // What it hit answers too: rock cracks, metal rings.
        _sound.PlayAt(ev.Point, _surfaces.MaterialOf(ev.Surface).Knock, volume, rules.StruckPitch);
    }

    /// <summary>Where a crash comes into the room: at the first wall on the way to it.</summary>
    private Vector3D<double> Wall(in Vector3D<double> crash)
    {
        Vector3 way = (crash - _sound.Listener).ToFloat();
        float far = way.Length();
        if (far < 1e-3f || !_surfaces.Trace(_sound.Listener, way / far, far, out var wall)) return crash;
        return _sound.Listener + (way / far * MathF.Max(0f, wall.Distance - _impacts.Rules.WallInset)).ToDouble();
    }
}
