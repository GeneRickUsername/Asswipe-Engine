using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia.Input;
using Avalonia.Threading;

namespace Asswipe.Client.Engine;

public static class Input
{
    public static nint InstanceHwnd;

    private static readonly HashSet<Key> KeysDown = new();
    private static readonly HashSet<Key> KeysDownPrevious = new();

    private static readonly HashSet<MouseButton> MouseButtonsDown = new();
    private static readonly HashSet<MouseButton> MouseButtonsDownPrevious = new();

    public static Vector2 MousePosition { get; private set; }
    public static Vector2 NormalizedMouseNDC { get; private set; }
    public static Vector2 MouseDelta { get; private set; }
    public static Vector2 ScrollDelta { get; private set; }

    private static bool _isRawInputActive = false;
    private static Vector2 _pendingScrollDelta;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern bool ScreenToClient(nint hWnd, ref POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(nint hWnd, ref POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(nint hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern int ShowCursor(bool bShow);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    // --- PER-FRAME UPDATE (Polls Win32 Directly) ---
    public static void Update()
    {
        KeysDownPrevious.Clear();
        foreach (var key in KeysDown)
            KeysDownPrevious.Add(key);

        MouseButtonsDownPrevious.Clear();
        foreach (var btn in MouseButtonsDown)
            MouseButtonsDownPrevious.Add(btn);

        KeysDown.Clear();
        MouseButtonsDown.Clear();

        // If instance handle is invalid, skip input polling
        if (InstanceHwnd == IntPtr.Zero) return;

        // Check if the mouse cursor is currently within the client bounds of our game viewport
        bool isMouseOverViewport = IsCursorOverViewport();

        // If raw mode is active BUT the user moved their mouse outside the game view (e.g. to the Inspector panel),
        // we temporarily suspend locking/warping so they can use the editor UI freely.
        bool shouldProcessGameInput = _isRawInputActive && isMouseOverViewport;

        // 1. Poll Keyboard via Win32 GetAsyncKeyState (only if viewport or editor has focus)
        CheckKey(Key.W, 0x57);
        CheckKey(Key.S, 0x53);
        CheckKey(Key.A, 0x41);
        CheckKey(Key.D, 0x44);
        CheckKey(Key.Space, 0x20);      // VK_SPACE
        CheckKey(Key.LeftCtrl, 0xA2);   // VK_LCONTROL
        CheckKey(Key.Escape, 0x1B);     // VK_ESCAPE

        // 2. Poll Mouse Buttons
        CheckMouseButton(MouseButton.Left, 0x01);   // VK_LBUTTON
        CheckMouseButton(MouseButton.Right, 0x02);  // VK_RBUTTON
        CheckMouseButton(MouseButton.Middle, 0x04); // VK_MBUTTON

        // 3. Poll Mouse Position & Compute Delta
        if (GetCursorPos(out POINT pt))
        {
            POINT clientPt = pt;
            ScreenToClient(InstanceHwnd, ref clientPt);
            MousePosition = new Vector2(clientPt.X, clientPt.Y);

            if (GetClientRect(InstanceHwnd, out RECT clientRect))
            {
                int clientWidth = clientRect.Right - clientRect.Left;
                int clientHeight = clientRect.Bottom - clientRect.Top;

                if (clientWidth > 0 && clientHeight > 0)
                {
                    // Map [0..width] -> [-1..1] (Left to Right)
                    float ndcX = (2.0f * clientPt.X / clientWidth) - 1.0f;

                    // Map [0..height] -> [1..-1] (Top to Bottom, inverted so +Y is Up)
                    float ndcY = 1.0f - (2.0f * clientPt.Y / clientHeight);

                    NormalizedMouseNDC = new Vector2(ndcX, ndcY);

                    if (shouldProcessGameInput)
                    {
                        POINT centerPoint = new POINT { X = clientWidth / 2, Y = clientHeight / 2 };
                        ClientToScreen(InstanceHwnd, ref centerPoint);

                        // Compute delta relative to center
                        MouseDelta = new Vector2(
                            pt.X - centerPoint.X,
                            pt.Y - centerPoint.Y
                        );

                        // Warp back to center
                        SetCursorPos(centerPoint.X, centerPoint.Y);
                    }
                    else
                    {
                        MouseDelta = Vector2.Zero;
                    }
                }
            }
        }
        ScrollDelta = _pendingScrollDelta;
        _pendingScrollDelta = Vector2.Zero;
    }

    public static void AddScrollDelta(Vector2 delta)
    {
        _pendingScrollDelta += delta;
    }

    private static bool IsCursorOverViewport()
    {
        if (GetCursorPos(out POINT pt) && GetClientRect(InstanceHwnd, out RECT clientRect))
        {
            POINT topLeft = new POINT { X = clientRect.Left, Y = clientRect.Top };
            POINT bottomRight = new POINT { X = clientRect.Right, Y = clientRect.Bottom };

            ClientToScreen(InstanceHwnd, ref topLeft);
            ClientToScreen(InstanceHwnd, ref bottomRight);

            return pt.X >= topLeft.X && pt.X <= bottomRight.X &&
                   pt.Y >= topLeft.Y && pt.Y <= bottomRight.Y;
        }
        return false;
    }

    private static void CheckKey(Key avaloniaKey, int vkCode)
    {
        if ((GetAsyncKeyState(vkCode) & 0x8000) != 0)
        {
            KeysDown.Add(avaloniaKey);
        }
    }

    private static void CheckMouseButton(MouseButton mouseButton, int vkCode)
    {
        if ((GetAsyncKeyState(vkCode) & 0x8000) != 0)
        {
            MouseButtonsDown.Add(mouseButton);
        }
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

        // ShowCursor must be invoked safely on Avalonia's UI thread message queue to apply globally
        Dispatcher.UIThread.Invoke(() =>
        {
            if (mode == EngineCursorMode.Raw || mode == EngineCursorMode.Hidden)
            {
                // Loop to ensure visibility counter drops below zero if it was incremented multiple times
                while (ShowCursor(false) >= 0) { }
            }
            else
            {
                // Loop to restore visibility counter back to visible state
                while (ShowCursor(true) < 0) { }
            }
        });
    }
}
