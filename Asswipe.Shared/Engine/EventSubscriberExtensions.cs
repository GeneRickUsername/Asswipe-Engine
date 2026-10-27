using System.Reflection;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network;
using LiteNetLib;

namespace Asswipe.Engine;

public static class EventSubscriberExtensions
{
    /// <summary>
    /// SS14-style global scanner: Scans an assembly for all EntitySystem instances active in the world 
    /// and automatically registers their [SubscribeLocalEvent] handlers in one go.
    /// </summary>
    public static void AutoRegisterAllEntitySystems(this NetworkMessageManager netManager, SystemRegistry system, Assembly assembly)
    {
        // Find all concrete EntitySystem types in the assembly
        var systemTypes = assembly.GetTypes()
            .Where(t => typeof(EntitySystem).IsAssignableFrom(t) && !t.IsAbstract && !t.IsInterface);

        foreach (var sysType in systemTypes)
        {
            if (system.TryGetSystem(sysType) is { } systemInstance)
                netManager.AutoRegisterEvents(systemInstance);
        }
    }

    /// <summary>
    /// Automatically discovers and registers all [SubscribeNetworkEvent] methods for a specific EntitySystem.
    /// </summary>
    public static void AutoRegisterEvents(this NetworkMessageManager netManager, EntitySystem system)
    {
        var systemType = system.GetType();

        // Guard: Ensure this strictly operates on EntitySystem subclasses
        if (!typeof(EntitySystem).IsAssignableFrom(systemType))
        {
            throw new ArgumentException($"Type '{systemType.Name}' is not an EntitySystem and cannot register network events.");
        }

        var methods = systemType.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        foreach (var method in methods)
        {
            if (method.GetCustomAttribute<SubscribeNetworkEventAttribute>() == null)
                continue;

            var parameters = method.GetParameters();
            Type? messageType = null;
            bool takesPeer = false;

            foreach (var p in parameters)
            {
                if (typeof(INetworkMessage).IsAssignableFrom(p.ParameterType))
                {
                    messageType = p.ParameterType;
                }
                else if (p.ParameterType == typeof(NetPeer) || p.ParameterType == typeof(NetPeer))
                {
                    takesPeer = true;
                }
            }

            if (messageType == null) continue;

            var bindMethod = typeof(EventSubscriberExtensions)
                .GetMethod(nameof(BindHandler), BindingFlags.NonPublic | BindingFlags.Static)
                ?.MakeGenericMethod(messageType);

            bindMethod?.Invoke(null, new object[] { netManager, system, method, takesPeer });
        }
    }

    private static void BindHandler<T>(NetworkMessageManager netManager, EntitySystem system, MethodInfo method, bool takesPeer) where T : INetworkMessage
    {
        Action<NetPeer?, T> handler;

        if (takesPeer)
        {
            handler = (Action<NetPeer?, T>)Delegate.CreateDelegate(typeof(Action<NetPeer?, T>), system, method);
        }
        else
        {
            var directAction = (Action<T>)Delegate.CreateDelegate(typeof(Action<T>), system, method);
            handler = (peer, msg) => directAction(msg);
        }

        netManager.Subscribe(handler);
    }
}