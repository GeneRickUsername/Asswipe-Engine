using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Admin;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Systems.Maps;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// The admin ghost someone edits a map as. Its hands go along with the tool; with <see cref="Grabbing"/> on they also take things. What
/// they take leaves the map, and is written back into it where it is put down, under the uid it had. What is still in the hands or
/// the bag when the map is saved isn't in the file.
/// </summary>
public sealed class EditorGhostSystem : EntitySystem
{
    [Dependency] private AdminGhostSystem _ghosts = default!;
    [Dependency] private AltClickSystem _clicks = default!;
    [Dependency] private HandReachSystem _reach = default!;
    [Dependency] private MapPatchSystem _patch = default!;
    [Dependency] private MapSystem _maps = default!;

    /// <summary>What the map said about a thing before it was picked up. Null for one the map didn't have.</summary>
    private readonly Dictionary<Entity, MapEntity?> _taken = new();
    private readonly Dictionary<Entity, (Vector3D<double> At, float Still, MapEntity Entry)> _settling = new();
    private readonly HashSet<Entity> _held = new();
    private readonly List<Entity> _scratch = new();

    public Entity Ghost { get; private set; } = Entity.Null;

    /// <summary>The hands pick up what is clicked. Off, they only show.</summary>
    public bool Grabbing { get; set; }

    /// <summary>How many things are in the hands or the bag, and in bags in it.</summary>
    public int Carried => Gather().Count;

    public void Enter()
    {
        if (Ghost.IsAlive()) return;
        Ghost = _ghosts.Lend();
        Grabbing = false;
        _maps.Keeps = e => _held.Contains(e);
    }

    public void Leave()
    {
        _ghosts.Return();
        Ghost = Entity.Null;
        _maps.Keeps = null;
        Forget();
        _held.Clear();
    }

    /// <summary>Another map is edited now: what is carried was never in it.</summary>
    public void Forget()
    {
        foreach (var item in _taken.Keys.ToList()) _taken[item] = null;
        _settling.Clear();
    }

    /// <summary>The ghost is where the view is, and its active hand at the tool, if one is in use.</summary>
    public void Follow(in TransformComponent view, (Vector3D<double> At, Quaternion Turn)? tool)
    {
        if (!Ghost.IsAlive()) return;
        ref var t = ref Ghost.Get<TransformComponent>();
        (t.Position, t.Rotation) = (view.Position, view.Rotation);
        t.WorldMatrix = t.LocalMatrix;
        if (tool is { } at) SetComponent(Ghost, new GhostToolComponent { At = at.At, Turn = at.Turn });
        else if (Ghost.Has<GhostToolComponent>()) RemoveComponent<GhostToolComponent>(Ghost);
    }

    /// <summary>A click with the hands: takes a loose thing, or puts down what is held. False when there was nothing for them to do.</summary>
    public bool Click(in Vector3D<double> origin, Vector3 way)
    {
        if (!Grabbing || !Ghost.IsAlive() || HandReachSystem.Busy(Ghost)) return false;
        _clicks.Resolve(Ghost, origin, way, click: true);
        return HandReachSystem.Busy(Ghost);
    }

    /// <summary>
    /// Takes what was picked up out of the map, and writes what was put down back into it. True when the map changed.
    /// </summary>
    /// <param name="settle">How long (s) something lies still before where it lies counts.</param>
    public bool Track(MapDocument doc, float settle, float deltaTime)
    {
        if (!Ghost.IsAlive()) return false;
        bool changed = false;
        var now = Gather();
        foreach (var item in now)
        {
            if (!_held.Add(item)) continue;
            _settling.Remove(item);
            if (!item.Has<MapEntityComponent>()) { _taken.TryAdd(item, null); continue; }
            var tag = item.Get<MapEntityComponent>();
            var entry = tag.Stamp == 0 ? doc.Find(tag.Uid) : null;
            _taken[item] = entry;
            RemoveComponent<MapEntityComponent>(item);
            if (entry == null) continue;
            doc.Remove(entry.Uid);
            _patch.Forget(entry.Uid);
            changed = true;
        }
        _scratch.Clear();
        foreach (var item in _held) if (!now.Contains(item)) _scratch.Add(item);
        foreach (var item in _scratch)
        {
            _held.Remove(item);
            if (_taken.Remove(item, out var entry) && item.IsAlive() && Lies(item) && PutDown(doc, item, entry)) changed = true;
        }
        foreach (var (item, was) in _settling.ToList())
        {
            if (!item.IsAlive() || doc.Find(was.Entry.Uid) != was.Entry) { _settling.Remove(item); continue; }
            var at = item.Get<TransformComponent>().Position;
            bool moves = (at - was.At).LengthSquared > 1e-8 || item.Has<FloorItemComponent>() && item.Get<FloorItemComponent>().Falling;
            float still = moves ? 0f : was.Still + deltaTime;
            if (still < settle) { _settling[item] = (at, still, was.Entry); continue; }
            _settling.Remove(item);
            Write(was.Entry, item);
            changed = true;
        }
        return changed;
    }

    /// <summary>Whether something is in the world by itself, and not in someone's bag.</summary>
    private bool Lies(Entity item) => item.Has<TransformComponent>() && !item.Has<ParentComponent>() && (_reach.Loose(item) || item.Has<FloorItemComponent>());

    private bool PutDown(MapDocument doc, Entity item, MapEntity? entry)
    {
        if (entry == null)
        {
            if (!item.Has<SpawnedFromComponent>()) return false;
            entry = doc.Add(item.Get<SpawnedFromComponent>().Prototype);
        }
        else doc.Entities.Add(entry);
        AddComponent(item, new MapEntityComponent { MapId = _maps.CurrentMapId, Uid = entry.Uid });
        Write(entry, item);
        _settling[item] = (item.Get<TransformComponent>().Position, 0f, entry);
        return true;
    }

    private void Write(MapEntity entry, Entity item)
    {
        var t = item.Get<TransformComponent>();
        Proto.Edit(entry, (ref TransformComponent at) => at.Position = t.Position);
        Proto.SetEuler(entry, QuaternionExtensions.ToEulerZYX(t.Rotation) * (180f / MathF.PI));
        _patch.Accept(entry, item);
    }

    /// <summary>All that is in the hands and the bag, and in what is in them.</summary>
    private HashSet<Entity> Gather()
    {
        var found = new HashSet<Entity>();
        if (!Ghost.IsAlive()) return found;
        var open = new Stack<Entity>();
        foreach (var hand in HandsSystem.All(Ghost)) open.Push(HandsSystem.Held(hand));
        void Into(Entity bag)
        {
            if (bag.Has<InventoryGridComponent>() && bag.Get<InventoryGridComponent>().Entries is { } entries) foreach (var entry in entries) open.Push(entry.Item);
            if (bag.Has<ContainerComponent>() && bag.Get<ContainerComponent>().Slots is { } slots) foreach (var slot in slots) open.Push(slot.Item);
        }
        if (Ghost.Get<AdminGhostComponent>().Bag is var own && own.IsAlive()) Into(own);
        while (open.TryPop(out var item))
            if (item != Entity.Null && item.IsAlive() && found.Add(item)) Into(item);
        return found;
    }
}
