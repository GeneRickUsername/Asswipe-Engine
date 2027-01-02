using System.Diagnostics;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Audio;
using Asswipe.Client.Audio.Acoustics;
using Asswipe.Client.Audio.Mixing;
using Asswipe.Client.Audio.Synth;
using Asswipe.Client.Systems.Body;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Audio;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes.Audio;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Data.Wormholes;
using Asswipe.Shared.Systems.Wormholes;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Audio;

/// <summary>
/// Plays sounds in the world. The camera is the listener: a fan of rays bounces around it (<see cref="ListenerFan"/>), each
/// playing sound is matched against those bounces a few times a second (<see cref="AcousticSolver"/>), and the paths found go
/// to the mixer. The rays are shared out over a few CPU cores (<see cref="RayWorkers"/>) and done before the frame goes on.
/// Shared code plays a sound by raising <see cref="PlaySoundEvent"/> on an entity or sending
/// <see cref="PlaySoundAtEvent"/>.
///
/// PostPhysics / 50: after this frame's movement, poses and camera.
/// </summary>
public sealed class SoundSystem : EntitySystem, IDisposable
{
    [Dependency] private AcousticSurfaceSystem _scene = default!;
    [Dependency] private CameraSystem _camera = default!;
    [Dependency] private AudioSettingsSystem _options = default!;
    [Dependency] private WormholeSystem _wormholes = default!;
    [Dependency] private SoundAirSystem _air = default!;
    [Dependency] private SoundWaterSystem _water = default!;
    [Dependency] private PlayerSensesSystem _senses = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 50;

    /// <summary>Share of a sound's range over which it fades to nothing at the far end.</summary>
    private const float RangeFade = 0.2f;
    /// <summary>Metres within which two of the same sound count as one spot (<see cref="SoundPrototype.MinInterval"/>).</summary>
    private const float SameSpot = 1f;
    /// <summary>Weight of the newest frame in <see cref="RayMilliseconds"/>.</summary>
    private const double TimeBlend = 0.05;
    /// <summary>Acoustic LOD budget: at most this many nearest/highest-priority voices within <see cref="FullAcousticMaxDistSq"/> get full multi-bounce solves (300-player scale).</summary>
    private const int FullAcousticVoiceBudget = 12;
    private const double FullAcousticMaxDistSq = 35.0 * 35.0;
    private const double FanInterval = 1.0 / 12.0;
    private const double FanMoveThresholdSq = 0.36; // 0.6 m movement threshold instead of 10 cm

    private AcousticsPrototype _settings = default!;
    private ListenerFan _fan = default!;
    /// <summary>One for each sound solved in a frame, so they can be solved at the same time.</summary>
    private AcousticSolver[] _solvers = default!;
    private Action<int> _solveJob = default!;
    /// <summary>Which of the playing sounds each solver has this frame.</summary>
    private int[] _due = default!;
    private SoundFactory _factory = default!;
    private AudioOutput? _output;
    private string _device = string.Empty;
    private readonly EarMix _mix = new();
    private readonly List<ActiveSound> _active = new();
    private Vector3D<double> _listener;
    private Vector3 _forward = -Vector3.UnitZ, _right = Vector3.UnitX;
    private double _time;
    private double _fanDue;
    private Vector3D<double> _fanPosition;
    public int PlayingCount => _active.Count;
    public int PathsUpdated { get; private set; }
    private int _next;

    public AudioMixer Mixer { get; private set; } = default!;
    public ListenerFan Fan => _fan;
    public RayWorkers Workers { get; private set; } = default!;
    /// <summary>What a frame's sound rays have lately held the main thread up for. New sounds' first rays aren't in it.</summary>
    public double RayMilliseconds { get; private set; }
    public IReadOnlyList<ActiveSound> Active => _active;
    /// <summary>Where the listener is and looks; the world's origin until there has been a camera.</summary>
    public Vector3D<double> Listener => _listener;
    /// <summary>What <see cref="Fan"/> and the sounds' paths are measured from.</summary>
    public Vector3D<double> Origin => _scene.Origin;
    public Vector3 Forward => _forward;
    /// <summary>A sound device is open.</summary>
    public bool Running => _output?.Running == true;

