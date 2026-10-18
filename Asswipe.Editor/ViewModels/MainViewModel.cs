using System;
using System.Threading.Tasks;
using Asswipe.Shared.Engine;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Asswipe.Editor.ViewModels;

public partial class MainViewModel : ObservableObject
{
    [ObservableProperty]
    private string _logicFpsText = "0.0 FPS (0.00 ms)";

    [ObservableProperty]
    private string _renderFpsText = "0.0 FPS (0.00 ms)";

    [ObservableProperty]
    private bool _isStartupScreenVisible = true;

    public MainViewModel()
    {
        _ = StartMetricsLoop();
    }

    private async Task StartMetricsLoop()
    {
        while (true)
        {
            double logicDt = EngineMetrics.LogicTime.TotalMilliseconds;
            double renderDt = EngineMetrics.LogicTime.TotalMilliseconds;

            LogicFpsText = $"{1000.0f / Math.Max(logicDt, 0.0001f):F1} ({logicDt :F2} ms)";
            RenderFpsText = $"{1000.0f / Math.Max(renderDt, 0.0001f):F1} ({renderDt :F2} ms)";

            await Task.Delay(100);
        }
    }

    [RelayCommand]
    private void OpenServerBrowser()
    {
        // TODO: Open server browser dialog or view
    }

    [RelayCommand]
    private void OpenSettings()
    {
        // TODO: Open settings page or flyout
    }

    [RelayCommand]
    private void ExitGame()
    {
        Environment.Exit(0);
    }

    // Call this method when your network layer successfully connects to a server
    public void OnConnectedToServer()
    {
        IsStartupScreenVisible = false;
    }
}