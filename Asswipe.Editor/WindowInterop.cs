using System.Runtime.InteropServices;

namespace Asswipe.Editor;

public static class WindowInterop
{
    private const int GWL_STYLE = -16;

    // Use unchecked to safely define Win32 style flags as native integers
    private static readonly nint WS_CHILD = unchecked((nint)0x40000000L);
    private static readonly nint WS_VISIBLE = unchecked((nint)0x10000000L);
    private static readonly nint WS_POPUP = unchecked((nint)0x80000000L);
    private static readonly nint WS_THICKFRAME = unchecked((nint)0x00040000L);
    private static readonly nint WS_CAPTION = unchecked((nint)0x00C00000L);

    [DllImport("user32.dll", SetLastError = true)]
    static extern nint SetParent(nint hWndChild, nint hWndNewParent);

    [DllImport("user32.dll", SetLastError = true)]
    static extern nint GetWindowLongPtr(nint hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool MoveWindow(nint hWnd, int X, int Y, int nWidth, int nHeight, bool bRepaint);

    public static unsafe void AttachToAvalonia(Silk.NET.Windowing.IWindow silkWindow, nint avaloniaContainerHwnd)
    {
        if (silkWindow.Native?.Win32.HasValue == true)
        {
            nint silkHwnd = silkWindow.Native.Win32.Value.Hwnd;

            // 1. Get current window styles, strip decorations/top-level framing, and add WS_CHILD
            nint style = GetWindowLongPtr(silkHwnd, GWL_STYLE);
            style &= ~unchecked(WS_POPUP | WS_CAPTION | WS_THICKFRAME); // Safely strip flags
            style |= WS_CHILD | WS_VISIBLE;                            // Add child flags
            SetWindowLongPtr(silkHwnd, GWL_STYLE, style);

            // 2. Reparent to Avalonia container handle
            SetParent(silkHwnd, avaloniaContainerHwnd);

            // 3. Size it to fit the host control bounds
            MoveWindow(silkHwnd, 0, 0, 1280, 720, true);
        }
    }
}