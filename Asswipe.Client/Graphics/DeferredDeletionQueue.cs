using Asswipe.Engine;

namespace Asswipe.Client.Graphics;

public sealed class DeferredDeletionQueue : EngineClass
{
    private struct PendingResource
    {
        public IDisposable Resource;
        public int TargetFrame;
    }

    private readonly Queue<PendingResource> _queue = new();
    private readonly int _framesInFlight = 3;
    private int _currentFrameIndex;

    /// <summary>
    /// Gets the current frame tick index tracked by the queue.
    /// </summary>
    public int CurrentFrameIndex => _currentFrameIndex;

    /// <summary>
    /// Enqueues a GPU resource to be disposed after the current frames-in-flight complete.
    /// </summary>
    public void Enqueue(IDisposable resource)
    {
        if (resource == null) return;

        _queue.Enqueue(new PendingResource
        {
            Resource = resource,
            TargetFrame = (_currentFrameIndex + _framesInFlight - 1) % _framesInFlight
        });
    }

    /// <summary>
    /// Increments the internal frame tick index and disposes all resources whose target frame has elapsed.
    /// Call this once per frame AFTER waiting on the frame's execution fence (e.g., vkWaitForFences).
    /// </summary>
    public void ProcessQueue()
    {

        // Process all expired resources up to current completed frame index
        while (_queue.Count > 0 && _queue.Peek().TargetFrame == _currentFrameIndex)
        {
            var pending = _queue.Dequeue();
            pending.Resource?.Dispose();
        }

        // Advance frame counter on tick
        _currentFrameIndex = (_currentFrameIndex + 1) % _framesInFlight;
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
