using Arch.Core.Extensions;
using Asswipe.Client.Systems.Audio;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Audio;
using Asswipe.Shared.Systems.Cars;
using Asswipe.Shared.Systems.Space;

namespace Asswipe.Client.Systems.Cars;

/// <summary>The sound of running engines, as fast as they turn and louder with the gas down. PostPhysics / 49: before SoundSystem.</summary>
public sealed class CarEngineSoundSystem : EntitySystem
{
    [Dependency] private SoundSystem _sound = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private CarTankSystem _tanks = default!;

    private static readonly QueryDescription Cars = new QueryDescription().WithAll<CarComponent, ShipComponent, SpaceComponent>();

    private readonly Dictionary<Entity, ActiveSound> _playing = new();
    private readonly HashSet<Entity> _heard = [];

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 49;

    public override void Update(float deltaTime)
    {
        _heard.Clear();
        int here = _spaces.SlotAt(_sound.Listener);
        Core.World.Query(in Cars, (Entity e, ref CarComponent car, ref SpaceComponent space) =>
        {
            if (car.Revs > 0f && Hear(e, car, space.Slot, here)) _heard.Add(e);
        });
        foreach (var (e, sound) in _playing)
        {
            if (_heard.Contains(e)) continue;
            _sound.Stop(sound);
            _playing.Remove(e);
        }
    }

    private bool Hear(Entity e, in CarComponent car, int slot, int here)
    {
        if (!_ships.Between(slot, here, out var pose)) return false;
        var rules = _tanks.Rules;
        var at = pose.Of(_spaces.Map.Middle(slot));
        float rate = car.Revs / rules.SoundRevs, level = float.Lerp(rules.SoundIdle, 1f, car.Gas);
        if (_playing.TryGetValue(e, out var sound) && (!_sound.IsPlaying(sound) || sound.ThroughSolid != (here == slot)))
        {
            _sound.Stop(sound);
            _playing.Remove(e);
            sound = null;
        }
        if (sound == null)
        {
            if (Proto.TryIndex<SoundPrototype>(rules.Sound.Id!) is not { } made || _sound.PlayRevving(at, made, rate, level, here == slot) is not { } started) return false;
            _playing[e] = sound = started;
        }
        (sound.Position, sound.Level) = (at, level);
        sound.Rate!.Rate = rate;
        return true;
    }
}
