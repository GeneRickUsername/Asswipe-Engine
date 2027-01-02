using System.Numerics;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.Client.Engine;

/// <summary>
/// Frame-coherent input state fed by GLFW callbacks (through Silk.NET.Input).
///
/// Lifecycle per frame (driven by <see cref="EngineApp"/>):
///   1. <see cref="BeginFrame"/>   - rotate "previous" state, reset per-frame deltas.
///   2. GameWindow.PollEvents()    - glfwPollEvents; key/mouse/scroll/char callbacks write into the current state.
///   3. Systems query IsKeyDown / IsKeyPressed / MousePosition / ScrollDelta ...
///
/// Mouse positions are reported in framebuffer pixels (GLFW cursor position * content scale),
/// so they match the swapchain extent and widget rects on HiDPI displays.
/// </summary>
public static class Input
{
    private static IInputContext? _context;
    private static IMouse? _primaryMouse;

    private static readonly HashSet<Key> KeysDown = new();
    private static readonly HashSet<Key> KeysPressedThisFrame = new();
    private static readonly HashSet<Key> KeysReleasedThisFrame = new();

    private static readonly HashSet<MouseButton> MouseButtonsDown = new();
    private static readonly HashSet<MouseButton> MouseButtonsPressedThisFrame = new();
    private static readonly HashSet<MouseButton> MouseButtonsReleasedThisFrame = new();

    private static readonly List<char> TypedCharsThisFrame = new();
    private static readonly Dictionary<Key, double> KeyDownTimes = new();
    private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
    private static double FrameTime;
    private static double LastFrameDelta;

    private static Vector2 _pendingMouseDelta;
    private static Vector2 _pendingScrollDelta;
    private static Vector2 _lastCursorPosition;
    private static bool _hasLastCursorPosition;

    /// <summary>Cursor position in framebuffer pixels, origin top-left.</summary>
    public static Vector2 MousePosition { get; private set; }

    /// <summary>Cursor position in NDC: X [-1 (left) .. 1 (right)], Y [1 (top) .. -1 (bottom)].</summary>
    public static Vector2 NormalizedMouseNDC { get; private set; }

    /// <summary>Accumulated cursor motion since the previous frame, in framebuffer pixels.</summary>
    public static Vector2 MouseDelta { get; private set; }

    /// <summary>Accumulated scroll-wheel offset since the previous frame (GLFW scroll callback units).</summary>
    public static Vector2 ScrollDelta { get; private set; }

    /// <summary>Characters received through the GLFW char callback this frame (for text fields).</summary>
    public static IReadOnlyList<char> TypedCharacters => TypedCharsThisFrame;

    /// <summary>Current framebuffer size in pixels (updated from the framebuffer-size callback).</summary>
    public static Vector2D<int> FramebufferSize { get; private set; }

    /// <summary>Framebuffer pixels per window (screen) coordinate unit. 1.0 on non-HiDPI displays.</summary>
    public static Vector2 ContentScale { get; private set; } = Vector2.One;

    public static EngineCursorMode CursorMode { get; private set; } = EngineCursorMode.Normal;

    /// <summary>True while the GLFW window currently has OS input focus. Unfocused windows never capture the mouse.</summary>
    public static bool IsWindowFocused { get; private set; } = true;

    /// <summary>
    /// When false (e.g. automated test scenarios), <see cref="SetCursorMode"/> tracks logical <see cref="CursorMode"/>
    /// without calling GLFW to lock or hide the OS mouse cursor.
    /// </summary>
    public static bool AllowCursorCapture { get; set; } = true;

    /// <summary>
    /// Set by the widget interaction system when the cursor is over an input-blocking widget
    /// (or a widget is being dragged/pressed). Gameplay systems should skip mouse handling while true.
    /// </summary>
    public static bool IsMouseCapturedByUi { get; set; }

    /// <summary>Set by the widget system when a focused widget wants keyboard input.</summary>
    public static bool IsKeyboardCapturedByUi { get; set; }

    /// <summary>
    /// Set by the screen/console systems while a modal UI (menu screen, developer console) owns the game:
    /// gameplay key queries return false, exactly as if a text field had focus.
    /// </summary>
    public static bool IsGameplayBlockedByUi { get; set; }

