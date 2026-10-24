using Asswipe.Shared.Engine.Debug;

namespace Asswipe.Shared.Engine;

public static class EngineMetrics
{
    public static TimeSpan LogicTime { get; set; }
    public static TimeSpan RenderTime { get; set; }

    private static readonly object _lock = new();
    private static List<ClientEntityInspectorItem> _cachedEntities = new();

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
            return new List<ClientEntityInspectorItem>(_cachedEntities);
        }
    }
}