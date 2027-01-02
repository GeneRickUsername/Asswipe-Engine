using System.Diagnostics;

namespace Asswipe.Shared.Network;

/// <summary>
/// What a server and its clients agree on: the server's time and the seed of shared rolls (see
/// <see cref="Asswipe.Shared.Combat.SharedRolls"/>). Every network message is stamped with <see cref="Now"/>. The server's own clock is
/// the reference; a client estimates it from round trips (<see cref="Synchronize"/>). Times are whole simulation steps, and
/// whatever depends on an event's time uses the stamp it was sent with, so the two clocks only have to be close.
/// </summary>
public sealed class NetworkClock
{
    public const int StepsPerSecond = 60;
    /// <summary>How far ahead of the server a client's estimate may run before its messages are refused.</summary>
    public static readonly TimeSpan Ahead = TimeSpan.FromMilliseconds(100);
    /// <summary>How much older than its round trip a message may be: frames, jitter and resends.</summary>
    public static readonly TimeSpan Late = TimeSpan.FromMilliseconds(250);
    private const int SampleCount = 8;

    private readonly Stopwatch _local = Stopwatch.StartNew();
    private readonly Queue<(TimeSpan RoundTrip, TimeSpan Offset)> _samples = new();
    private TimeSpan _offset;
    private double? _virtualSeconds;

    /// <summary>Seed of shared rolls: picked by the server, sent to each client with the first synchronization.</summary>
    public uint RollSeed { get; set; }
    /// <summary>A client has heard the server's time (always true where nothing needs it).</summary>
    public bool Synchronized => _samples.Count > 0;
    /// <summary>This machine's own running time (or virtual time when driven by <see cref="AdvanceVirtual"/>).</summary>
    public TimeSpan Local => _virtualSeconds is { } v ? TimeSpan.FromSeconds(v) : _local.Elapsed;
    /// <summary>The server's time, as a whole number of simulation steps.</summary>
    public TimeSpan Now => FromStep(ToStep(Local + _offset));

    /// <summary>Switches the clock to deterministic virtual time (for fast-forward simulation tests) and advances it by <paramref name="seconds"/>.</summary>
    public void AdvanceVirtual(double seconds) => _virtualSeconds = (_virtualSeconds ?? _local.Elapsed.TotalSeconds) + seconds;

    public static uint ToStep(TimeSpan time) =>
        (uint)Math.Clamp((time.Ticks * StepsPerSecond + TimeSpan.TicksPerSecond / 2) / TimeSpan.TicksPerSecond, 0L, uint.MaxValue);

    public static TimeSpan FromStep(uint step) => new(step * TimeSpan.TicksPerSecond / StepsPerSecond);

    /// <summary>
    /// A client's request sent at <paramref name="sent"/> (<see cref="Local"/>) came back at <paramref name="received"/> carrying
    /// the server's time. The answer is taken to have been written halfway; the quickest of the last trips is the best guess.
    /// </summary>
    public void Synchronize(TimeSpan sent, TimeSpan received, TimeSpan serverTime)
    {
        var roundTrip = received - sent;
        if (roundTrip < TimeSpan.Zero) return;
        _samples.Enqueue((roundTrip, serverTime + roundTrip / 2 - received));
        while (_samples.Count > SampleCount) _samples.Dequeue();
        _offset = _samples.MinBy(sample => sample.RoundTrip).Offset;
    }

    /// <summary>Whether a client with this round trip can honestly have stamped a message <paramref name="sent"/> that arrives at <paramref name="now"/>.</summary>
    public static bool Plausible(TimeSpan sent, TimeSpan now, TimeSpan roundTrip) =>
        sent <= now + Ahead && sent >= now - roundTrip - Late;

    /// <summary>Back to this machine's own time (disconnected).</summary>
    public void Reset()
    {
        _samples.Clear();
        _offset = TimeSpan.Zero;
        RollSeed = 0;
    }
}