    public override void RegisterSystem()
    {
        _settings = _scene.Settings;
        _fan = new ListenerFan(_settings);
        _solvers = new AcousticSolver[Math.Max(1, _settings.SolvesPerFrame)];
        for (int i = 0; i < _solvers.Length; i++) _solvers[i] = new AcousticSolver(_settings);
        _due = new int[_solvers.Length];
        _solveJob = i => Solve(_solvers[i], _active[_due[i]]);
        Workers = new RayWorkers(_settings.RayThreads);
        Mixer = new AudioMixer(_settings.MaxVoices);
        var clips = new ClipLibrary(LogWarning);
        clips.Preload(Proto.EnumeratePrototypes<SoundPrototype>().SelectMany(s => s.Layers).OfType<FileLayer>().SelectMany(l => l.Files));
        _factory = new SoundFactory(clips);
        ApplyOptions();
    }

    // ------------------------------------------------------------------ playing

    [Event]
    public void OnPlay(Entity uid, ref PlaySoundEvent ev) => PlayOn(uid, ev.Sound, ev.Volume, ev.Pitch);

    [Event]
    public void OnPlayAt(ref PlaySoundAtEvent ev) => PlayAt(ev.Position, ev.Sound, ev.Volume, ev.Pitch);

    /// <summary>Plays a sound that stays where it was made. Null when it can't be heard, or there is nothing to play it on.</summary>
    /// <param name="throughSolid">The listener's own ship or ground carries it, so it needs no air.</param>
    public ActiveSound? PlayAt(Vector3D<double> position, ProtoId<SoundPrototype> sound, float volume = 1f, float pitch = 1f, float level = 1f, bool throughSolid = false, bool lightAcoustics = false) =>
        Play(sound, position, Entity.Null, Vector3.Zero, volume, pitch, level, throughSolid, lightAcoustics);

    /// <summary>Plays a sound whose speed can be changed while it goes on (<see cref="ActiveSound.Rate"/>).</summary>
    public ActiveSound? PlayRevving(Vector3D<double> position, SoundPrototype sound, float rate, float level, bool throughSolid)
    {
        if (!Running || !InRange(position, sound) || _factory.Build(sound) is not { } generator) return null;
        return Start(new RateGenerator(generator) { Rate = rate }, sound, position, Entity.Null, Vector3.Zero, 1f, level: level, throughSolid: throughSolid);
    }

    /// <summary>Plays a sound in front of the camera (console).</summary>
    public bool PlayAhead(float metres, ProtoId<SoundPrototype> sound) =>
        Play(sound, _listener + (_forward * metres).ToDouble(), Entity.Null, Vector3.Zero, 1f, 1f) != null;

    /// <summary>Plays a sound that moves with an entity.</summary>
    public ActiveSound? PlayOn(Entity entity, ProtoId<SoundPrototype> sound, float volume = 1f, float pitch = 1f, Vector3 offset = default) =>
        SkeletonHierarchy.IsAlive(entity) && entity.Has<TransformComponent>()
            ? Play(sound, PositionOf(entity) + offset.ToDouble(), entity, offset, volume, pitch) : null;

    public void Stop(ActiveSound sound, float fadeSeconds = 0.15f) => Mixer.Stop(sound.Voice, fadeSeconds);

    public bool IsPlaying(ActiveSound sound) => Mixer.IsPlaying(sound.Voice);

    /// <summary>Whether a sound at this spot would be close enough to play.</summary>
    public bool InRange(Vector3D<double> position, SoundPrototype sound) =>
        Wormhole.Apparent(_wormholes.Open, _listener, position, out _) < _water.Range(sound, position);

    public static Vector3D<double> PositionOf(Entity entity) => SkeletonHierarchy.ComputeWorldMatrix(entity).GetTranslation();

    private ActiveSound? Play(ProtoId<SoundPrototype> id, Vector3D<double> position, Entity follow, Vector3 offset, float volume, float pitch, float level = 1f, bool throughSolid = false, bool lightAcoustics = false)
    {
        if (!Running || !id.IsValid || volume <= 0f) return null;
        var sound = Proto.TryIndex<SoundPrototype>(id.Id!);
        if (sound == null)
        {
            LogWarning($"No sound '{id}'.");
            return null;
        }
        if (!InRange(position, sound)) return null;
        foreach (var other in _active)
            if (other.Sound == sound && _time - other.StartedAt < sound.MinInterval && (other.Position - position).Length < SameSpot) return null;
        return _factory.Build(sound, volume, pitch) is { } generator ? Start(generator, sound, position, follow, offset, volume, level: level, throughSolid: throughSolid, lightAcoustics: lightAcoustics) : null;
    }

