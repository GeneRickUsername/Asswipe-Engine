namespace Asswipe.Shared.Editor;

/// <summary>Undo and redo over whole states: push the state as it was before each change.</summary>
public sealed class EditHistory<T>(int limit = 64)
{
    private readonly List<T> _undo = new();
    private readonly List<T> _redo = new();

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public void Push(T before)
    {
        _undo.Add(before);
        if (_undo.Count > limit) _undo.RemoveAt(0);
        _redo.Clear();
    }

    /// <summary>Takes back the last push, for a change that was called off.</summary>
    public bool TryDrop(out T before) => TryTake(_undo, out before);

    public bool TryUndo(Func<T> current, out T state)
    {
        state = default!;
        if (!CanUndo) return false;
        _redo.Add(current());
        TryTake(_undo, out state);
        return true;
    }

    public bool TryRedo(Func<T> current, out T state)
    {
        state = default!;
        if (!CanRedo) return false;
        _undo.Add(current());
        TryTake(_redo, out state);
        return true;
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
    }

    private static bool TryTake(List<T> from, out T state)
    {
        state = default!;
        if (from.Count == 0) return false;
        state = from[^1];
        from.RemoveAt(from.Count - 1);
        return true;
    }
}
