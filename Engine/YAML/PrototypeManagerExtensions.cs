namespace Asswipe.Engine.YAML;

public static class PrototypeManagerExtensions
{
    /// <summary>
    /// Index a prototype using a strongly typed ProtoId<T>.
    /// </summary>
    public static T Index<T>(this PrototypeManager manager, ProtoId<T> protoId) where T : class, IPrototype
    {
        return manager.Index<T>(protoId.Id);
    }

    /// <summary>
    /// Try fetching a prototype using a strongly typed ProtoId<T>.
    /// </summary>
    public static bool TryIndex<T>(this PrototypeManager manager, ProtoId<T> protoId, out T? prototype) where T : class, IPrototype
    {
        return manager.TryIndex(protoId.Id, out prototype);
    }
}
