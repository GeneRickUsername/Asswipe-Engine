using Silk.NET.Maths;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.Admin;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Atmosphere;
using Asswipe.Shared.Systems.Audio;
using Asswipe.Shared.Systems.Movement;

namespace Asswipe.Client.Systems.Audio;

/// <summary>
/// How much of a sound the air lets through: nothing in a vacuum, besides what the player's own body feels. Connected, only the
/// air at the player is known (the server tells it), and walls have to do for the rest.
/// </summary>
public sealed class SoundAirSystem : EntitySystem
{
    [Dependency] private CommSystem _comms = default!;
    [Dependency] private AirSystem _air = default!;
    [Dependency] private BreathingSystem _breathing = default!;
    [Dependency] private AltClickSystem _player = default!;
    [Dependency] private ClientNetworkManager _network = default!;

    private Vector3D<double>? _body;
    private float _here = float.PositiveInfinity;
    private bool _stands;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 49; // just before SoundSystem places the sounds

    public override void Update(float deltaTime)
    {
        _body = null;
        _here = float.PositiveInfinity;
        // A ghost hears everything.
        if (AdminGhostSystem.FindGhost(Core.World) != Entity.Null) return;
        var body = _player.LocalPlayer();
        if (body == Entity.Null || !body.Has<TransformComponent>()) return;
        var at = body.Get<TransformComponent>().Position + (CombatMovementSystem.UpOf(body) * _comms.Rules.BodyMiddle).ToDouble();
        _body = at;
        _stands = body.Has<CombatMovementComponent>() && body.Get<CombatMovementComponent>().Grounded;
        _here = _network.IsConnected ? _breathing.Told?.Pressure ?? float.PositiveInfinity : _air.AirAt(at).Pressure;
    }

    /// <summary>The share of a sound's loudness that gets to the player.</summary>
    public float Share(Vector3D<double> source)
    {
        if (_body is not { } body || (body - source).Length <= _comms.Rules.Touch) return 1f;
        float here = _comms.Rules.Share(_here, _here);
        return here <= 0f || _network.IsConnected ? here : MathF.Min(here, _comms.Rules.Share(_here, _air.AirAt(source, waves: false).Pressure));
    }

    /// <summary>The same for a sound that comes through the ship or ground the player is on: the air there passes it on, and else their feet do.</summary>
    public float SolidShare() => _body == null ? 1f : _comms.Rules.SolidShare(_here, _stands);
}
