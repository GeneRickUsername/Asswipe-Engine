using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Audio;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Audio;

namespace Asswipe.Client.Systems.Audio;

/// <summary>Keeps every enabled <see cref="SoundEmitterComponent"/> in earshot playing, and stops the rest. PostPhysics / 51, once the listener has moved.</summary>
public sealed class SoundEmitterSystem : EntitySystem
{
    [Dependency] private SoundSystem _sound = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 51;

    private static readonly QueryDescription Emitters = new QueryDescription().WithAll<SoundEmitterComponent, TransformComponent>();
    private readonly Dictionary<Entity, (ActiveSound Sound, SoundEmitterComponent Settings)> _playing = new();
    private readonly List<Entity> _scratch = new();

    public override void Update(float deltaTime)
    {
        if (!_sound.Running) return;
        _scratch.Clear();
        _scratch.AddRange(_playing.Keys);
        foreach (var e in _scratch)
        {
            var (sound, settings) = _playing[e];
            bool keep = SkeletonHierarchy.IsAlive(e) && e.Has<SoundEmitterComponent>() && e.Get<SoundEmitterComponent>().Equals(settings)
                && _sound.InRange(sound.Position, sound.Sound);
            if (keep && _sound.IsPlaying(sound)) continue;
            if (!keep) _sound.Stop(sound);
            _playing.Remove(e);
        }

        _scratch.Clear();
        Core.World.Query(in Emitters, (Entity e, ref SoundEmitterComponent emitter) =>
        {
            if (emitter.Enabled && emitter.Sound.IsValid && !_playing.ContainsKey(e)) _scratch.Add(e);
        });
        foreach (var e in _scratch)
        {
            var emitter = e.Get<SoundEmitterComponent>();
            if (Proto.TryIndex<SoundPrototype>(emitter.Sound.Id!) is not { Loop: true }) continue;
            if (_sound.PlayOn(e, emitter.Sound, emitter.Volume, emitter.Pitch, Vector3.UnitY * emitter.Height) is { } sound) _playing[e] = (sound, emitter);
        }
    }
}
