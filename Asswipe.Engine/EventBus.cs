using System.Reflection;
using System.Runtime.CompilerServices;

namespace Asswipe.Engine; // Match your project namespace

// Custom delegate matching methods that take a ref struct parameter
public delegate void EventDelegate<T>(ref T ev) where T : struct;

public static class EventBus
{
    private static readonly Dictionary<Type, List<(object? Target, MethodInfo Method)>> Subscribers = new();
    private static bool _isInitialized = false;

    public static void Initialize(IEnumerable<object>? registeredSystems = null)
    {
        if (_isInitialized) return;
        _isInitialized = true;

        int subscriberCount = 0;

        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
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
                        if (parameters.Length == 1 && parameters[0].ParameterType.IsByRef)
                        {
                            var eventType = parameters[0].ParameterType.GetElementType()!;

                            // Find if we have an active instance for this system type
                            object? targetInstance = null;
                            if (!method.IsStatic && registeredSystems != null)
                            {
                                targetInstance = registeredSystems.FirstOrDefault(s => s.GetType() == type);
                            }

                            RegisterSubscriber(eventType, targetInstance, method);
                            subscriberCount++;
                        }
                    }
                }
            }
        }

        Console.WriteLine($"[EventBus] Initialized with {subscriberCount} event subscribers across loaded assemblies.");
    }

    private static void RegisterSubscriber(Type eventType, object? target, MethodInfo method)
    {
        if (!Subscribers.ContainsKey(eventType))
        {
            Subscribers[eventType] = new List<(object?, MethodInfo)>();
        }

        Subscribers[eventType].Add((target, method));
    }

    /// <summary>
    /// Invokes every subscriber in registration order. Handlers take the event by <c>ref</c>: the value a handler leaves
    /// is what the next handler receives and what the caller sees afterwards (one boxed copy per send, not per handler).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Send<T>(ref T ev) where T : struct
    {
        if (!Subscribers.TryGetValue(typeof(T), out var list) || list.Count == 0)
            return;

        object[] args = { ev };

        foreach (var (target, method) in list)
        {
            if (method.IsStatic)
                method.Invoke(null, args);
            else if (target != null)
                method.Invoke(target, args);
        }

        ev = (T)args[0];
    }
}
