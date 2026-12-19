using System.Runtime.CompilerServices;
using Arch.Core;
using Arch.Core.Extensions;

namespace Asswipe.Engine;

/// <summary>
/// An entity together with one of its components, like SS14's <c>Entity&lt;T&gt;</c>: what a directed
/// <see cref="EventAttribute">[Event]</see> handler receives, so it doesn't have to look the component up again.
/// <code>
/// [Event]
/// private void OnHeal(Entity&lt;BodyComponent&gt; ent, ref EntityEffectEvent&lt;HealBody&gt; args)
/// {
///     ref var body = ref ent.Comp;   // the component, by ref (Arch keeps components as structs)
///     var (uid, _) = ent;            // or take it apart
/// }
/// </code>
/// <see cref="Comp"/> is read from the world each time it is used, so it stays valid while the entity keeps the component.
/// </summary>
public readonly struct Entity<T> : IEquatable<Entity<T>> where T : struct
{
    public readonly Entity Owner;

    public Entity(Entity owner) => Owner = owner;

    /// <summary>The component, by reference: writes go straight into the world.</summary>
    public ref T Comp
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref World.Worlds[Owner.WorldId].Get<T>(Owner);
    }

    public void Deconstruct(out Entity owner, out T comp)
    {
        owner = Owner;
        comp = Owner.Get<T>();
    }

    public static implicit operator Entity(Entity<T> ent) => ent.Owner;

    /// <summary>Wraps <paramref name="owner"/>; it must have <typeparamref name="T"/> before <see cref="Comp"/> is read.</summary>
    public static implicit operator Entity<T>(Entity owner) => new(owner);

    public bool Equals(Entity<T> other) => Owner.Equals(other.Owner);
    public override bool Equals(object? obj) => obj is Entity<T> other && Equals(other);
    public override int GetHashCode() => Owner.GetHashCode();
    public static bool operator ==(Entity<T> a, Entity<T> b) => a.Equals(b);
    public static bool operator !=(Entity<T> a, Entity<T> b) => !a.Equals(b);
    public override string ToString() => $"{Owner} ({typeof(T).Name})";
}

