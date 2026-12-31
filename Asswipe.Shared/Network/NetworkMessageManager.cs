using System.Reflection;
using LiteNetLib;
using LiteNetLib.Utils;

namespace Asswipe.Shared.Network;

public class NetworkMessageManager : EngineClass
{
    private readonly Dictionary<ushort, Func<INetworkMessage>> _factories = new();
    private readonly Dictionary<Type, ushort> _typeToId = new();
    private readonly Dictionary<Type, Delegate> _handlers = new();

    public NetworkClock Clock { get; } = new();
    /// <summary>While a message is handled: the server time its sender stamped it with.</summary>
    public TimeSpan SentAt { get; private set; }

    /// <summary>
    /// Scans an assembly for all INetworkMessage types, sorts them deterministically, and registers them.
    /// </summary>
    public void RegisterAllMessages(Assembly assembly)
    {
        var messageTypes = assembly.GetTypes()
            .Where(t => typeof(INetworkMessage).IsAssignableFrom(t) && !t.IsInterface && !t.IsAbstract)
            .OrderBy(t => t.FullName, StringComparer.Ordinal); // Ensures identical ordering on client & server

        ushort id = 0;
        foreach (var type in messageTypes)
        {
            // Use reflection to call our generic registration helper for each discovered type
            var method = GetType()
                .GetMethod(nameof(RegisterSingle), BindingFlags.NonPublic | BindingFlags.Instance)
                ?.MakeGenericMethod(type);

            method?.Invoke(this, new object[] { id });
            id++;
        }
    }

    private void RegisterSingle<T>(ushort messageId) where T : INetworkMessage, new()
    {
        _typeToId[typeof(T)] = messageId;
        _factories[messageId] = () => new T();
    }

    // Subscribe a handler to a specific network message type
    public void Subscribe<T>(Action<NetPeer?, T> handler) where T : INetworkMessage
    {
        var type = typeof(T);
        if (_handlers.TryGetValue(type, out var existing))
        {
            _handlers[type] = Delegate.Combine(existing, handler);
        }
        else
        {
            _handlers[type] = handler;
        }
    }

    public void SendMessage(NetManager netManager, NetPeer? peer, INetworkMessage message, DeliveryMethod deliveryMethod = DeliveryMethod.ReliableOrdered)
    {
        var concreteType = message.GetType();

        // Dynamically find and invoke the generic SendMessage<T> method using the concrete struct type
        var genericMethod = GetType()
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .First(m => m.Name == nameof(SendMessage) && m.IsGenericMethod && m.GetParameters().Length == 4)
            .MakeGenericMethod(concreteType);

        genericMethod.Invoke(this, new object?[] { netManager, peer, message, deliveryMethod });
    }

    public void SendMessage<T>(NetManager netManager, NetPeer? peer, T message, DeliveryMethod deliveryMethod = DeliveryMethod.ReliableOrdered) where T : INetworkMessage
    {
        if (!_typeToId.TryGetValue(typeof(T), out ushort messageId))
        {
            throw new InvalidOperationException($"Network message type {typeof(T).Name} is not registered!");
        }

        var writer = new NetDataWriter();
        // Same framing both ways: a PacketType byte first (the receivers route on it), then the message id and the time.
        writer.Put((byte)PacketType.Message);
        writer.Put(messageId);
        writer.Put(NetworkClock.ToStep(Clock.Now));
        message.Serialize(writer);

        if (peer != null)
            peer.Send(writer, deliveryMethod);
        else
            netManager.SendToAll(writer, deliveryMethod);
    }

    /// <summary>Sends to one peer (the client's connection to its server).</summary>
    public void SendMessage<T>(NetPeer peer, T message, DeliveryMethod deliveryMethod = DeliveryMethod.ReliableOrdered) where T : INetworkMessage
        => SendMessage(null!, peer, message, deliveryMethod);

    /// <summary>Dispatches a message; <paramref name="reader"/> is positioned after the <see cref="PacketType.Message"/> byte.</summary>
    public void InvokeHandler(NetPeer? peer, NetDataReader reader)
    {
        if (reader.AvailableBytes < sizeof(ushort) + sizeof(uint)) return;

        ushort messageId = reader.GetUShort();
        SentAt = NetworkClock.FromStep(reader.GetUInt());

        if (_factories.TryGetValue(messageId, out var factory))
        {
            var message = factory();
            message.Deserialize(reader);

            if (_handlers.TryGetValue(message.GetType(), out var handler))
            {
                handler.DynamicInvoke(peer, message);
            }
        }
    }
}