using Arch.Core.Extensions;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Systems.Weapons;

public record struct CartridgeEjectedEvent(Entity Shooter, Entity Item, string Ammo, bool Live);

public sealed partial class FirearmSystem
{
    private readonly Dictionary<Entity, CartridgeFeed> _feeds = [];
    private static readonly QueryDescription Magazines = new QueryDescription().WithAll<MagazineItemComponent>();

    public Entity CreateCartridge(string id)
    {
        var ammo = Proto.TryIndex<AmmoPrototype>(id) ?? throw new ArgumentException($"Unknown ammunition {id}");
        return Core.World.Create(new CartridgeComponent
        {
            Ammo = id,
            Bullet = Core.World.Create(ammo.ToComponent()),
            Casing = string.IsNullOrEmpty(ammo.Casing) ? Entity.Null : Core.World.Create(new CasingComponent { Kind = ammo.Casing })
        });
    }

    private List<Entity> Fill(string ammo, int count)
    {
        var rounds = new List<Entity>();
        for (int i = 0; i < count; i++) rounds.Add(CreateCartridge(ammo));
        return rounds;
    }

    private void PrepareMagazines()
    {
        _scratch.Clear();
        Core.World.Query(in Magazines, (Entity e, ref MagazineItemComponent m) =>
        {
            if (m.Contents == null || m.Contents.Count != m.Rounds) _scratch.Add(e);
        });
        foreach (var e in _scratch)
        {
            ref var m = ref e.Get<MagazineItemComponent>();
            var id = string.IsNullOrEmpty(m.Ammo) ? Proto.TryIndex<CombatWeaponPrototype>(m.Weapon)?.Ammo.Id : m.Ammo;
            if (id == null || Proto.TryIndex<AmmoPrototype>(id) == null) continue;
            if (m.Contents != null) Clear(m.Contents);
            m.Contents = Fill(id, m.Rounds);
        }
    }

    private void Bind(Entity e, ref FirearmComponent f)
    {
        var owner = e.Has<HeldFirearmComponent>() ? e.Get<HeldFirearmComponent>().Item : e;
        var id = f.Ammo.Id;
        if (id == null || Proto.TryIndex<AmmoPrototype>(id) == null) return;
        var cylinder = f.Mechanism?.Chambers;
        bool revolver = cylinder is { Length: > 0 };
        if (!_feeds.TryGetValue(owner, out var feed))
            _feeds.Add(owner, feed = new CartridgeFeed());
        f.Feed = feed;

        // Reconcile local handles after a snapshot. Preserve identities while counts agree.
        int count = revolver ? 0 : f.MagazineRounds;
        if (feed.Magazine.Count != count)
        {
            Clear(feed.Magazine);
            feed.Magazine = Fill(id, count);
        }
        if (feed.Pouch.Count != (f.Pouch?.Count ?? 0))
        {
            foreach (var spare in feed.Pouch) Clear(spare);
            feed.Pouch.Clear();
            if (f.Pouch != null) foreach (int rounds in f.Pouch) feed.Pouch.Add(Fill(id, rounds));
        }
        int slots = revolver ? cylinder!.Length : 1;
        if (feed.Chambers.Length != slots)
        {
            Clear(feed.Chambers);
            feed.Chambers = new Entity[slots];
            Array.Fill(feed.Chambers, Entity.Null);
        }
        for (int i = 0; i < slots; i++)
        {
            var state = revolver ? cylinder![i] : f.Chamber;
            ref var round = ref feed.Chambers[i];
            if (round != Entity.Null && state != ChamberState.Empty &&
                (round.Get<CartridgeComponent>().Bullet != Entity.Null) == (state == ChamberState.Live)) continue;
            DestroyRound(round);
            round = state == ChamberState.Empty ? Entity.Null : CreateCartridge(id);
            if (state != ChamberState.Spent) continue;
            ref var spent = ref round.Get<CartridgeComponent>();
            Core.World.Destroy(spent.Bullet);
            spent.Bullet = Entity.Null;
            if (spent.Casing != Entity.Null) spent.Casing.Get<CasingComponent>().Spent = true;
        }
        feed.Incoming = Entity.Null;
        if (!e.Has<MagazineHandlingComponent>()) return;
        var mag = e.Get<MagazineHandlingComponent>().Magazine;
        if (SkeletonHierarchy.IsAlive(mag) && mag.Has<MagazineItemComponent>()) MagazineItemComponent.Offer(mag, f);
    }

    private void Discharge(Entity e, CartridgeFeed feed)
    {
        while (feed.Ejected.TryDequeue(out var entity))
        {
            var round = entity.Get<CartridgeComponent>();
            bool live = round.Bullet != Entity.Null;
            if (!live) Core.World.Destroy(entity);
            if (!live && round.Casing == Entity.Null) continue;
            var ev = new CartridgeEjectedEvent(e, live ? entity : round.Casing, round.Ammo, live);
            EventBus.Send(ref ev);
            if (Core.IsServer)
            {
                if (live) DestroyRound(entity);
                else Core.World.Destroy(round.Casing);
            }
        }
    }

    [Event]
    public void OnAmmoOwnerDeleted(ref EntityBeforeDeletedEvent ev)
    {
        var e = ev.Entity;
        if (e.Has<MagazineItemComponent>() && e.Get<MagazineItemComponent>().Contents is { } contents) Clear(contents);
        if (e.Has<CartridgeComponent>()) DestroyParts(e.Get<CartridgeComponent>());
        if (!_feeds.Remove(e, out var feed)) return;
        Clear(feed.Magazine);
        Clear(feed.Chambers);
        foreach (var spare in feed.Pouch) Clear(spare);
        if (feed.Removed != null) Clear(feed.Removed);
        Clear(feed.Ejected);
        foreach (var shot in feed.Fired)
            if (SkeletonHierarchy.IsAlive(shot.Bullet)) Core.World.Destroy(shot.Bullet);
    }

    private void Clear(IEnumerable<Entity> rounds)
    {
        foreach (var round in rounds) DestroyRound(round);
    }

    private void DestroyRound(Entity e)
    {
        if (!SkeletonHierarchy.IsAlive(e)) return;
        if (e.Has<CartridgeComponent>()) DestroyParts(e.Get<CartridgeComponent>());
        Core.World.Destroy(e);
    }

    private void DestroyParts(CartridgeComponent round)
    {
        if (SkeletonHierarchy.IsAlive(round.Bullet)) Core.World.Destroy(round.Bullet);
        if (SkeletonHierarchy.IsAlive(round.Casing)) Core.World.Destroy(round.Casing);
    }
}