    private static bool KeyboardBlocked => IsKeyboardCapturedByUi || IsGameplayBlockedByUi;

    // =========================================================================
    // GLFW CALLBACK WIRING
    // =========================================================================

    /// <summary>Hook the GLFW-backed input context created by <see cref="GameWindow"/>.</summary>
    public static void Attach(IInputContext context)
    {
        Detach();
        _context = context;
        CursorMode = EngineCursorMode.Normal;

        foreach (var keyboard in context.Keyboards)
            AttachKeyboard(keyboard);

        foreach (var mouse in context.Mice)
            AttachMouse(mouse);

        context.ConnectionChanged += OnConnectionChanged;
        ApplyHardwareCursorMode();
    }

    public static void Detach()
    {
        if (_context == null) return;

        foreach (var keyboard in _context.Keyboards)
            DetachKeyboard(keyboard);

        foreach (var mouse in _context.Mice)
            DetachMouse(mouse);

        _context.ConnectionChanged -= OnConnectionChanged;
        _context = null;
        _primaryMouse = null;
    }

    private static void OnConnectionChanged(IInputDevice device, bool connected)
    {
        switch (device)
        {
            case IKeyboard keyboard when connected: AttachKeyboard(keyboard); break;
            case IKeyboard keyboard: DetachKeyboard(keyboard); break;
            case IMouse mouse when connected: AttachMouse(mouse); break;
            case IMouse mouse: DetachMouse(mouse); break;
        }
    }

    private static void AttachKeyboard(IKeyboard keyboard)
    {
        keyboard.KeyDown += OnKeyDown;
        keyboard.KeyUp += OnKeyUp;
        keyboard.KeyChar += OnKeyChar;
    }

    private static void DetachKeyboard(IKeyboard keyboard)
    {
        keyboard.KeyDown -= OnKeyDown;
        keyboard.KeyUp -= OnKeyUp;
        keyboard.KeyChar -= OnKeyChar;
    }

    private static void AttachMouse(IMouse mouse)
    {
        _primaryMouse ??= mouse;
        mouse.MouseDown += OnMouseDown;
        mouse.MouseUp += OnMouseUp;
        mouse.MouseMove += OnMouseMove;
        mouse.Scroll += OnScroll;
    }

    private static void DetachMouse(IMouse mouse)
    {
        mouse.MouseDown -= OnMouseDown;
        mouse.MouseUp -= OnMouseUp;
        mouse.MouseMove -= OnMouseMove;
        mouse.Scroll -= OnScroll;
        if (_primaryMouse == mouse) _primaryMouse = null;
    }

    // --- Key callback ---
    private static void OnKeyDown(IKeyboard keyboard, Key key, int scancode)
    {
        if (key == Key.Unknown) return;
        if (KeysDown.Add(key))
        {
            KeysPressedThisFrame.Add(key);
            KeyDownTimes[key] = Clock.Elapsed.TotalSeconds;
        }
    }

    private static void OnKeyUp(IKeyboard keyboard, Key key, int scancode)
    {
        if (key == Key.Unknown) return;
        if (KeysDown.Remove(key))
            KeysReleasedThisFrame.Add(key);
    }

    // --- Char callback ---
    private static void OnKeyChar(IKeyboard keyboard, char c) => TypedCharsThisFrame.Add(c);

    // --- Mouse button callback ---
    private static void OnMouseDown(IMouse mouse, MouseButton button)
    {
        if (MouseButtonsDown.Add(button))
            MouseButtonsPressedThisFrame.Add(button);
    }

    private static void OnMouseUp(IMouse mouse, MouseButton button)
    {
        if (MouseButtonsDown.Remove(button))
            MouseButtonsReleasedThisFrame.Add(button);
    }

    // --- Cursor position callback ---
    private static void OnMouseMove(IMouse mouse, Vector2 windowPosition)
    {
        Vector2 position = windowPosition * ContentScale;

        if (_hasLastCursorPosition)
            _pendingMouseDelta += position - _lastCursorPosition;

        _lastCursorPosition = position;
        _hasLastCursorPosition = true;
        SetMousePosition(position);
    }

