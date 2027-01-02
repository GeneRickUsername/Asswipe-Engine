using System.Reflection;
using Arch.Core;
using Arch.Core.Extensions;

namespace Asswipe.Engine; // Match your project namespace

// Custom delegate matching methods that take a ref struct parameter
public delegate void EventDelegate<T>(ref T ev) where T : struct;

/// <summary>A directed handler on any entity: <c>void On(Entity uid, ref TEvent ev)</c>.</summary>
public delegate void DirectedEventDelegate<TEvent>(Entity uid, ref TEvent ev) where TEvent : struct;

/// <summary>A directed handler on entities with a component: <c>void On(Entity&lt;TComp&gt; ent, ref TEvent ev)</c>.</summary>
public delegate void ComponentEventDelegate<TComp, TEvent>(Entity<TComp> ent, ref TEvent ev) where TComp : struct where TEvent : struct;

/// <summary>
/// The local event bus. Methods marked <see cref="EventAttribute">[Event]</see> are found on start-up across all loaded
/// assemblies (including third-party game/mod assemblies) and ordered by <see cref="EventAttribute.Priority"/>,
/// <see cref="EventAttribute.Before"/>, and <see cref="EventAttribute.After"/>.
/// <list type="bullet">
/// <item><c>void On(ref TEvent ev)</c>: a broadcast handler, reached by <see cref="Send{T}"/> (and by
/// <see cref="Raise{T}"/> with <c>broadcast: true</c>).</item>
/// <item><c>void On(Entity&lt;TComp&gt; ent, ref TEvent ev)</c>: a directed handler
/// <c>SubscribeLocalEvent&lt;TComp, TEvent&gt;</c>. <see cref="Raise{T}"/> on an entity reaches it only when the entity has
/// <c>TComp</c>, and hands it the (entity, component) pair.</item>
/// <item><c>void On(Entity uid, ref TEvent ev)</c>: a directed handler for any entity the event is raised on.</item>
/// </list>
/// Third-party modules can also attach or detach dynamic addendum hooks via <see cref="Subscribe{T}"/> / <see cref="Unsubscribe{T}"/>.
/// </summary>
public static class EventBus
{
    private sealed record HandlerEntry(Delegate Handler, Type OwnerType, int Priority, Type[]? Before, Type[]? After, int RegistrationIndex);

    /// <summary>Event type → its broadcast handlers (an <c>EventDelegate&lt;TEvent&gt;[]</c>), sorted by ordering constraints.</summary>
    private static readonly Dictionary<Type, Delegate[]> Subscribers = new();
    private static readonly Dictionary<Type, List<HandlerEntry>> SubscriberEntries = new();

    /// <summary>Event type → its directed handlers (each a <see cref="DirectedEventDelegate{TEvent}"/>), sorted by ordering constraints.</summary>
    private static readonly Dictionary<Type, List<Delegate>> Directed = new();
    private static readonly Dictionary<Type, List<HandlerEntry>> DirectedEntries = new();

    private static bool _isInitialized = false;
    private static int _nextOrderIndex = 0;

