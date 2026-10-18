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
}