using System;
using System.Collections.Generic;

namespace Asswipe.Engine.Graphics;

public sealed class DeferredDeletionQueue
{
    private struct PendingResource
    {
        public IDisposable Resource;
        public ulong TargetFrame;
    }

    private readonly Queue<PendingResource> _queue = new();
    private readonly uint _framesInFlight;
    private ulong _currentFrameIndex;

    /// <summary>
    /// Constructs a deferred deletion queue.
    /// </summary>
    /// <param name="framesInFlight">Number of frames to retain resources before disposal. Hard capped at 3.</param>
    public DeferredDeletionQueue(uint framesInFlight = 2)
    {
        // Enforce maximum frames-in-flight threshold of 3
        _framesInFlight = Math.Min(framesInFlight, 3u);
        _currentFrameIndex = 0;
    }

    /// <summary>
    /// Gets the current frame tick index tracked by the queue.
    /// </summary>
    public ulong CurrentFrameIndex => _currentFrameIndex;

    /// <summary>
    /// Enqueues a GPU resource to be disposed after the current frames-in-flight complete.
    /// </summary>
    public void Enqueue(IDisposable resource)
    {
        if (resource == null) return;

        _queue.Enqueue(new PendingResource
        {
            Resource = resource,
            TargetFrame = _currentFrameIndex + _framesInFlight
        });
    }

    /// <summary>
    /// Increments the internal frame tick index and disposes all resources whose target frame has elapsed.
    /// Call this once per frame AFTER waiting on the frame's execution fence (e.g., vkWaitForFences).
    /// </summary>
    public void ProcessQueue()
    {
        // Advance frame counter on tick
        _currentFrameIndex++;

        // Process all expired resources up to current completed frame index
        while (_queue.Count > 0 && _queue.Peek().TargetFrame <= _currentFrameIndex)
        {
            var pending = _queue.Dequeue();
            pending.Resource?.Dispose();
        }
    }

    /// <summary>
    /// Force-disposes all remaining queued resources during engine shutdown.
    /// </summary>
    public void DisposeAll()
    {
        while (_queue.Count > 0)
        {
            var pending = _queue.Dequeue();
            pending.Resource?.Dispose();
        }
    }
}