    public static void Initialize(IEnumerable<object>? registeredSystems = null)
    {
        if (_isInitialized) return;
        _isInitialized = true;

        int subscriberCount = 0;
        var events = typeof(EventAttribute).Assembly;

        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            // One that doesn't know the attribute has no handlers, and may have types that can't be looked into (a test runner's).
            if (assembly != events && assembly.GetReferencedAssemblies().All(name => name.Name != events.GetName().Name)) continue;
            Type[] types;
            try { types = assembly.GetTypes(); }
            catch { continue; }

            foreach (var type in types)
            {
                var methods = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);

                foreach (var method in methods)
                {
                    var attr = method.GetCustomAttribute<EventAttribute>();
                    if (attr == null) continue;

                    var parameters = method.GetParameters();

                    // Find if we have an active instance for this system type
                    object? targetInstance = null;
                    if (!method.IsStatic && registeredSystems != null)
                    {
                        targetInstance = registeredSystems.FirstOrDefault(s => s.GetType() == type);
                    }

                    if (parameters.Length == 1 && parameters[0].ParameterType.IsByRef)
                    {
                        var eventType = parameters[0].ParameterType.GetElementType()!;
                        if (!method.IsStatic && targetInstance == null) continue; // a system that isn't running
                        RegisterSubscriber(eventType, targetInstance, method, type, attr);
                        subscriberCount++;
                    }
                    else if (parameters.Length == 2 && parameters[1].ParameterType.IsByRef)
                    {
                        if (!method.IsStatic && targetInstance == null) continue; // a system that isn't running
                        if (RegisterDirected(parameters[0].ParameterType, parameters[1].ParameterType.GetElementType()!, targetInstance, method, type, attr))
                            subscriberCount++;
                        else
                            Console.WriteLine($"[EventBus] {type.Name}.{method.Name}: a directed [Event] handler takes (Entity, ref TEvent) or (Entity<TComp>, ref TEvent).");
                    }
                }
            }
        }

        RebuildAllSorted();
        Console.WriteLine($"[EventBus] Initialized with {subscriberCount} event subscribers across loaded assemblies.");
    }

    /// <summary>
    /// Dynamically registers a broadcast addendum hook (for third-party game modules, plugins, or tests).
    /// Lower <paramref name="priority"/> runs first; <paramref name="before"/> and <paramref name="after"/> order relative
    /// to engine system types.
    /// </summary>
    public static void Subscribe<T>(EventDelegate<T> handler, int priority = 0, Type[]? before = null, Type[]? after = null) where T : struct
    {
        var eventType = typeof(T);
        if (!SubscriberEntries.TryGetValue(eventType, out var list))
            SubscriberEntries[eventType] = list = new List<HandlerEntry>();

        Type owner = handler.Method.DeclaringType ?? typeof(EventBus);
        list.Add(new HandlerEntry(handler, owner, priority, before, after, _nextOrderIndex++));
        RebuildBroadcast(eventType);
    }

    /// <summary>Detaches a previously subscribed broadcast handler.</summary>
    public static void Unsubscribe<T>(EventDelegate<T> handler) where T : struct
    {
        var eventType = typeof(T);
        if (!SubscriberEntries.TryGetValue(eventType, out var list)) return;
        list.RemoveAll(e => e.Handler.Equals(handler));
        RebuildBroadcast(eventType);
    }

    /// <summary>Dynamically registers a directed entity event addendum hook.</summary>
    public static void SubscribeDirected<T>(DirectedEventDelegate<T> handler, int priority = 0, Type[]? before = null, Type[]? after = null) where T : struct
    {
        var eventType = typeof(T);
        if (!DirectedEntries.TryGetValue(eventType, out var list))
            DirectedEntries[eventType] = list = new List<HandlerEntry>();

        Type owner = handler.Method.DeclaringType ?? typeof(EventBus);
        list.Add(new HandlerEntry(handler, owner, priority, before, after, _nextOrderIndex++));
        RebuildDirected(eventType);
    }

    public static void UnsubscribeDirected<T>(DirectedEventDelegate<T> handler) where T : struct
    {
        var eventType = typeof(T);
        if (!DirectedEntries.TryGetValue(eventType, out var list)) return;
        list.RemoveAll(e => e.Handler.Equals(handler));
        RebuildDirected(eventType);
    }

    private static void RegisterSubscriber(Type eventType, object? target, MethodInfo method, Type ownerType, EventAttribute attr)
    {
        var delegateType = typeof(EventDelegate<>).MakeGenericType(eventType);
        var del = Delegate.CreateDelegate(delegateType, target, method);
        if (!SubscriberEntries.TryGetValue(eventType, out var list))
            SubscriberEntries[eventType] = list = new List<HandlerEntry>();
        list.Add(new HandlerEntry(del, ownerType, attr.Priority, attr.Before, attr.After, _nextOrderIndex++));
    }

    private static bool RegisterDirected(Type first, Type eventType, object? target, MethodInfo method, Type ownerType, EventAttribute attr)
    {
        if (!eventType.IsValueType) return false;
        MethodInfo? bind;
        if (first == typeof(Entity))
            bind = typeof(EventBus).GetMethod(nameof(BindEntity), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(eventType);
        else if (first.IsGenericType && first.GetGenericTypeDefinition() == typeof(Entity<>))
            bind = typeof(EventBus).GetMethod(nameof(BindComponent), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(first.GetGenericArguments()[0], eventType);
        else
            return false;

        var handler = (Delegate)bind.Invoke(null, new[] { target, method })!;
        if (!DirectedEntries.TryGetValue(eventType, out var list))
            DirectedEntries[eventType] = list = new List<HandlerEntry>();
        list.Add(new HandlerEntry(handler, ownerType, attr.Priority, attr.Before, attr.After, _nextOrderIndex++));
        return true;
    }

    private static void RebuildAllSorted()
    {
        foreach (var eventType in SubscriberEntries.Keys) RebuildBroadcast(eventType);
        foreach (var eventType in DirectedEntries.Keys) RebuildDirected(eventType);
    }

    private static void RebuildBroadcast(Type eventType)
    {
        if (!SubscriberEntries.TryGetValue(eventType, out var list) || list.Count == 0)
        {
            Subscribers.Remove(eventType);
            return;
        }
        var sorted = SortEntries(list);
        var delegateType = typeof(EventDelegate<>).MakeGenericType(eventType);
        var arr = (Delegate[])Array.CreateInstance(delegateType, sorted.Count);
        for (int i = 0; i < sorted.Count; i++) arr[i] = sorted[i].Handler;
        Subscribers[eventType] = arr;
    }

    private static void RebuildDirected(Type eventType)
    {
        if (!DirectedEntries.TryGetValue(eventType, out var list) || list.Count == 0)
        {
            Directed.Remove(eventType);
            return;
        }
        var sorted = SortEntries(list);
        Directed[eventType] = sorted.Select(e => e.Handler).ToList();
    }

    /// <summary>
    /// Topological sort respecting <see cref="EventAttribute.Before"/> / <see cref="EventAttribute.After"/> constraints,
    /// with <see cref="EventAttribute.Priority"/> (ascending) and registration order as deterministic tie-breakers.
    /// </summary>
    private static List<HandlerEntry> SortEntries(List<HandlerEntry> entries)
    {
        int n = entries.Count;
        if (n <= 1) return new List<HandlerEntry>(entries);

        var edges = new List<int>[n];
        var inDeg = new int[n];
        for (int i = 0; i < n; i++) edges[i] = new List<int>();

        for (int i = 0; i < n; i++)
        {
            var a = entries[i];
            if (a.Before != null)
            {
                for (int j = 0; j < n; j++)
                {
                    if (i == j) continue;
                    if (Array.IndexOf(a.Before, entries[j].OwnerType) >= 0)
                    {
                        edges[i].Add(j);
                        inDeg[j]++;
                    }
                }
            }
            if (a.After != null)
            {
                for (int j = 0; j < n; j++)
                {
                    if (i == j) continue;
                    if (Array.IndexOf(a.After, entries[j].OwnerType) >= 0)
                    {
                        edges[j].Add(i);
                        inDeg[i]++;
                    }
                }
            }
        }

        // Kahn's algorithm with priority + registration order tie-breaking
        var ready = new List<int>();
        for (int i = 0; i < n; i++) if (inDeg[i] == 0) ready.Add(i);

        int CompareReady(int lhs, int rhs)
        {
            int p = entries[lhs].Priority.CompareTo(entries[rhs].Priority);
            return p != 0 ? p : entries[lhs].RegistrationIndex.CompareTo(entries[rhs].RegistrationIndex);
        }

        var result = new List<HandlerEntry>(n);
        var placed = new bool[n];
        while (ready.Count > 0)
        {
            ready.Sort(CompareReady);
            int cur = ready[0];
            ready.RemoveAt(0);
            placed[cur] = true;
            result.Add(entries[cur]);
            foreach (int next in edges[cur])
            {
                if (--inDeg[next] == 0) ready.Add(next);
            }
        }

        // Fallback if a user introduced a Before/After cycle: append remaining in priority order
        if (result.Count < n)
        {
            var rem = new List<int>();
            for (int i = 0; i < n; i++) if (!placed[i]) rem.Add(i);
            rem.Sort(CompareReady);
            foreach (int idx in rem) result.Add(entries[idx]);
        }

        return result;
    }

    private static DirectedEventDelegate<TEvent> BindEntity<TEvent>(object? target, MethodInfo method) where TEvent : struct =>
        (DirectedEventDelegate<TEvent>)Delegate.CreateDelegate(typeof(DirectedEventDelegate<TEvent>), target, method);

    private static DirectedEventDelegate<TEvent> BindComponent<TComp, TEvent>(object? target, MethodInfo method) where TComp : struct where TEvent : struct
    {
        var typed = (ComponentEventDelegate<TComp, TEvent>)Delegate.CreateDelegate(typeof(ComponentEventDelegate<TComp, TEvent>), target, method);
        return (Entity uid, ref TEvent ev) =>
        {
            if (uid.Has<TComp>()) typed(new Entity<TComp>(uid), ref ev);
        };
    }

    /// <summary>
    /// Raises <paramref name="ev"/> on <paramref name="target"/>: every directed handler for <typeparamref name="T"/> whose
    /// component the entity has runs, in ordered priority, each seeing what the one before left in the event. With
    /// <paramref name="broadcast"/> the broadcast handlers (<see cref="Send{T}"/>) run afterwards too.
    /// </summary>
    public static void Raise<T>(Entity target, ref T ev, bool broadcast = false) where T : struct
    {
        if (target != Entity.Null && target.IsAlive() && Directed.TryGetValue(typeof(T), out var list))
        {
            for (int i = 0; i < list.Count; i++)
            {
                ((DirectedEventDelegate<T>)list[i])(target, ref ev);
                if (!target.IsAlive()) break; // a handler deleted it
            }
        }
        if (broadcast) Send(ref ev);
    }

    /// <summary>
    /// Invokes every subscriber in priority / Before-After order. Handlers take the event by <c>ref</c>: the value a
    /// handler leaves is what the next handler receives and what the caller sees afterwards.
    /// </summary>
    public static void Send<T>(ref T ev) where T : struct
    {
        if (!Subscribers.TryGetValue(typeof(T), out var handlers)) return;
        foreach (var handler in (EventDelegate<T>[])handlers) handler(ref ev);
    }
}
