using System;

namespace Asswipe.Shared.YAML;

public struct ProtoId<T> : IEquatable<ProtoId<T>>, IEquatable<string> where T : class, IPrototype
{
    // Make Id have an init or set accessor so reflection and serialization can write to it cleanly
    public string? Id { get; set; }

    public ProtoId(string? id)
    {
        Id = string.IsNullOrEmpty(id) ? null : id;
    }

    public bool IsValid => !string.IsNullOrEmpty(Id);

    // --- Seamless Implicit Conversions ---
    public static implicit operator string?(ProtoId<T> protoId) => protoId.Id;
    public static implicit operator ProtoId<T>(string? id) => new(id);

    // --- Equality & Comparison ---
    public bool Equals(ProtoId<T> other) => string.Equals(Id, other.Id, StringComparison.Ordinal);
    public bool Equals(string? other) => string.Equals(Id, other, StringComparison.Ordinal);
    public override bool Equals(object? obj) => obj is ProtoId<T> other && Equals(other);

    public int CompareTo(ProtoId<T> other) => string.Compare(Id, other.Id, StringComparison.Ordinal);

    public override int GetHashCode() => Id != null ? StringComparer.Ordinal.GetHashCode(Id) : 0;
    public override string ToString() => Id ?? string.Empty;
}