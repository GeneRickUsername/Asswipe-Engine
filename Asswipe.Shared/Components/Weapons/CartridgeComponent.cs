using Arch.Core.Extensions;
using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Weapons;

[NotReplicated]
public struct CartridgeComponent : IComponent
{
    public string Ammo;
    public Entity Bullet;
    public Entity Casing;
}

[NotReplicated]
public struct CasingComponent : IComponent
{
    public string Kind;
    public bool Spent;
}

/// <summary>Local round identities. The last cartridge in a magazine feeds first.</summary>
internal sealed class CartridgeFeed
{
    internal List<Entity> Magazine = [];
    internal readonly List<List<Entity>> Pouch = [];
    internal Entity Incoming = Entity.Null;
    internal List<Entity>? Removed;
    internal Entity[] Chambers = [Entity.Null];
    internal readonly Queue<(Entity Bullet, string Ammo)> Fired = new();
    internal readonly Queue<Entity> Ejected = new();

    internal void Remove(bool hand)
    {
        if (hand) Removed = Magazine;
        else Pouch.Add(Magazine);
        Magazine = [];
    }

    internal void Insert(int index)
    {
        if (index < 0)
        {
            Magazine = Incoming == Entity.Null ? [] : Incoming.Get<MagazineItemComponent>().Take();
            Incoming = Entity.Null;
        }
        else
        {
            Magazine = Pouch[index];
            Pouch.RemoveAt(index);
        }
    }

    internal void Load(int slot = 0)
    {
        if (Magazine.Count == 0) return;
        Chambers[slot] = Magazine[^1];
        Magazine.RemoveAt(Magazine.Count - 1);
    }

    internal void Strike(int slot)
    {
        if (Chambers[slot] == Entity.Null) return;
        ref var round = ref Chambers[slot].Get<CartridgeComponent>();
        Fired.Enqueue((round.Bullet, round.Ammo));
        round.Bullet = Entity.Null;
        if (round.Casing != Entity.Null) round.Casing.Get<CasingComponent>().Spent = true;
    }

    internal void Extract()
    {
        for (int i = 0; i < Chambers.Length; i++)
        {
            if (Chambers[i] != Entity.Null) Ejected.Enqueue(Chambers[i]);
            Chambers[i] = Entity.Null;
        }
    }
}