    /// <summary>Plays a signal made elsewhere (a player's voice) as a sound in the world, moving with <paramref name="follow"/> if that is alive.</summary>
    /// <param name="heardAs">How loud and how far it is heard; its layers are not used.</param>
    public ActiveSound? PlayStream(ISoundGenerator source, SoundPrototype heardAs, Vector3D<double> position, Entity follow, Vector3 offset) =>
        Running && InRange(position, heardAs) ? Start(source, heardAs, position, follow, offset, 1f, speech: true) : null;

    /// <summary>Plays a 2D UI sound directly through the mixer with zero acoustic raycasts.</summary>
    public VoiceHandle PlayUiSound(ProtoId<SoundPrototype> id, float volume = 1f, float pitch = 1f)
    {
        if (!Running || !id.IsValid || volume <= 0f) return default;
        var sound = Proto.TryIndex<SoundPrototype>(id.Id!);
        if (sound == null || _factory.Build(sound, volume, pitch) is not { } generator) return default;
        float gain = sound.Volume * volume * Mixer.UiVolume;
        var uiMix = new EarMix();
        uiMix.Taps.Add(new EarTap { Key = 0, Left = new Vector3(gain), Right = new Vector3(gain) });
        return Mixer.Play(generator, uiMix, gain, sound.Priority);
    }

    private ActiveSound? Start(ISoundGenerator source, SoundPrototype sound, Vector3D<double> position, Entity follow, Vector3 offset, float volume, bool speech = false, float level = 1f, bool throughSolid = false, bool lightAcoustics = false)
    {
        var active = new ActiveSound
        {
            IsSpeech = speech,
            Bus = speech ? AudioBus.Voice : AudioBus.Sfx,
            ThroughSolid = throughSolid,
            LightAcoustics = lightAcoustics,
            Sound = sound,
            Position = position,
            Follow = follow,
            Offset = offset,
            Level = level,
            Rate = source as RateGenerator,
            StartedAt = _time,
            SolvedAt = -10.0, // queued for parallel worker solve on next tick instead of blocking Start()
        };
        // Fast zero-raycast initial distance attenuation so the voice starts immediately without a main-thread ray spike.
        SeedInitialAcoustics(active);
        Place(active);
        active.Voice = Mixer.Play(source, _mix, active.Acoustics.Loudness * sound.Volume * volume, sound.Priority);
        if (!active.Voice.IsValid) return null;
        _active.Add(active);
        return active;
    }

    // ------------------------------------------------------------------ each frame

    public override void Update(float deltaTime)
    {
        _time += deltaTime;
        ApplyOptions();
        UpdateListener(); // others ask what is near it, device or not
        if (!Running) return;
        long started = Stopwatch.GetTimestamp();
        // Throttled room sampling (12 Hz or >0.6 m travel) prevents every-frame ray spikes while walking/running.
        // Skip room-reverb fan raytracing in MapEditorView (fast-moving aerial camera with no gameplay listener acoustics).
        if (!Asswipe.Client.Context.RenderFrameContext.MapEditorView &&
            (_time >= _fanDue || (_listener - _fanPosition).LengthSquared > FanMoveThresholdSq))
        {
            _fan.Update(_scene, (_listener - _scene.Origin).ToFloat(), Workers);
            _fanPosition = _listener;
            _fanDue = _time + FanInterval;
        }
        var fanTime = Stopwatch.GetElapsedTime(started);
        Mixer.SetReverb(_fan.Room.DecayTime);

        _active.RemoveAll(s => !Mixer.IsPlaying(s.Voice));
        foreach (var sound in _active)
            if (SkeletonHierarchy.IsAlive(sound.Follow)) sound.Position = PositionOf(sound.Follow) + sound.Offset.ToDouble();

        AssignAcousticLod();

        // Each job has a sound and a solver to itself; the world, the fan and the clock stand still until all are done.
        started = Stopwatch.GetTimestamp();
        PathsUpdated = PickDue();
        if (PathsUpdated > 0) Workers.Run(PathsUpdated, _solveJob);
        RayMilliseconds += ((fanTime + Stopwatch.GetElapsedTime(started)).TotalMilliseconds - RayMilliseconds) * TimeBlend;

        // Every sound is placed every frame, so turning the camera is smooth between solves.
        foreach (var sound in _active)
        {
            Place(sound);
            Mixer.Aim(sound.Voice, _mix);
        }
    }

