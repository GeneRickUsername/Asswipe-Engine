using System.Diagnostics;

namespace Asswipe.Shared.Engine;

/// <summary>
/// Simulation and real-time clock, modelled on SS14 / RobustToolbox's <c>IGameTiming</c>.
/// Registered in <see cref="IoCManager"/> by <see cref="Core"/> so any system can inject
/// <c>[Dependency] private readonly IGameTiming _timing = default!;</c> (or use <see cref="EntitySystem.Timing"/>).
/// </summary>
public interface IGameTiming
{
    /// <summary>Whether simulation time is paused (<see cref="RealTime"/> still advances).</summary>
    bool Paused { get; set; }

    /// <summary>Current simulation time since startup (does not advance while <see cref="Paused"/>).</summary>
    TimeSpan CurTime { get; }

    /// <summary>Monotonic real time elapsed since startup.</summary>
    TimeSpan RealTime { get; }

    /// <summary>Duration of the current frame / update step.</summary>
    TimeSpan FrameTime { get; }

    /// <summary>Current simulation time in seconds.</summary>
    double CurTimeSeconds { get; }

    /// <summary>Current frame delta in seconds.</summary>
    float FrameTimeSeconds { get; }

    /// <summary>Current simulation tick counter (increments each non-paused update).</summary>
    uint CurTick { get; }

    /// <summary>Current frame counter (increments every update).</summary>
    uint CurFrame { get; }

    /// <summary>Target fixed simulation tick rate in Hz (default 60).</summary>
    ushort TickRate { get; set; }

    /// <summary>Duration of one fixed simulation tick (<c>1 / TickRate</c>).</summary>
    TimeSpan TickPeriod { get; }

    /// <summary>True on a fresh (non-replayed) tick (SS14 compatibility).</summary>
    bool IsFirstTimePredicted { get; }

    /// <summary>Advances the timing state for a frame of <paramref name="deltaTime"/> seconds.</summary>
    void AdvanceFrame(float deltaTime);

    /// <summary>Resets simulation time (<see cref="CurTime"/> and <see cref="CurTick"/>) to zero.</summary>
    void ResetSimTime();
}

/// <summary>Default <see cref="IGameTiming"/> implementation owned by <see cref="Core"/>.</summary>
public sealed class GameTiming : EngineClass, IGameTiming
{
    private readonly Stopwatch _realClock = Stopwatch.StartNew();
    private double _curTimeSeconds;
    private float _frameTimeSeconds;
    private ushort _tickRate = 60;

    public bool Paused { get; set; }
    public TimeSpan CurTime => TimeSpan.FromSeconds(_curTimeSeconds);
    public TimeSpan RealTime => _realClock.Elapsed;
    public TimeSpan FrameTime => TimeSpan.FromSeconds(_frameTimeSeconds);
    public double CurTimeSeconds => _curTimeSeconds;
    public float FrameTimeSeconds => _frameTimeSeconds;
    public uint CurTick { get; private set; }
    public uint CurFrame { get; private set; }

    public ushort TickRate
    {
        get => _tickRate;
        set => _tickRate = value > 0 ? value : (ushort)60;
    }

    public TimeSpan TickPeriod => TimeSpan.FromSeconds(1.0 / _tickRate);
    public bool IsFirstTimePredicted { get; set; } = true;

    public void AdvanceFrame(float deltaTime)
    {
        float dt = float.IsFinite(deltaTime) && deltaTime > 0f ? deltaTime : 0f;
        _frameTimeSeconds = dt;
        CurFrame++;
        if (!Paused)
        {
            _curTimeSeconds += dt;
            CurTick++;
        }
    }

    public void ResetSimTime()
    {
        _curTimeSeconds = 0.0;
        _frameTimeSeconds = 0f;
        CurTick = 0;
    }
}
