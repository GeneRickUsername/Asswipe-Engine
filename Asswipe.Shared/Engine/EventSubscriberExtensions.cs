using System.Reflection;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Engine.Network;
using LiteNetLib;

namespace Asswipe.Engine;

public static class EventSubscriberExtensions
{
    public static void AutoRegisterEvents(this NetworkMessageManager netManager, EntitySystem system)
    {
        var systemType = system.GetType();
        var methods = systemType.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        foreach (var method in methods)
        {
            if (method.GetCustomAttribute<SubscribeLocalEventAttribute>() == null)
                continue;

            var parameters = method.GetParameters();
            Type? messageType = null;
            bool takesPeer = false;

            // Inspect method parameters to find the INetworkMessage struct and whether it wants the NetPeer
            foreach (var p in parameters)
            {
                if (typeof(INetworkMessage).IsAssignableFrom(p.ParameterType))
                {
                    messageType = p.ParameterType;
                }
                else if (p.ParameterType == typeof(NetPeer))
                {
                    takesPeer = true;
                }
            }

            if (messageType == null) continue;

            // Use reflection to invoke our generic binder helper for this specific message struct type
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
            // Signature: void Method(NetPeer? peer, TMessage msg)
            handler = (Action<NetPeer?, T>)Delegate.CreateDelegate(typeof(Action<NetPeer?, T>), system, method);
        }
        else
        {
            // Signature: void Method(TMessage msg) (ignores peer argument)
            var directAction = (Action<T>)Delegate.CreateDelegate(typeof(Action<T>), system, method);
            handler = (peer, msg) => directAction(msg);
        }

        netManager.Subscribe(handler);
    }
}