using System;
using System.Collections.ObjectModel;
using System.Net;
using System.Threading.Tasks;
using Arch.Core;
using Asswipe.Client.Services;
using Asswipe.Editor.Models;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Engine.Visualizer;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiteNetLib;
using LiteNetLib.Utils;

namespace Asswipe.Editor.ViewModels;

public sealed record EditorToolOption(string Id, string Title, string Description);

public partial class MainViewModel : ObservableObject
{
    private NetManager? _netClient;
    private const string AppConnectionKey = "AsswipeEngine_Key";
    private const int DiscoveryPort = 7777;

    public ClientConnectionState ConnectionState { get; } = new();

    [ObservableProperty]
    private string _logicFpsText = "0.0 FPS (0.00 ms)";

    [ObservableProperty]
    private string _renderFpsText = "0.0 FPS (0.00 ms)";

    [ObservableProperty]
    private bool _isStartupScreenVisible = true;

    [ObservableProperty]
    private bool _isServerBrowserOpen = false;

    [ObservableProperty]
    private bool _isEditorMenuOpen = false;

    [ObservableProperty]
    private string? _activeEditorId;

    [ObservableProperty]
    private ServerInfo? _selectedServer;

    [ObservableProperty]
    private ClientEntityInspectorItem? _selectedClientEntity;

    public ObservableCollection<ServerInfo> Servers { get; } = new();

    public ObservableCollection<EditorToolOption> AvailableEditors { get; } = new()
    {
        new EditorToolOption("ranged_weapon", "Ranged Weapon Editor", "Edit firearm, bow, and crossbow YAML prototypes"),
        new EditorToolOption("animation", "Animation Editor", "Inspect and edit skeletal rigs, bones, and poses")
    };

    public World? World;

    public MainViewModel()
    {
        InitializeNetworking();
        _ = StartMetricsLoop();
    }

    private async Task StartMetricsLoop()
    {
        while (true)
        {
            double logicDt = EngineMetrics.LogicTime.TotalMilliseconds;
            double renderDt = EngineMetrics.RenderTime.TotalMilliseconds;

            LogicFpsText = $"{1000.0f / Math.Max(logicDt, 0.0001f):F1} ({logicDt:F2} ms)";
            RenderFpsText = $"{1000.0f / Math.Max(renderDt, 0.0001f):F1} ({renderDt:F2} ms)";

            RefreshClientInspector();
            _netClient?.PollEvents();
            await Task.Delay(15);
        }
    }

    [RelayCommand]
    private void OpenServerBrowser()
    {
        IsEditorMenuOpen = false;
        ActiveEditorId = null;
        IsServerBrowserOpen = true;
        _ = RefreshServerListAsync();
    }

    [RelayCommand]
    private void CloseServerBrowser()
    {
        IsServerBrowserOpen = false;
    }

    [RelayCommand]
    private void OpenEditorMenu()
    {
        IsServerBrowserOpen = false;
        ActiveEditorId = null;
        IsEditorMenuOpen = true;
    }

    [RelayCommand]
    private void CloseEditorMenu()
    {
        IsEditorMenuOpen = false;
        ActiveEditorId = null;
    }

    [RelayCommand]
    private void LaunchEditor(string? editorId)
    {
        if (string.IsNullOrWhiteSpace(editorId))
            return;

        IsServerBrowserOpen = false;
        ActiveEditorId = editorId;
    }

    [RelayCommand]
    private void BackToEditorList()
    {
        ActiveEditorId = null;
    }

    [RelayCommand]
    private async Task RefreshServerListAsync()
    {
        Servers.Clear();

        if (_netClient != null && _netClient.IsRunning)
        {
            var writer = new NetDataWriter();
            writer.Put("DISCOVER_REQUEST");
            _netClient.SendUnconnectedMessage(writer, new IPEndPoint(IPAddress.Broadcast, DiscoveryPort));
        }

        await Task.Delay(800);
    }

    [RelayCommand]
    private void ConnectToServer(ServerInfo? server)
    {
        if (server == null || _netClient == null) return;

        var parts = server.Address.Split(':');
        string ip = parts[0];
        int port = parts.Length > 1 && int.TryParse(parts[1], out int p) ? p : 7777;

        var writer = new NetDataWriter();
        writer.Put(AppConnectionKey);

        _netClient.Connect(ip, port, writer);
    }

    [RelayCommand]
    private void OpenSettings() { /* TODO */ }

    [RelayCommand]
    private void ExitGame() => Environment.Exit(0);
}