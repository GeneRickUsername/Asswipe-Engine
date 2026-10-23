using LiteNetLib;
using LiteNetLib.Utils;

namespace Asswipe.Shared.Engine.Network;

public class NetworkMessageManager : EngineClass
{
    private readonly Dictionary<ushort, Func<INetworkMessage>> _factories = new();
    private readonly Dictionary<Type, ushort> _typeToId = new();

    // Store multicast delegates for each message type so multiple systems can subscribe
    private readonly Dictionary<Type, Delegate> _handlers = new();

    public void RegisterMessage<T>(ushort messageId) where T : INetworkMessage, new()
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

    // Unsubscribe a handler (good for cleanup)
    public void Unsubscribe<T>(Action<NetPeer?, T> handler) where T : INetworkMessage
    {
        var type = typeof(T);
        if (_handlers.TryGetValue(type, out var existing))
        {
            var updated = Delegate.Remove(existing, handler);
            if (updated == null)
                _handlers.Remove(type);
            else
                _handlers[type] = updated;
        }
    }

    public void SendMessage<T>(NetManager netManager, NetPeer? peer, T message, DeliveryMethod deliveryMethod = DeliveryMethod.ReliableOrdered) where T : INetworkMessage
    {
        if (!_typeToId.TryGetValue(typeof(T), out ushort messageId))
        {
            throw new InvalidOperationException($"Network message type {typeof(T).Name} is not registered!");
        }

        var writer = new NetDataWriter();
        writer.Put(messageId);
        message.Serialize(writer);

        if (peer != null)
        {
            peer.Send(writer, deliveryMethod);
        }
        else
        {
            netManager.SendToAll(writer, deliveryMethod);
        }
    }

    public void InvokeHandler(NetPeer? peer, NetDataReader reader)
    {
        if (reader.AvailableBytes < sizeof(ushort)) return;

        ushort messageId = reader.GetUShort();

        if (_factories.TryGetValue(messageId, out var factory))
        {
            var message = factory();
            message.Deserialize(reader);

            if (_handlers.TryGetValue(message.GetType(), out var handler))
            {
                // Invoke all subscribed system handlers safely
                handler.DynamicInvoke(peer, message);
            }
        }
    }
}