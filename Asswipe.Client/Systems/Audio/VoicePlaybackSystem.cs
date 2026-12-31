using Asswipe.Engine.Extensions;
using Silk.NET.Maths;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Audio.Voice;
using Asswipe.Client.Services;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Audio;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Prototypes.Audio;

namespace Asswipe.Client.Systems.Audio;

/// <summary>
/// Plays the other players' voices, as sounds like any other: they echo, reverberate and are muffled by walls. A voice comes
/// from the <see cref="SpeakerComponent"/> set to the body it belongs to, which is on that body's camera.
/// The server only sends the ones this player may hear.
/// </summary>
public sealed class VoicePlaybackSystem : EntitySystem
{
    [Dependency] private SoundSystem _sound = default!;
    [Dependency] private ClientNetworkManager _network = default!;
    [Dependency] private NetworkEntityRegistry _entities = default!;

    /// <summary>The speaker id of this player's own voice (the echo test).</summary>
    public const int Self = -1;
    /// <summary>Seconds after which a silent speaker is forgotten.</summary>
    private const double Forget = 10;

    private static readonly QueryDescription Outlets = new QueryDescription().WithAll<SpeakerComponent, TransformComponent>();

    private sealed class Speaker
    {
        public required VoiceStream Stream { get; init; }
        public ActiveSound? Sound;
        public uint Body;
        public uint CachedBody;
        public Entity CachedFollow;
        public Vector3 CachedOffset;
        public Vector3D<double> Position;
        public double HeardAt;
        public required SoundPrototype As { get; init; }
    }

    private readonly List<(int Id, float Comm)> _expired = new();

    /// <summary>One may be heard as they are and through a comm unit at the same time.</summary>
    private readonly Dictionary<(int Id, float Comm), Speaker> _speakers = new();
    private VoiceChatPrototype? _tuning;
    private double _time;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 49; // just before SoundSystem moves the sounds

    public VoiceChatPrototype Tuning => _tuning ??= Proto.TryIndex<VoiceChatPrototype>(VoiceChatPrototype.DefaultId) ?? new VoiceChatPrototype();
    /// <summary>How many have been heard in the last seconds (console).</summary>
    public int Speakers => _speakers.Count;

    public override void RegisterSystem()
    {
        Core.NetworkMessageManager.Subscribe<HeardVoiceMessage>((_, m) =>
            Hear(m.Speaker, m.BodyNetId, m.Position, m.Sequence, new VoiceFrame(m.Data, m.Last), m.Comm, m.Wet));
        _network.Disconnected += _ =>
        {
            foreach (var s in _speakers.Values)
                if (s.Sound != null) _sound.Stop(s.Sound, 0.05f);
            _speakers.Clear();
        };
    }

    /// <param name="body">The net id of the body it comes from, or of what holds the comm unit, or 0 for just a place.</param>
    /// <param name="comm">How far (m) the comm unit it comes from carries. 0 without one.</param>
    /// <param name="wet">The mouth is under water, which is heard over a comm unit too.</param>
    public void Hear(int speaker, uint body, Vector3D<double> position, ushort sequence, VoiceFrame frame, float comm = 0f, bool wet = false)
    {
        if (!_speakers.TryGetValue((speaker, comm), out var s)) _speakers[(speaker, comm)] = s = new Speaker { Stream = new VoiceStream(Tuning), As = Voice(comm) };
        s.Body = body;
        s.Position = position;
        s.HeardAt = _time;
        s.Stream.Wet = wet;
        s.Stream.Push(sequence, frame);
    }

    public override void Update(float deltaTime)
    {
        _time += deltaTime;
        _expired.Clear();
        foreach (var (id, speaker) in _speakers)
        {
            if (_time - speaker.HeardAt > Forget)
            {
                if (speaker.Sound != null) _sound.Stop(speaker.Sound, 0.1f);
                _expired.Add(id);
                continue;
            }
            var (follow, offset, position) = Source(speaker);
            if (speaker.Sound is { } sound && !speaker.Stream.Finished && _sound.IsPlaying(sound))
            {
                sound.Follow = follow;
                sound.Offset = offset;
                sound.Position = position;
                continue;
            }
            if (!speaker.Stream.HasFrames) continue;
            speaker.Stream.Resume();
            speaker.Sound = _sound.PlayStream(speaker.Stream, speaker.As, position, follow, offset);
        }
        foreach (var id in _expired) _speakers.Remove(id);
    }

    private SoundPrototype Voice(float comm) => new()
    {
        ID = "Voice", Loop = true, Volume = Tuning.Volume, Priority = Tuning.Priority,
        ReferenceDistance = Tuning.ReferenceDistance, MaxDistance = comm > 0f ? comm : Tuning.MaxDistance,
    };

    /// <summary>What the voice moves with, where on it, and where that is now (cached per speaker to avoid per-frame ECS queries).</summary>
    private (Entity Follow, Vector3 Offset, Vector3D<double> Position) Source(Speaker speaker)
    {
        if (speaker.Body == 0) return (Entity.Null, Vector3.Zero, speaker.Position);
        if (speaker.CachedBody == speaker.Body && SkeletonHierarchy.IsAlive(speaker.CachedFollow) && speaker.CachedFollow.Has<TransformComponent>())
            return (speaker.CachedFollow, speaker.CachedOffset, SoundSystem.PositionOf(speaker.CachedFollow) + speaker.CachedOffset.ToDouble());

        var above = Vector3.UnitY * Tuning.BonelessHeight;
        if (!_entities.TryGetEntity(new NetEntity(speaker.Body), out var body) || !SkeletonHierarchy.IsAlive(body) || !body.Has<TransformComponent>())
            return (Entity.Null, Vector3.Zero, speaker.Position + above.ToDouble());

        speaker.CachedBody = speaker.Body;
        if (OutletOf(Core.World, body) is var outlet && outlet != Entity.Null)
        {
            speaker.CachedFollow = outlet;
            speaker.CachedOffset = Vector3.Zero;
            return (outlet, Vector3.Zero, SoundSystem.PositionOf(outlet));
        }
        // Possessed things without a camera of their own.
        if (SkeletonHierarchy.BoneMap(body).TryGetValue(Tuning.MouthBone, out var head) && SkeletonHierarchy.IsAlive(head) && head.Has<TransformComponent>())
        {
            speaker.CachedFollow = head;
            speaker.CachedOffset = Vector3.Zero;
            return (head, Vector3.Zero, SoundSystem.PositionOf(head));
        }
        speaker.CachedFollow = body;
        speaker.CachedOffset = above;
        return (body, above, SoundSystem.PositionOf(body) + above.ToDouble());
    }

    /// <summary>The speaker a body's voice comes out of, or <see cref="Entity.Null"/>.</summary>
    public static Entity OutletOf(World world, Entity body)
    {
        var found = Entity.Null;
        world.Query(in Outlets, (Entity e, ref SpeakerComponent speaker) =>
        {
            if (speaker.Voice == body) found = e;
        });
        return found;
    }
}
