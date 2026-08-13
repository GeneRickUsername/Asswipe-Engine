namespace Asswipe.Engine.YAML;

/// <summary>
/// A type-safe wrapper around a prototype string ID.
/// </summary>
public readonly struct ProtoId<T> : IEquatable<ProtoId<T>> where T : class, IPrototype
{
    public string Id { get; }

    public ProtoId(string id)
    {
        Id = id ?? string.Empty;
    }

    public bool IsValid => !string.IsNullOrEmpty(Id);

    // Implicit conversions for clean syntax
    public static implicit operator string(ProtoId<T> protoId) => protoId.Id;
    public static implicit operator ProtoId<T>(string id) => new(id);

    // Equality checks
    public bool Equals(ProtoId<T> other) => string.Equals(Id, other.Id, StringComparison.Ordinal);
    public override bool Equals(object? obj) => obj is ProtoId<T> other && Equals(other);
    public override int GetHashCode() => Id != null ? StringComparer.Ordinal.GetHashCode(Id) : 0;

    public static bool operator ==(ProtoId<T> left, ProtoId<T> right) => left.Equals(right);
    public static bool operator !=(ProtoId<T> left, ProtoId<T> right) => !left.Equals(right);

    public override string ToString() => Id;
}