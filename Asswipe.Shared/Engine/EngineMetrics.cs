using Asswipe.Shared.Engine.Visualizer;

namespace Asswipe.Shared.Engine;

public static class EngineMetrics
{
    public static TimeSpan LogicTime { get; set; }
    public static TimeSpan RenderTime { get; set; }

    private static readonly object _lock = new();
    private static List<ClientEntityInspectorItem> _cachedEntities = new();
    private static ulong _requestedInspectorEntityId;
    public static ulong RequestedInspectorEntityId
    {
        get => Volatile.Read(ref _requestedInspectorEntityId);
        set => Volatile.Write(ref _requestedInspectorEntityId, value);
    }
    public static void SetInspectorEntities(List<ClientEntityInspectorItem> entities)
    {
        lock (_lock)
        {
            _cachedEntities = entities;
        }
    }

    public static List<ClientEntityInspectorItem> GetInspectorEntities()
    {
        lock (_lock)
        {
            return new(_cachedEntities);
        }
    }
}