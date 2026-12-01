using System;
using System.Numerics;
using System.Threading;
using Asswipe.Client;
using Asswipe.Client.Engine;
using Asswipe.Editor.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;

namespace Asswipe.Editor.Views;

public partial class MainWindow : Window
{
    private Thread? _engineThread;
    private GameApp? _gameApp;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = new MainViewModel();
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        // Start the engine on a background thread so it doesn't freeze the UI
        _engineThread = new Thread(() =>
        {
            nint hwnd = IntPtr.Zero;

            // Wait until the VulkanHost control has finished initializing and populated InstanceHwnd
            while (hwnd == IntPtr.Zero && !_isClosingCheck)
            {
                Avalonia.Threading.Dispatcher.UIThread.Invoke(() =>
                {
                    hwnd = Controls.VulkanHost.InstanceHwnd;
                    Input.InstanceHwnd = hwnd;
                });

                if (hwnd == IntPtr.Zero)
                {
                    Thread.Sleep(10);
                }
            }

            if (hwnd != IntPtr.Zero)
            {
                // Initialize GameApp with Avalonia's panel handle and initial size
                _gameApp = new GameApp(hwnd, 1280, 720);
                _gameApp.InitializeAndRun();
            }
        })
        {
            IsBackground = true,
            Name = "Vulkan_Engine_Thread"
        };
        _engineThread.Start();
    }

    private bool _isClosingCheck = false;

    protected override void OnClosed(EventArgs e)
    {
        _isClosingCheck = true;
        base.OnClosed(e);

        // Ensure clean shutdown when the editor window closes
        _gameApp?.Dispose();
    }

    // Inside VulkanHost.axaml.cs (or MainWindow.axaml.cs)
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        Input.AddScrollDelta(new Vector2((float)e.Delta.X, (float)e.Delta.Y));
    }
}