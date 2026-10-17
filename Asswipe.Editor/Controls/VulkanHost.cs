using System;
using System.Runtime.InteropServices;
using Avalonia.Input;
using Avalonia.Controls;
using Avalonia.Platform;
using Asswipe.Client.Engine;

namespace Asswipe.Editor.Controls;

public class VulkanHost : NativeControlHost
{
    public static nint InstanceHwnd { get; private set; }
    private nint _parentWindowHwnd;

    [DllImport("user32.dll")]
    static extern nint SetFocus(nint hWnd);

    public VulkanHost()
    {
        Focusable = true;
    }

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        var handle = base.CreateNativeControlCore(parent);
        InstanceHwnd = handle.Handle;
        _parentWindowHwnd = parent.Handle;
        return handle;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        // Force Win32 focus to the child HWND so it accepts inputs properly
        if (InstanceHwnd != IntPtr.Zero)
        {
            SetFocus(InstanceHwnd);
        }
        Focus();

        var point = e.GetCurrentPoint(this);
        var btn = point.Properties.IsLeftButtonPressed ? MouseButton.Left :
                  point.Properties.IsRightButtonPressed ? MouseButton.Right : MouseButton.Middle;
        Input.SetMouseButton(btn, true);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var point = e.GetCurrentPoint(this);
        var btn = point.Properties.IsLeftButtonPressed ? MouseButton.Left :
                  point.Properties.IsRightButtonPressed ? MouseButton.Right : MouseButton.Middle;
        Input.SetMouseButton(btn, false);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pos = e.GetPosition(this);
        Input.FeedMousePosition(new System.Numerics.Vector2((float)pos.X, (float)pos.Y));

        // Compute delta from center or previous frame if needed
        var delta = e.GetCurrentPoint(this).Position;
        Input.FeedMouseDelta(new System.Numerics.Vector2((float)delta.X, (float)delta.Y));
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        Input.SetKey(e.Key, true);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        Input.SetKey(e.Key, false);
    }
}