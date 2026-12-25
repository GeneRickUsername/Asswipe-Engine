using Silk.NET.Maths;
using Arch.Core.Extensions;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.Networking;
using Asswipe.Shared.Data.Atmosphere;
using Asswipe.Shared.Systems.Atmosphere;
using Asswipe.Shared.Systems.Blocks;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Systems.Body;
using Asswipe.Engine.Extensions;
using LiteNetLib;

namespace Asswipe.Client.Systems.Body;

/// <summary>
/// Breathing for every <see cref="BreathingComponent"/>, once an <see cref="BreathingComponent.Interval"/>: how hard the body
/// breathes, how much of that the lungs get from the air at its head, and which other gases end up in the blood. Without air it holds its breath for as long as that lasts. In single
/// player it also changes the room. Connected, the server does that: this tells it how hard our own body breathes, and hears
/// back what the air there is. Everyone else's bodies are then given good air, as their own clients decide what happens to them.
/// Runs at Main / -53, just before CirculationSystem loads the blood.
/// </summary>
public sealed class BreathingSystem : EntitySystem
{
    [Dependency] private AirSystem _air = default!;
    [Dependency] private RoomAirSystem _rooms = default!;
    [Dependency] private FluidSystem _fluids = default!;
    [Dependency] private ClientNetworkManager _network = default!;
    [Dependency] private NetworkPlayerSystem _player = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -53;

    private static readonly QueryDescription Breathers = new QueryDescription().WithAll<BreathingComponent>();
    private readonly List<Entity> _scratch = new();
    private readonly List<Lung> _lungs = new();
    private AirMessage? _told;

    /// <summary>What the server last said the air at the player is.</summary>
    public Air? Told => _told?.Air;

    public override void RegisterSystem() => Core.NetworkMessageManager.Subscribe<AirMessage>((_, message) => _told = message);

    public override void Update(float deltaTime)
    {
        if (deltaTime <= 0f) return;
        if (!_network.IsConnected) _told = null;
        _scratch.Clear();
        Core.World.Query(in Breathers, (Entity e, ref BreathingComponent b) =>
        {
            b.Timer += deltaTime;
            if (b.Timer >= b.Interval) _scratch.Add(e);
        });
        foreach (var body in _scratch)
        {
            ref var b = ref body.Get<BreathingComponent>();
            float seconds = MathF.Min(b.Timer, 2f * b.Interval); // no catching up after a long frame
            b.Timer = 0f;
            if (!body.Has<DeadComponent>()) Breathe(body, ref b, seconds);
        }
    }

    private void Breathe(Entity body, ref BreathingComponent b, float seconds)
    {
        var head = Breath.HeadOf(body, b);
        Air outside = AirFor(body, head);
        var tank = WornGear.Tank(Core.World, body);
        Air air = tank == Entity.Null ? outside : tank.Get<AirTankComponent>().Gives(outside);
        var felt = new AirFeltEvent(outside, air, seconds);
        EventBus.Raise(body, ref felt);
        if (!FindLungs(body)) return;

        // At rest it needs a little; what the limbs spent it breathes back as fast as it can.
        var lung = _lungs[0].Kind;
        b.Effort = MathF.Min(b.Effort, b.MostEffort);
        float back = MathF.Min(b.Effort * lung.LitresPerEffort, MathF.Max(0f, lung.MostUse - lung.RestUse) / 60f * seconds);
        b.Effort -= back / MathF.Max(1e-3f, lung.LitresPerEffort);
        b.Wants = lung.RestUse + back / seconds * 60f;

        b.AirShare = lung.ShareAt(air.PressureOf(lung.TakesIn));
        b.Share = Breath.Share(_lungs, air);
        bool awake = !body.Has<NerveComponent>() || !body.Get<NerveComponent>().Unconscious;
        bool covered = WornGear.Protection(Core.World, body).Exists(p => p.Protects(PressureLimitsComponent.Mouth));
        if (Breath.Hold(ref b, lung.RestUse, Breath.Health(_lungs), awake, covered, outside.Pressure, seconds))
        {
            // Nothing goes in or out.
            b.Share = Breath.Health(_lungs);
            Tell(body, 0f);
            return;
        }

        if (body.Has<BloodstreamComponent>() && _fluids.Container(body, body.Get<BloodstreamComponent>().Container) is { } blood)
            Breath.IntoBlood(blood, blood.Get(BloodstreamComponent.OxygenatedBlood) + blood.Get(BloodstreamComponent.DeoxygenatedBlood),
                air, _lungs, b.Wants, seconds, _rooms.Settings.StandardPressure, Solubility);

        if (!_network.IsConnected)
        {
            if (tank != Entity.Null) WornGear.Use(Core.World, body, tank, air, _lungs, b.Wants, seconds, _rooms.Settings.BreathScale);
            else if (_rooms.ZoneAt(head) is { } zone && Breath.In(zone, air, _lungs, b.Wants, seconds, _rooms.Settings.BreathScale) > 0.0)
                zone.Gas.Warm(b.GivesHeat * seconds);
        }
        else Tell(body, b.Wants * Breath.Health(_lungs));
    }

    /// <summary>Tells the server how hard our own body breathes.</summary>
    private void Tell(Entity body, float wants)
    {
        if (_network.IsConnected && body == _player.LocalPlayer && _network.Connection.ServerPeer is { } server)
            Core.NetworkMessageManager.SendMessage(server, new BreathMessage { BodyNetId = _player.AssignedNetId, Wants = wants }, DeliveryMethod.ReliableOrdered);
    }

    private Air AirFor(Entity body, Silk.NET.Maths.Vector3D<double> head)
    {
        if (!_network.IsConnected) return _air.AirAt(head);
        if (body != _player.LocalPlayer) return _air.Breathable(_rooms.Settings.StandardPressure);
        return _told is { } told && told.BodyNetId == _player.AssignedNetId ? told.Air : _air.AirAt(head);
    }

    /// <summary>The body's lungs into <see cref="_lungs"/>. False until its organs are there, and for a body that has no lungs to need air.</summary>
    private bool FindLungs(Entity body)
    {
        _lungs.Clear();
        float shock = body.Has<NerveComponent>() ? body.Get<NerveComponent>().Shock : 0f;
        foreach (var organ in BodyFluidSystem.Organs(body))
        {
            if (!SkeletonHierarchy.IsAlive(organ) || !organ.Has<LungComponent>()) continue;
            if (Proto.TryIndex<LungPrototype>(organ.Get<LungComponent>().Kind) is not { } kind) continue;
            _lungs.Add(new Lung(kind, organ.Get<OrganComponent>().Efficiency(shock)));
        }
        return _lungs.Count > 0;
    }

    private float Solubility(string id) => Proto.TryIndex<FluidPrototype>(id) is { State: SubstanceState.Gas } gas ? gas.Solubility : 0f;
}