    /// <summary>Marks only the nearest/highest-priority voices (up to <see cref="FullAcousticVoiceBudget"/>) for full multi-bounce raytracing.</summary>
    private void AssignAcousticLod()
    {
        if (_active.Count <= FullAcousticVoiceBudget)
        {
            for (int i = 0; i < _active.Count; i++)
                _active[i].FullAcoustics = !_active[i].LightAcoustics && (_active[i].Position - _listener).LengthSquared <= FullAcousticMaxDistSq;
            return;
        }
        for (int i = 0; i < _active.Count; i++) _active[i].FullAcoustics = false;
        // Selection of top-K voices without allocating per frame.
        for (int k = 0; k < FullAcousticVoiceBudget; k++)
        {
            int best = -1;
            double bestScore = -1.0;
            for (int i = 0; i < _active.Count; i++)
            {
                var s = _active[i];
                if (s.FullAcoustics || s.LightAcoustics) continue;
                double dSq = (s.Position - _listener).LengthSquared;
                if (dSq > FullAcousticMaxDistSq) continue;
                double score = (s.Sound.Priority + (s.IsSpeech ? 2.0 : 0.0)) / (1.0 + Math.Sqrt(dSq));
                if (score > bestScore) { bestScore = score; best = i; }
            }
            if (best < 0) break;
            _active[best].FullAcoustics = true;
        }
    }

    /// <summary>Takes the sounds in turn, prioritizing freshly started voices first, then due voices according to their Acoustic LOD.</summary>
    private int PickDue()
    {
        int count = 0;
        // Pass 1: freshly started voices (SolvedAt < 0) get their first acoustic solve immediately on the worker pool.
        for (int i = 0; i < _active.Count && count < _due.Length; i++)
        {
            if (_active[i].SolvedAt >= 0.0) continue;
            if (!InRange(_active[i].Position, _active[i].Sound)) continue;
            _due[count++] = i;
        }
        // Pass 2: round-robin refresh for already-solved voices (distant LOD voices refresh 2.5x slower).
        int start = _next;
        for (int i = 0; i < _active.Count && count < _due.Length; i++)
        {
            int at = (start + i) % _active.Count;
            var s = _active[at];
            if (s.SolvedAt < 0.0) continue;
            double interval = s.FullAcoustics ? _settings.SolveInterval : _settings.SolveInterval * 2.5;
            if (_time - s.SolvedAt < interval) continue;
            if (!InRange(s.Position, s.Sound)) continue;
            _due[count++] = at;
            _next = at + 1;
        }
        return count;
    }

    private void ApplyOptions()
    {
        var options = _options.Current;
        Mixer.MasterVolume = _settings.MasterVolume * options.Master;
        Mixer.SfxVolume = options.Effects;
        Mixer.VoiceVolume = options.Voices;
        Mixer.AmbienceVolume = options.Effects;
        Mixer.UiVolume = options.Effects;
        if (_output != null && _device == options.OutputDevice) return;
        _output?.Dispose();
        _device = options.OutputDevice;
        _output = new AudioOutput(Mixer, _device, LogInfo);
    }

    private void UpdateListener()
    {
        if (_camera.GetCamera().transform is not { } camera) return;
        var forward = Vector3D.TransformNormal(-Vector3D<double>.UnitZ, camera.WorldMatrix).ToFloat();
        var right = Vector3D.TransformNormal(Vector3D<double>.UnitX, camera.WorldMatrix).ToFloat();
        if (forward.LengthSquared() < 1e-6f || right.LengthSquared() < 1e-6f) return;
        _listener = camera.WorldMatrix.GetTranslation();
        if ((_listener - _scene.Origin).Length > PatchPlace.Width)
        {
            _scene.Origin = _listener;
            _fanDue = 0;
            _fan.Reset(); // its bounces were measured from the old one
        }
        _forward = Vector3.Normalize(forward);
        _right = Vector3.Normalize(right);
        _water.Listen(_listener);
    }

