﻿namespace Asswipe.Shared.YAML;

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