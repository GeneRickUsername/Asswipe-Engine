namespace Asswipe.Shared.Data.Machines;

/// <summary>Sends numbers down one wire after another: each stands for one board step, then 0 for one, so that the same number twice reads as two.</summary>
public sealed class CodeQueue
{
    private readonly Queue<int> _waiting = new();
    private bool _rest;

    /// <summary>What has not been sent yet.</summary>
    public int Waiting => _waiting.Count;

    public void Send(int code) => _waiting.Enqueue(code);

    /// <summary>The number on the wire for the next board step.</summary>
    public float Next()
    {
        _rest = !_rest && _waiting.Count > 0;
        return _rest ? _waiting.Dequeue() : 0f;
    }
}
