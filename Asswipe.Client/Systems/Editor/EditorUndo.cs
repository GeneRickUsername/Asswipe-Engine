using Asswipe.Client.Engine;
using Asswipe.Shared.Editor;
using Silk.NET.Input;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// Ctrl+Z and Ctrl+Y for an editor. The editor says what it is editing and how to put that back; what changed is found by looking, so
/// no edit has to report itself. A drag is one step.
/// </summary>
/// <param name="take">What is being edited, as it is now.</param>
/// <param name="put">Edits this instead. It is the editor's to keep.</param>
/// <param name="say">Shows a line to the user.</param>
public sealed class EditorUndo(Func<object?[]> take, Action<object?[]> put, Action<string> say)
{
    private const int FramesBetweenLooks = 10;

    private readonly EditHistory<object?[]> _history = new();
    private object?[]? _now, _saved;
    private int _frames;

    public bool CanUndo => _history.CanUndo;
    /// <summary>There is something that the last save, or what was loaded, doesn't have.</summary>
    public bool Changed => _now != null && !StateCopy.Same(take(), _saved);

    /// <summary>Whether slot <paramref name="index"/> of the state differs from what was saved or loaded.</summary>
    public bool PartChanged(int index)
    {
        if (_now == null || _saved == null || index < 0 || index >= _saved.Length) return false;
        var current = take();
        return index < current.Length && !StateCopy.Same(current[index], _saved[index]);
    }

    /// <summary>Something else was loaded. What is there at the next <see cref="Update"/> is where it starts.</summary>
    public void Reset()
    {
        _history.Clear();
        _now = _saved = null;
    }

    public void Saved()
    {
        Look();
        _saved = _now;
    }

    /// <summary>Marks one slot of the state as saved without clearing other unsaved slots.</summary>
    public void SavedPart(int index)
    {
        Look();
        if (_now == null || _saved == null || index < 0 || index >= _now.Length || index >= _saved.Length) return;
        if (ReferenceEquals(_saved, _now)) _saved = (object?[])_saved.Clone();
        _saved[index] = StateCopy.Of(_now[index]);
    }

    /// <summary>Once a frame, after the edits. <paramref name="busy"/>: what is there now is half done.</summary>
    public void Update(bool busy = false)
    {
        if (busy || Input.IsMouseButtonDown(MouseButton.Left)) return;
        if (_now == null)
        {
            _saved = _now = StateCopy.Of(take());
            return;
        }
        if (++_frames >= FramesBetweenLooks) Look();
        if (Input.IsKeyboardCapturedByUi || !Input.IsKeyDownRaw(Key.ControlLeft) && !Input.IsKeyDownRaw(Key.ControlRight)) return;
        bool shift = Input.IsKeyDownRaw(Key.ShiftLeft) || Input.IsKeyDownRaw(Key.ShiftRight);
        if (Input.IsKeyPressedRaw(Key.Y) || shift && Input.IsKeyPressedRaw(Key.Z)) Redo();
        else if (Input.IsKeyPressedRaw(Key.Z)) Undo();
    }

    public void Undo()
    {
        Look();
        if (_now == null || !_history.TryUndo(() => _now, out var before)) { say("There is nothing to undo."); return; }
        Put(before);
        say("Undid the last change. Ctrl+Y does it again.");
    }

    public void Redo()
    {
        Look();
        if (_now == null || !_history.TryRedo(() => _now, out var after)) { say("There is nothing to do again."); return; }
        Put(after);
        say("Did the change again.");
    }

    private void Put(object?[] state)
    {
        _now = state;
        put(StateCopy.Of(state));
    }

    private void Look()
    {
        _frames = 0;
        if (_now == null || StateCopy.Same(take(), _now)) return;
        _history.Push(_now);
        _now = StateCopy.Of(take());
    }
}
