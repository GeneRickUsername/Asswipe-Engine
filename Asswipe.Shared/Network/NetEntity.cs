namespace Asswipe.Shared.Network;

public readonly struct NetEntity : IEquatable<NetEntity>
{
    public readonly uint Id;
    public static readonly NetEntity Invalid = new(0);

    public NetEntity(uint id) => Id = id;
    public bool IsValid() => Id > 0;

    public bool Equals(NetEntity other) => Id == other.Id;
    public override bool Equals(object? obj) => obj is NetEntity other && Equals(other);
    public override int GetHashCode() => (int)Id;
    public static bool operator ==(NetEntity a, NetEntity b) => a.Id == b.Id;
    public static bool operator !=(NetEntity a, NetEntity b) => !(a == b);
}