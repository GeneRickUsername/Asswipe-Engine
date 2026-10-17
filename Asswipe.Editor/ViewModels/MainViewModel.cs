using System;
using System.Threading.Tasks;
using Asswipe.Shared.Engine;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Asswipe.Editor.ViewModels;

public partial class MainViewModel : ObservableObject
{
    [ObservableProperty]
    private string _logicFpsText = "0.0 FPS (0.00 ms)";

    [ObservableProperty]
    private string _renderFpsText = "0.0 FPS (0.00 ms)";

    public MainViewModel()
    {
        _ = StartMetricsLoop();
    }

    private async Task StartMetricsLoop()
    {
        while (true)
        {
            float logicDt = EngineMetrics.LogicDeltaTime;
            float renderDt = EngineMetrics.RenderDeltaTime;

            LogicFpsText = $"{1.0f / Math.Max(logicDt, 0.0001f):F1} ({logicDt * 1000.0f:F2} ms)";
            RenderFpsText = $"{1.0f / Math.Max(renderDt, 0.0001f):F1} ({renderDt * 1000.0f:F2} ms)";

            await Task.Delay(100);
        }
    }
}