    private void SeedInitialAcoustics(ActiveSound sound)
    {
        Vector3 rel = (sound.Position - _listener).ToFloat();
        float dist = MathF.Max(rel.Length(), 0.05f);
        Vector3 dir = rel / dist;
        float refDist = MathF.Max(sound.Sound.ReferenceDistance, 0.25f);
        float atten = Math.Clamp(refDist / MathF.Max(dist, refDist), 0.02f, 1f);
        sound.Acoustics.Paths.Clear();
        sound.Acoustics.Paths.Add(new AcousticPath
        {
            Key = 0,
            Kind = AcousticPathKind.Direct,
            Direction = dir,
            Length = dist,
            Gain = new Vector3(atten, atten, atten),
        });
        sound.Acoustics.Reverb = new Vector3(atten * 0.25f);
        sound.Acoustics.Occluded = false;
    }

    private void Solve(AcousticSolver solver, ActiveSound sound)
    {
        if (sound.LightAcoustics || (!sound.FullAcoustics && sound.SolvedAt >= 0.0))
        {
            // Lightweight 1-ray Acoustic LOD for distant/crowd/surf voices (avoids multi-bounce PlanetGround ray spikes).
            SolveLightLod(sound);
            sound.SolvedAt = _time;
            return;
        }
        var route = SoundRoute.Find(_wormholes.Open, _listener, sound.Position, MathF.Max(sound.Sound.ReferenceDistance, 0.01f), _scene.Origin);
        solver.Solve(_scene, _fan, (_listener - _scene.Origin).ToFloat(), (sound.Position - _scene.Origin).ToFloat(), route, sound.Sound.ReferenceDistance, (float)(_time - Math.Max(0.0, sound.SolvedAt)), sound.Acoustics);
        sound.SolvedAt = _time;
    }

    private void SolveLightLod(ActiveSound sound)
    {
        Vector3 from = (_listener - _scene.Origin).ToFloat();
        Vector3 to = (sound.Position - _scene.Origin).ToFloat();
        Vector3 rel = to - from;
        float dist = MathF.Max(rel.Length(), 0.05f);
        Vector3 dir = rel / dist;
        float refDist = MathF.Max(sound.Sound.ReferenceDistance, 0.25f);
        float atten = Math.Clamp(refDist / MathF.Max(dist, refDist), 0.01f, 1f);
        bool blocked = _scene.Trace(from, dir, dist - 0.1f, out _);
        Vector3 gain = blocked ? new Vector3(atten * 0.55f, atten * 0.30f, atten * 0.14f) : new Vector3(atten);
        sound.Acoustics.Paths.Clear();
        sound.Acoustics.Paths.Add(new AcousticPath
        {
            Key = 0,
            Kind = AcousticPathKind.Direct,
            Direction = dir,
            Length = dist,
            Gain = gain,
        });
        sound.Acoustics.Occluded = blocked;
        sound.Acoustics.Reverb = new Vector3(atten * 0.30f);
    }

    private void Place(ActiveSound sound)
    {
        var medium = _water.To(sound.Position);
        float range = MathF.Max(_water.Range(sound.Sound, medium.Shared), 0.1f);
        float fade = Math.Clamp((range - (float)Wormhole.Apparent(_wormholes.Open, _listener, sound.Position, out _)) / (range * RangeFade), 0f, 1f);
        float volume = Mixer.BusVolume(sound.Bus);
        EarPlacement.Place(sound.Acoustics, _fan.Room, _forward, _right, fade * volume * sound.Level * (sound.ThroughSolid ? _air.SolidShare() : _air.Share(sound.Position)), _settings, _mix, medium);
        _mix.Through(_senses.Hearing);
    }

    [Event]
    public void OnMapUnloaded(ref MapUnloadedEvent ev)
    {
        Mixer.StopAll();
        _fanDue = 0;
        _fan.Reset();
    }

    public void Dispose() => _output?.Dispose();
}
