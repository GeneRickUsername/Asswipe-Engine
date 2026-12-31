using Arch.Core.Extensions;
using Asswipe.Client.Systems.Audio;
using Asswipe.Client.Systems.UI;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Cars;
using Asswipe.Shared.Systems.Space;

namespace Asswipe.Client.Systems.Cars;

/// <summary>Tells of bolts that bend and break, with a sound and what integrity is left: whenever something bolted to a car is worse off than before. PostPhysics / 49: before SoundSystem.</summary>
public sealed class BoltSoundSystem : EntitySystem
{
    [Dependency] private DamageNumberSystem _numbers = default!;
    [Dependency] private SoundSystem _sound = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private CarTankSystem _tanks = default!;

    private static readonly QueryDescription Bolted = new QueryDescription().WithAll<BoltedComponent, TransformComponent>();
    /// <summary>Less harm than this makes no sound of its own, but adds up.</summary>
    private const float Least = 0.03f;

    private readonly Dictionary<Entity, float> _heard = new();
    private readonly List<Entity> _worse = [], _better = [];

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 49;

    public override void Update(float deltaTime)
    {
        _worse.Clear();
        _better.Clear();
        Core.World.Query(in Bolted, (Entity e, ref BoltedComponent bolts) =>
        {
            // What was harmed before anyone here saw it is no news.
            if (!_heard.TryGetValue(e, out float before)) _heard[e] = bolts.Integrity;
            else if (bolts.Integrity <= before - Least || bolts.Broken && before > 0f) _worse.Add(e);
            else if (bolts.Integrity > before) _better.Add(e);
        });
        foreach (var e in _worse) Play(e);
        foreach (var e in _better) Show(e);
        foreach (var gone in _heard.Keys) if (!gone.IsAlive()) _heard.Remove(gone);
    }

    /// <summary>Mended.</summary>
    private void Show(Entity e)
    {
        _heard[e] = e.Get<BoltedComponent>().Integrity;
        if (_ships.Between(_spaces.SlotOf(e), _spaces.SlotAt(_sound.Listener), out var pose)) _numbers.PopIntegrity(e, pose.Of(e.Get<TransformComponent>().Position), _heard[e]);
    }

    private void Play(Entity e)
    {
        var bolts = e.Get<BoltedComponent>();
        float harm = _heard[e] - bolts.Integrity;
        _heard[e] = bolts.Integrity;
        int here = _spaces.SlotAt(_sound.Listener), slot = _spaces.SlotOf(e);
        if (!_ships.Between(slot, here, out var pose)) return;
        var at = pose.Of(e.Get<TransformComponent>().Position);
        _numbers.PopIntegrity(e, at, bolts.Integrity);
        _sound.PlayAt(at, bolts.Broken ? _tanks.Rules.BoltBreaks : _tanks.Rules.BoltBends, bolts.Broken ? 1f : MathF.Min(1f, 0.4f + harm), throughSolid: here == slot);
    }
}
