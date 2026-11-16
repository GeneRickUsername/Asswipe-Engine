using System;
using System.Runtime.InteropServices;

namespace Asswipe.Shared.YAML;

/// <summary>
/// A type-safe prototype ID that stores characters inline (blittable/unmanaged) 
/// so it is 100% compatible with Flecs ECS while maintaining full string ergonomics.
/// </summary>
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
public unsafe struct ProtoId<T> : IEquatable<ProtoId<T>>, IEquatable<string> where T : class, IPrototype
{
    // Inline fixed buffer: stores up to 31 characters + null terminator directly in the struct memory.
    // Size can be adjusted (e.g., 16, 32, 64) depending on your longest ID name.
    public fixed char Buffer[32];

    public ProtoId(string? id)
    {
        if (string.IsNullOrEmpty(id)) return;

        fixed (char* ptr = Buffer)
        {
            int len = Math.Min(id.Length, 31);
            for (int i = 0; i < len; i++)
            {
                ptr[i] = id[i];
            }
            ptr[len] = '\0';
        }
    }

    public string Id
    {
        get
        {
            fixed (char* ptr = Buffer)
            {
                return new string(ptr, 0, 32).TrimEnd('\0');
            }
        }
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

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Id);
    public override string ToString() => Id;
}