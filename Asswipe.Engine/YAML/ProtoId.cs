namespace Asswipe.Engine.YAML;

/// <summary>
/// A type-safe wrapper around a prototype string ID.
/// </summary>
public readonly record struct ProtoId<T>(string Id) : IEquatable<string>, IComparable<ProtoId<T>> where T : class, IPrototype
{
    public static implicit operator string(ProtoId<T> protoId)
    {
        return protoId.Id;
    }

    public static implicit operator ProtoId<T>(T proto)
    {
        return new ProtoId<T>(proto.ID);
    }

    public static implicit operator ProtoId<T>(string id)
    {
        return new ProtoId<T>(id);
    }

    public static implicit operator ProtoId<T>?(string? id)
    {
        return id == null ? default(ProtoId<T>?) : new ProtoId<T>(id);
    }

    public bool Equals(string? other)
    {
        return Id == other;
    }

    public int CompareTo(ProtoId<T> other)
    {
        return string.Compare(Id, other.Id, StringComparison.Ordinal);
    }

    public string AsType() => Id;

    public override string ToString() => Id ?? string.Empty;
}

/*
 namespace Asswipe.Engine.YAML;

/// <summary>
/// A type-safe, high-performance wrapper around a prototype string ID.
/// </summary>
public readonly record struct ProtoId<T> : IComparable<ProtoId<T>> where T : class, IPrototype
{
    public string Id { get; }

    public ProtoId(string? id)
    {
        Id = id ?? string.Empty;
    }

    public bool IsValid => !string.IsNullOrEmpty(Id);

    // Clean implicit syntax
    public static implicit operator string(ProtoId<T> protoId) => protoId.Id;
    public static implicit operator ProtoId<T>(string? id) => new(id);

    // Ordinal equality and comparison overrides
    public bool Equals(ProtoId<T> other) => string.Equals(Id, other.Id, StringComparison.Ordinal);
    public bool Equals(string? other) => string.Equals(Id, other, StringComparison.Ordinal);
    public int CompareTo(ProtoId<T> other) => string.Compare(Id, other.Id, StringComparison.Ordinal);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Id ?? string.Empty);
    public override string ToString() => Id ?? string.Empty;
}
*/