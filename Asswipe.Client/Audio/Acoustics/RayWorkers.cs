using System.Runtime.ExceptionServices;

namespace Asswipe.Client.Audio.Acoustics;

/// <summary>
/// Splits ray work over a few CPU cores and waits for it, so nothing traces once <see cref="Run"/> has returned and the
/// world is free to change again. The calling thread does its share, and thread pool threads that turn up in time help: one
/// that comes late finds nothing left, so a busy machine is never waited for. Allocates nothing per run.
///
/// Call <see cref="Run"/> from one thread only, and not from inside a job.
/// </summary>
public sealed class RayWorkers : IThreadPoolWorkItem
{
    /// <summary>Most threads used when the number is left to the machine.</summary>
    private const int MostAutomatic = 4;
    private const int MostItems = ushort.MaxValue;

    private Action<int>? _job;
    /// <summary>Run number (high 32 bits), items in it (16), next item to hand out (16): one value, so a late thread can't take from the wrong run.</summary>
    private long _state;
    private uint _run;
    private int _done, _queued;
    private Exception? _failure;
    private int _threads = 1;

    /// <summary>Threads that may trace at once, the caller included; 1 traces on the caller alone.</summary>
    public int Threads
    {
        get => _threads;
        set => _threads = Math.Clamp(value, 1, Environment.ProcessorCount);
    }

    /// <param name="threads">0 picks for this machine: half its threads, 4 at most, so the game keeps the rest.</param>
    public RayWorkers(int threads) => Threads = threads > 0 ? threads : Automatic(Environment.ProcessorCount);

    public static int Automatic(int processors) => Math.Clamp(processors / 2, 1, MostAutomatic);

    /// <summary>Calls <paramref name="job"/> once for each of 0..count-1, in any order and on any thread, and returns when all are done.</summary>
    public void Run(int count, Action<int> job)
    {
        if (_threads == 1 || count is < 2 or > MostItems)
        {
            for (int i = 0; i < count; i++) job(i);
            return;
        }

        _job = job;
        _failure = null;
        _done = 0;
        Volatile.Write(ref _state, (long)++_run << 32 | (long)count << 16);

        // Helpers of an earlier run the pool hasn't got to yet will do for this one.
        int helpers = Math.Min(_threads, count) - 1;
        while (Volatile.Read(ref _queued) < helpers)
        {
            Interlocked.Increment(ref _queued);
            ThreadPool.UnsafeQueueUserWorkItem(this, preferLocal: false);
        }

        Work();
        // Only items already being worked on are left. Never sleep for them: a sleep is longer than the work.
        var wait = new SpinWait();
        while (Volatile.Read(ref _done) < count) wait.SpinOnce(sleep1Threshold: -1);

        _job = null;
        if (_failure != null) ExceptionDispatchInfo.Throw(_failure);
    }

    void IThreadPoolWorkItem.Execute()
    {
        Interlocked.Decrement(ref _queued);
        Work();
    }

    private void Work()
    {
        while (TryTake(out int item))
        {
            // The run can't end while this item isn't counted as done, so the job is this run's.
            try { _job!(item); }
            catch (Exception e) { Interlocked.CompareExchange(ref _failure, e, null); }
            Interlocked.Increment(ref _done);
        }
    }

    private bool TryTake(out int item)
    {
        while (true)
        {
            long state = Volatile.Read(ref _state);
            item = (int)(state & 0xFFFF);
            if (item >= (int)(state >> 16 & 0xFFFF)) return false;
            if (Interlocked.CompareExchange(ref _state, state + 1, state) == state) return true;
        }
    }
}
