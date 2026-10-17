using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia.Input;

namespace Asswipe.Client.Engine;

public enum EngineCursorMode
{
    Normal,
    Raw,
    Hidden
}

public static class Input
{
    private static readonly HashSet<Key> KeysDown = new();
    private static readonly HashSet<Key> KeysDownPrevious = new();

    private static readonly HashSet<MouseButton> MouseButtonsDown = new();
    private static readonly HashSet<MouseButton> MouseButtonsDownPrevious = new();

    public static Vector2 MousePosition { get; private set; }
    public static Vector2 MouseDelta { get; private set; }
    public static Vector2 ScrollDelta { get; private set; }

    private static Vector2 _currentMousePos;
    private static Vector2 _lastMousePos;
    private static Vector2 _pendingScroll;
    private static bool _firstMouse = true;
    private static bool _isRawInputActive = false;

    [DllImport("user32.dll")]
    private static extern int ShowCursor(bool bShow);

    // --- METHODS CALLED BY AVALONIA EVENTS ---
    public static void SetKey(Key key, bool isDown)
    {
        if (isDown)
            KeysDown.Add(key);
        else
            KeysDown.Remove(key);
    }

    public static void SetMouseButton(MouseButton button, bool isDown)
    {
        if (isDown)
            MouseButtonsDown.Add(button);
        else
            MouseButtonsDown.Remove(button);
    }

    public static void FeedMousePosition(Vector2 position)
    {
        _currentMousePos = position;
        if (_firstMouse)
        {
            _lastMousePos = position;
            _firstMouse = false;
        }
    }

    public static void FeedMouseDelta(Vector2 delta)
    {
        MouseDelta = delta;
    }

    public static void FeedScroll(Vector2 scroll)
    {
        _pendingScroll += scroll;
    }

    // --- PER-FRAME UPDATE ---
    public static void Update()
    {
        KeysDownPrevious.Clear();
        foreach (var key in KeysDown)
            KeysDownPrevious.Add(key);

        MouseButtonsDownPrevious.Clear();
        foreach (var btn in MouseButtonsDown)
            MouseButtonsDownPrevious.Add(btn);

        if (!_isRawInputActive)
        {
            MouseDelta = _currentMousePos - _lastMousePos;
            _lastMousePos = _currentMousePos;
            MousePosition = _currentMousePos;
        }

        ScrollDelta = _pendingScroll;
        _pendingScroll = Vector2.Zero;
    }

    // --- QUERIES ---
    public static bool IsKeyDown(Key key) => KeysDown.Contains(key);
    public static bool IsKeyPressed(Key key) => KeysDown.Contains(key) && !KeysDownPrevious.Contains(key);
    public static bool IsKeyReleased(Key key) => !KeysDown.Contains(key) && KeysDownPrevious.Contains(key);

    public static bool IsMouseButtonDown(MouseButton button) => MouseButtonsDown.Contains(button);
    public static bool IsMouseButtonPressed(MouseButton button) => MouseButtonsDown.Contains(button) && !MouseButtonsDownPrevious.Contains(button);
    public static bool IsMouseButtonReleased(MouseButton button) => !MouseButtonsDown.Contains(button) && MouseButtonsDownPrevious.Contains(button);

    public static void SetCursorMode(EngineCursorMode mode)
    {
        _isRawInputActive = (mode == EngineCursorMode.Raw);

        if (mode == EngineCursorMode.Raw || mode == EngineCursorMode.Hidden)
        {
            ShowCursor(false);
        }
        else
        {
            ShowCursor(true);
        }
    }
}