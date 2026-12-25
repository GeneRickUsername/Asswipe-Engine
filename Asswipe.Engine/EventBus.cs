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
/// The local event bus. Methods marked <see cref="EventAttribute">[Event]</see> are found on start-up; what they take
/// decides how they are reached:
/// <list type="bullet">
/// <item><c>void On(ref TEvent ev)</c>: a broadcast handler, reached by <see cref="Send{T}"/> (and by
/// <see cref="Raise{T}"/> with <c>broadcast: true</c>).</item>
/// <item><c>void On(Entity&lt;TComp&gt; ent, ref TEvent ev)</c>: a directed handler, like SS14's
/// <c>SubscribeLocalEvent&lt;TComp, TEvent&gt;</c>. <see cref="Raise{T}"/> on an entity reaches it only when the entity has
/// <c>TComp</c>, and hands it the (entity, component) pair.</item>
/// <item><c>void On(Entity uid, ref TEvent ev)</c>: a directed handler for any entity the event is raised on.</item>
/// </list>
/// </summary>
public static class EventBus
{
    /// <summary>Event type → its broadcast handlers (an <c>EventDelegate&lt;TEvent&gt;[]</c>), in registration order. Bound once at
    /// start-up: calling through reflection boxed every event and cost more than most handlers do.</summary>
    private static readonly Dictionary<Type, Delegate[]> Subscribers = new();
    /// <summary>Event type → its directed handlers (each a <see cref="DirectedEventDelegate{TEvent}"/>), in registration order.</summary>
    private static readonly Dictionary<Type, List<Delegate>> Directed = new();
    private static bool _isInitialized = false;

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
                    if (Attribute.IsDefined(method, typeof(EventAttribute)))
                    {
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
                            RegisterSubscriber(eventType, targetInstance, method);
                            subscriberCount++;
                        }
                        else if (parameters.Length == 2 && parameters[1].ParameterType.IsByRef)
                        {
                            if (!method.IsStatic && targetInstance == null) continue; // a system that isn't running
                            if (RegisterDirected(parameters[0].ParameterType, parameters[1].ParameterType.GetElementType()!, targetInstance, method))
                                subscriberCount++;
                            else
                                Console.WriteLine($"[EventBus] {type.Name}.{method.Name}: a directed [Event] handler takes (Entity, ref TEvent) or (Entity<TComp>, ref TEvent).");
                        }
                    }
                }
            }
        }

        Console.WriteLine($"[EventBus] Initialized with {subscriberCount} event subscribers across loaded assemblies.");
    }

    private static void RegisterSubscriber(Type eventType, object? target, MethodInfo method)
    {
        var type = typeof(EventDelegate<>).MakeGenericType(eventType);
        int count = Subscribers.TryGetValue(eventType, out var old) ? old.Length : 0;
        var handlers = (Delegate[])Array.CreateInstance(type, count + 1);
        old?.CopyTo(handlers, 0);
        handlers[count] = Delegate.CreateDelegate(type, target, method);
        Subscribers[eventType] = handlers;
    }

    private static bool RegisterDirected(Type first, Type eventType, object? target, MethodInfo method)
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
        if (!Directed.TryGetValue(eventType, out var list)) Directed[eventType] = list = new List<Delegate>();
        list.Add(handler);
        return true;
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
    /// component the entity has runs, in registration order, each seeing what the one before left in the event. With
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
    /// Invokes every subscriber in registration order. Handlers take the event by <c>ref</c>: the value a handler leaves
    /// is what the next handler receives and what the caller sees afterwards.
    /// </summary>
    public static void Send<T>(ref T ev) where T : struct
    {
        if (!Subscribers.TryGetValue(typeof(T), out var handlers)) return;
        foreach (var handler in (EventDelegate<T>[])handlers) handler(ref ev);
    }
}