    // --- Scroll callback ---
    private static void OnScroll(IMouse mouse, ScrollWheel wheel)
    {
        _pendingScrollDelta += new Vector2(wheel.X, wheel.Y);
    }

    // =========================================================================
    // FRAME LIFECYCLE
    // =========================================================================

    /// <summary>
    /// Called once per frame before polling window events. Clears the per-frame edge sets
    /// (pressed/released/typed) and publishes the deltas accumulated during the last poll.
    /// </summary>
    public static void BeginFrame()
    {
        KeysPressedThisFrame.Clear();
        KeysReleasedThisFrame.Clear();
        MouseButtonsPressedThisFrame.Clear();
        MouseButtonsReleasedThisFrame.Clear();
        TypedCharsThisFrame.Clear();

        double now = Clock.Elapsed.TotalSeconds;
        LastFrameDelta = now - FrameTime;
        FrameTime = now;
    }

    /// <summary>Drops all held/edge key state (e.g. when a screen or text field takes over the keyboard).</summary>
    public static void ResetKeyboard()
    {
        KeysDown.Clear();
        KeysPressedThisFrame.Clear();
        KeysReleasedThisFrame.Clear();
        KeyDownTimes.Clear();
    }

    /// <summary>Called after GameWindow.PollEvents() so deltas reflect this frame's callbacks.</summary>
    public static void EndPoll()
    {
        MouseDelta = _pendingMouseDelta;
        ScrollDelta = _pendingScrollDelta;
        _pendingMouseDelta = Vector2.Zero;
        _pendingScrollDelta = Vector2.Zero;
    }

    /// <summary>Framebuffer-size callback hook (also called once at startup).</summary>
    public static void SetFramebufferSize(Vector2D<int> framebufferSize, Vector2D<int> windowSize)
    {
        FramebufferSize = framebufferSize;

        if (windowSize.X > 0 && windowSize.Y > 0)
            ContentScale = new Vector2((float)framebufferSize.X / windowSize.X, (float)framebufferSize.Y / windowSize.Y);

        SetMousePosition(MousePosition);
    }

    private static void SetMousePosition(Vector2 position)
    {
        MousePosition = position;

        if (FramebufferSize.X > 0 && FramebufferSize.Y > 0)
        {
            float ndcX = (2.0f * position.X / FramebufferSize.X) - 1.0f;
            float ndcY = 1.0f - (2.0f * position.Y / FramebufferSize.Y);
            NormalizedMouseNDC = new Vector2(ndcX, ndcY);
        }
    }

    // =========================================================================
    // QUERIES
    // =========================================================================

    // Gameplay queries: return false while a UI text field (e.g. the developer console) owns the keyboard.
    public static bool IsKeyDown(Key key) => !KeyboardBlocked && KeysDown.Contains(key);
    public static bool IsKeyPressed(Key key) => !KeyboardBlocked && KeysPressedThisFrame.Contains(key);
    public static bool IsKeyReleased(Key key) => !KeyboardBlocked && KeysReleasedThisFrame.Contains(key);

    // Raw queries: ignore UI keyboard capture. For UI systems (text fields, console toggle).
    /// <summary>Marks a key press as handled for the rest of this frame (e.g. Escape closing a text field).</summary>
    public static void ConsumeKeyPress(Key key) => KeysPressedThisFrame.Remove(key);

    public static bool IsKeyDownRaw(Key key) => KeysDown.Contains(key);
    public static bool IsKeyPressedRaw(Key key) => KeysPressedThisFrame.Contains(key);
    public static bool IsKeyReleasedRaw(Key key) => KeysReleasedThisFrame.Contains(key);

    /// <summary>Key went down this frame, or is being held long enough to auto-repeat (text editing).</summary>
    public static bool IsKeyRepeatingRaw(Key key, float initialDelay = 0.4f, float interval = 0.035f)
    {
        if (KeysPressedThisFrame.Contains(key)) return true;
        if (!KeysDown.Contains(key) || !KeyDownTimes.TryGetValue(key, out double downAt)) return false;

        double held = FrameTime - downAt;
        if (held < initialDelay) return false;

        // Fire once per interval boundary crossed during this frame
        double previousHeld = held - LastFrameDelta;
        return Math.Floor((held - initialDelay) / interval) != Math.Floor(Math.Max(0, previousHeld - initialDelay) / interval);
    }

