using Silk.NET.Maths;
using System.Numerics;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.Networking;
using Asswipe.Shared.Data.Spills;
using Asswipe.Shared.Systems.Spills;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Network;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Network.Messages;
using LiteNetLib;

namespace Asswipe.Client.Systems.Spills;

/// <summary>
/// Between the drops on this screen and the world's mess. In single player a drop that lands is poured right there. Online
/// the server is told what fell off the player's own body, a few times a second, and says what everyone sees.
/// </summary>
public sealed class SpillSyncSystem : EntitySystem
{
    [Dependency] private SpillSystem _spills = default!;
    [Dependency] private PileSystem _piles = default!;
    [Dependency] private ClientNetworkManager _network = default!;
    [Dependency] private NetworkPlayerSystem _player = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 904; // after the drops, before the puddles are drawn

    private readonly Dictionary<(uint Grid, int Id), SpillLook> _told = new();
    private readonly Dictionary<(SpillCell, CardinalSide, string), (Vector3D<double> Point, Vector3 Normal, float Litres)> _mine = new();
    private float _waiting;

    /// <summary>Litres of drops that landed so far (tests).</summary>
    public float LitresLanded { get; private set; }

    public override void RegisterSystem()
    {
        Core.NetworkMessageManager.Subscribe<SpillMessage>(OnSpills);
        _piles.Told = () => _network.IsConnected ? Heaps() : null;
    }

    private IEnumerable<PileSystem.Heap> Heaps()
    {
        foreach (var (grid, look) in Known())
            if (look.Normal.Y >= _spills.Rules.FloorAt)
                yield return new PileSystem.Heap(grid, look.Cell, look.At.Y, look.Holds.Sum(h => Core.Substances.StateOf(h.Fluid) == SubstanceState.Liquid ? 0.0 : h.Litres));
    }

    private void OnSpills(NetPeer? peer, SpillMessage message)
    {
        if (message.All) foreach (var key in _told.Keys.Where(k => k.Grid == message.GridNetId).ToList()) _told.Remove(key);
        foreach (var patch in message.Patches)
            if (patch.Holds.Length == 0) _told.Remove((message.GridNetId, patch.Id));
            else _told[(message.GridNetId, patch.Id)] = patch;
    }

    /// <summary>A drop from <paramref name="body"/> has hit something.</summary>
    public bool SupportsPuddles(in Vector3D<double> point) => _spills.SupportsPuddles(point);

    public void Landed(Vector3D<double> point, Vector3 normal, string fluid, float litres, Entity body)
    {
        if (!SupportsPuddles(point)) return;
        LitresLanded += litres;
        var landed = new DropLandedEvent(point, normal, fluid, litres);
        EventBus.Send(ref landed);
        if (!_network.IsConnected) { _spills.Pour(point, normal, fluid, litres); return; }
        if (body != _player.LocalPlayer) return; // whoever plays that body tells the server
        var key = (SpillCell.At(point), CardinalSides.Nearest(-normal), fluid);
        var before = _mine.GetValueOrDefault(key);
        float all = before.Litres + litres;
        _mine[key] = (before.Litres > 0f ? Vector3D.Lerp(before.Point, point, litres / all) : point, normal, all);
    }

    public override void Update(float deltaTime)
    {
        if (!_network.IsConnected) { _told.Clear(); _mine.Clear(); return; }
        if ((_waiting += deltaTime) < _spills.Rules.TellSeconds || _mine.Count == 0) return;
        _waiting = 0f;
        if (_network.Connection.ServerPeer is { } server)
            foreach (var part in _mine.Chunk(BodySpillMessage.Most))
                Core.NetworkMessageManager.SendMessage(server, new BodySpillMessage
                {
                    BodyNetId = _player.AssignedNetId,
                    Drops = part.Select(d => (d.Value.Point, d.Value.Normal, d.Key.Item3, d.Value.Litres)).ToArray(),
                }, DeliveryMethod.ReliableOrdered);
        _mine.Clear();
    }

    /// <summary>Every patch this client knows of, with its grid (<see cref="Entity.Null"/> for the open world).</summary>
    public IEnumerable<(Entity Grid, SpillLook Look)> Known()
    {
        if (_network.IsConnected)
        {
            foreach (var ((grid, _), look) in _told)
            {
                if (grid == 0) { yield return (Entity.Null, look); continue; }
                var entity = GetEntity(new NetEntity(grid));
                if (SkeletonHierarchy.IsAlive(entity)) yield return (entity, look);
            }
            yield break;
        }
        foreach (var (grid, map) in _spills.All())
            foreach (var p in map.Patches)
                yield return (grid, new SpillLook(p.Id, p.Cell, p.At, p.Normal, p.Holds.Litres.Select(l => (l.Key, (float)l.Value)).ToArray()));
    }

    [Event]
    public void OnMapLoaded(ref MapLoadedEvent ev) => _mine.Clear();
}
