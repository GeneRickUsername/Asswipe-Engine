using Asswipe.Shared.Engine.Visualizer;

namespace Asswipe.Shared.Engine;

public static class EngineMetrics
{
    public static TimeSpan LogicTime { get; set; }
    public static TimeSpan RenderTime { get; set; }

    private static readonly object _lock = new();
    private static List<ClientEntityInspectorItem> _cachedEntities = new();
    private static int _requestedInspectorEntityId;
    public static int RequestedInspectorEntityId
    {
        get => Volatile.Read(ref _requestedInspectorEntityId);
        set => Volatile.Write(ref _requestedInspectorEntityId, value);
    }
    private static long _inspectorAsked = long.MinValue / 2;

    /// <summary>Whether anything read the entity list in the last two seconds. The list is only built while it is read.</summary>
    public static bool InspectorOpen => Environment.TickCount64 - Volatile.Read(ref _inspectorAsked) < 2000;

    public static void SetInspectorEntities(List<ClientEntityInspectorItem> entities)
    {
        lock (_lock)
        {
            _cachedEntities = entities;
        }
    }

    public static List<ClientEntityInspectorItem> GetInspectorEntities()
    {
        Volatile.Write(ref _inspectorAsked, Environment.TickCount64);
        lock (_lock)
        {
            return new(_cachedEntities);
        }
    }
}