    /// <summary>The first key that went down this frame, ignoring UI capture (key rebinding listens with this).</summary>
    public static bool TryGetPressedKeyRaw(out Key key)
    {
        foreach (var k in KeysPressedThisFrame) { key = k; return true; }
        key = Key.Unknown;
        return false;
    }

    /// <summary>The first mouse button that went down this frame (key rebinding listens with this).</summary>
    public static bool TryGetPressedMouseButton(out MouseButton button)
    {
        foreach (var b in MouseButtonsPressedThisFrame) { button = b; return true; }
        button = MouseButton.Unknown;
        return false;
    }

    /// <summary>Feeds a key event as if GLFW had reported it (automation and headless tests; edges clear at the next frame).</summary>
    public static void InjectKey(Key key, bool down)
    {
        if (down) OnKeyDown(null!, key, 0);
        else OnKeyUp(null!, key, 0);
    }

    /// <summary>Feeds a mouse button event as if GLFW had reported it (automation and headless tests).</summary>
    public static void InjectMouseButton(MouseButton button, bool down)
    {
        if (down) OnMouseDown(null!, button);
        else OnMouseUp(null!, button);
    }

    /// <summary>Moves the cursor as if GLFW had reported it, in framebuffer pixels (automation and headless tests).</summary>
    public static void InjectCursor(Vector2 framebufferPosition) => SetMousePosition(framebufferPosition);

    public static bool IsMouseButtonDown(MouseButton button) => MouseButtonsDown.Contains(button);
    public static bool IsMouseButtonPressed(MouseButton button) => MouseButtonsPressedThisFrame.Contains(button);
    public static bool IsMouseButtonReleased(MouseButton button) => MouseButtonsReleasedThisFrame.Contains(button);

    /// <summary>
    /// Tracks OS window focus changes from GLFW: releasing cursor lock immediately when focus is lost (or when the
    /// window starts unfocused) so the game never hijacks the mouse from other applications.
    /// </summary>
    public static void SetWindowFocused(bool focused)
    {
        IsWindowFocused = focused;
        if (!focused)
        {
            KeysDown.Clear();
            MouseButtonsDown.Clear();
            _hasLastCursorPosition = false;
            _pendingMouseDelta = Vector2.Zero;
            MouseDelta = Vector2.Zero;
        }
        ApplyHardwareCursorMode();
    }

    /// <summary>
    /// Maps engine cursor modes onto GLFW cursor input modes:
    /// Normal = GLFW_CURSOR_NORMAL, Hidden = GLFW_CURSOR_HIDDEN, Raw = GLFW_CURSOR_DISABLED + raw mouse motion.
    /// Hardware capture is suppressed whenever the window is unfocused or <see cref="AllowCursorCapture"/> is false.
    /// </summary>
    public static void SetCursorMode(EngineCursorMode mode)
    {
        CursorMode = mode;
        ApplyHardwareCursorMode();
    }

    private static void ApplyHardwareCursorMode()
    {
        if (_primaryMouse == null) return;

        var effective = (IsWindowFocused && AllowCursorCapture) ? CursorMode : EngineCursorMode.Normal;
        var target = effective switch
        {
            EngineCursorMode.Raw => _primaryMouse.Cursor.IsSupported(Silk.NET.Input.CursorMode.Raw)
                ? Silk.NET.Input.CursorMode.Raw
                : Silk.NET.Input.CursorMode.Disabled,
            EngineCursorMode.Hidden => Silk.NET.Input.CursorMode.Hidden,
            _ => Silk.NET.Input.CursorMode.Normal
        };

        if (_primaryMouse.Cursor.CursorMode != target)
            _primaryMouse.Cursor.CursorMode = target;

        // Avoid a large delta spike from the cursor jump when switching modes.
        _hasLastCursorPosition = false;
        _pendingMouseDelta = Vector2.Zero;
    }
}
