using Arch.Core.Extensions;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.Admin;
using Asswipe.Client.Systems.Movement;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using LiteNetLib;
using Silk.NET.Maths;
using Asswipe.Client.Systems.Combat;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.Systems.Wormholes;

namespace Asswipe.Client.Systems.Networking;

/// <summary>
/// The client half of server-side spawning. The server spawns a PlayerCharacter per connection and sends
/// <see cref="AssignedPlayerEntityMessage"/> with its NetId; when that entity has replicated, this system makes it the local
/// player: <see cref="PredictedLocallyComponent"/> (the client simulates it and ignores the server's copy of its movement and
/// aim state; ClientPacketConsumerSystem only snaps its position back past a metre of error), PlayerControlled + tank lane
/// controls, and the aim camera. Every frame after input has been read it sends the character's intents and aim as a
/// <see cref="PlayerInputMessage"/>; the server applies them to its copy (authoritative position, health, hits).
///
/// <para>On disconnect every replicated entity is removed (the registry alone forgetting them left them in the world).</para>
///
/// Main / -72: after AimCameraSystem (-77) and CombatInputSystem (-75) have written this frame's intents, before the
/// physics phase consumes the edge-triggered ones.
/// </summary>
public sealed class NetworkPlayerSystem : EntitySystem
{
    [Dependency] private ClientNetworkManager _network = default!;
    [Dependency] private NetworkEntityRegistry _registry = default!;
    [Dependency] private ClientPacketConsumerSystem _packets = default!;
    [Dependency] private AimCameraSystem _aimCamera = default!;
    [Dependency] private SinglePlayerSystem _singlePlayer = default!;
    [Dependency] private CombatActionSystem _combat = default!;
    [Dependency] private AdminGhostSystem _ghosts = default!;
    [Dependency] private WormholeSystem _wormholes = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private GravitySystem _gravity = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -72;

    private static readonly QueryDescription Replicated = new QueryDescription().WithAll<ReplicatedTag>();
    private readonly List<Entity> _scratch = new();

    /// <summary>NetId of the character the server assigned to us (0 = none yet).</summary>
    public uint AssignedNetId { get; private set; }
    public Entity LocalPlayer { get; private set; } = Entity.Null;
    public uint InputSequence { get; private set; }
    /// <summary>Stop sending input (tests).</summary>
    public bool SendInput = true;
    /// <summary>Optional per-frame input injector for automated network replication tests (runs after CombatInputSystem, before Capture and CombatMovementSystem).</summary>
    public Action<Entity>? TestInputHook;
    private float _inputAccum;
    private PlayerButtons _lastButtons;

    // ------------------------------------------------------------------ reconciliation
    private const int HistorySize = 256;
    private readonly (uint Seq, Vector3D<double> Pos)[] _history = new (uint, Vector3D<double>)[HistorySize];
    /// <summary>Accept this much disagreement with the server (plus a little per m/s, for tick/frame timing) before correcting.</summary>
    public const double CorrectionThreshold = 0.5;
    public const double CorrectionPerSpeed = 0.1;
    public Vector3D<double> LastServerPosition { get; private set; }
    public double LastError { get; private set; }
    public int Corrections { get; private set; }

    /// <summary>Newest input that started a firearm step or pulled the trigger.</summary>
    public uint LastHandlingSequence { get; private set; }
    public int FirearmAdopted { get; private set; }
    public int FirearmHeld { get; private set; }
    /// <summary>Adoptions where the server's rounds/chamber/slide/hammer/safety differed from the prediction.</summary>
    public int FirearmMispredicted { get; private set; }

    private bool _connectPending;
    private bool _disconnectPending;

    public override void RegisterSystem()
    {
        Core.NetworkMessageManager.Subscribe<AssignedPlayerEntityMessage>(OnAssigned);
        _combat.ParryReported += OnParryReported;
        _packets.EntityReplicated += OnEntityReplicated;
        _packets.PredictedTransformReceived += Reconcile;
        _packets.PredictedFirearmReceived += ReconcileFirearm;
        _network.Connected += () => _connectPending = true;
        _network.Disconnected += _ => _disconnectPending = true;
    }

    private void OnAssigned(NetPeer? peer, AssignedPlayerEntityMessage msg)
    {
        Unbind();
        AssignedNetId = msg.Role == PlayerRole.Body ? msg.NetEntityId : 0;
        Array.Clear(_history);
        if (msg.Role != PlayerRole.Body)
        {
            if (!_ghosts.Haunt(msg.Role == PlayerRole.AdminGhost, out var error)) LogWarning(error);
            else _ghosts.Adopt(msg.NetEntityId, msg.Bag);
            return;
        }
        LogInfo($"Server assigned player entity NetId {msg.NetEntityId}.");
        if (_registry.TryGetEntity(new NetEntity(msg.NetEntityId), out var e) && e.IsAlive())
            Bind(e);
    }

    /// <summary>Combat is simulated here, not on the server: when the character this client controls takes part in a parry,
    /// the digest goes to the server, which only checks that the numbers are possible and agree with the other side's.</summary>
    private void OnParryReported(ParryContactMessage msg)
    {
        if (!_network.IsConnected || AssignedNetId == 0 || _network.Connection.ServerPeer is not { } peer) return;
        if (msg.AttackerNetId != AssignedNetId && msg.DefenderNetId != AssignedNetId) return;
        Core.NetworkMessageManager.SendMessage(peer, msg, DeliveryMethod.ReliableOrdered);
    }

    private void OnEntityReplicated(Entity e, uint netId)
    {
        if (AssignedNetId != 0 && netId == AssignedNetId)
            Bind(e);
    }

    private void Bind(Entity e)
    {
        if (e == LocalPlayer) return;
        // Only what moves is predicted; anything else just follows the server.
        if (e.Has<CombatMovementComponent>())
        {
            if (!e.Has<PredictedLocallyComponent>()) AddComponent(e, new PredictedLocallyComponent());
            e.Get<CombatMovementComponent>().TankLaneControls = true;
        }
        LocalPlayer = e;
        _network.Connection.LocalPlayerEntity = e;
        if (!_ghosts.Enter(e, out var error)) LogWarning(error);
        LogInfo($"Local player is entity #{e.Id} (NetId {AssignedNetId}).");
    }

    /// <summary>Stops predicting the body we had, so the server's copy of it applies again.</summary>
    private void Unbind()
    {
        if (LocalPlayer != Entity.Null && LocalPlayer.IsAlive() && LocalPlayer.Has<PredictedLocallyComponent>())
            RemoveComponent<PredictedLocallyComponent>(LocalPlayer);
        LocalPlayer = Entity.Null;
        _network.Connection.LocalPlayerEntity = Entity.Null;
    }

    private float _frameDt = 1f / 60f;

    public override void Update(float deltaTime)
    {
        _frameDt = Math.Clamp(deltaTime, 0f, 0.25f);
        if (_connectPending)
        {
            _connectPending = false;
            // A server owns the world now: drop the single-player map (and its player) if one was up.
            if (_singlePlayer.ActiveMap.Length > 0) _singlePlayer.Leave();
            InputSequence = 0;
            Array.Clear(_history);
            LastHandlingSequence = 0;
            Corrections = 0;
        }

        if (_disconnectPending)
        {
            _disconnectPending = false;
            DropReplicatedWorld();
        }

        if (LocalPlayer != Entity.Null && !LocalPlayer.IsAlive())
            LocalPlayer = Entity.Null;

        if (!SendInput || !_network.IsConnected || LocalPlayer == Entity.Null) return;
        TestInputHook?.Invoke(LocalPlayer);
        var peer = _network.Connection.ServerPeer;
        if (peer == null) return;

        var msg = PlayerInputApplier.Capture(LocalPlayer, InputSequence + 1);
        bool urgent = PlayerInputApplier.HasHandling(msg) || msg.Buttons != _lastButtons;
        _inputAccum += deltaTime;
        if (!urgent && _inputAccum < (1f / 60f)) return;
        _inputAccum = 0f;
        _lastButtons = msg.Buttons;
        msg.Sequence = ++InputSequence;

        if (LocalPlayer.Has<MachineStationComponent>() && LocalPlayer.Get<MachineStationComponent>() is var station && _registry.TryGetNetId(station.Machine, out var at))
            (msg.Station, msg.StationBoard) = (at.Id, station.Board);
        // Where we were when this input went out: the server's position once it has applied input N should match the
        // position we had when we sent N + 1 (one simulation step later).
        _history[InputSequence % HistorySize] = (InputSequence, LocalPlayer.Get<TransformComponent>().Position);
        if (PlayerInputApplier.HasHandling(msg)) LastHandlingSequence = InputSequence;
        Core.NetworkMessageManager.SendMessage(peer, msg, urgent ? DeliveryMethod.ReliableOrdered : DeliveryMethod.Sequenced);
    }

    /// <summary>
    /// Compares the server's position with what we predicted for the same input (by its <see cref="InputAckComponent"/>),
    /// not with where we are now (which is a round trip ahead). Past the threshold the difference is added to the current
    /// position (and to the history after it), so a correction keeps our momentum instead of snapping back in time. At rest
    /// we settle onto the server position.
    /// </summary>
    private void Reconcile(Entity e, TransformComponent server)
    {
        if (e != LocalPlayer || !e.Has<TransformComponent>()) return;
        LastServerPosition = server.Position;
        ref var local = ref e.Get<TransformComponent>();

        uint ack = e.Has<InputAckComponent>() ? e.Get<InputAckComponent>().Sequence : 0;
        // The server applied input N and then kept simulating it until N + 1 arrived, so its position lies somewhere on the
        // path we predicted between sending N + 1 and N + 2. Measure the error to that segment, not to one end of it.
        // When N is our newest input, the far end is where this frame's step will take us (the server may already be there).
        var move = e.Has<CombatMovementComponent>() ? e.Get<CombatMovementComponent>() : default;
        var a = local.Position;
        var b = local.Position + (move.Velocity * _frameDt).ToDouble();
        var s1 = _history[(ack + 1) % HistorySize];
        var s2 = _history[(ack + 2) % HistorySize];
        if (ack != 0 && s1.Seq == ack + 1)
        {
            a = s1.Pos;
            if (s2.Seq == ack + 2) b = s2.Pos;
        }
        // One of us may have gone through a wormhole or aboard a ship a moment before the other.
        server.Position = SameSide(server.Position, a);
        var ab = b - a;
        double len2 = Vector3D.Dot(ab, ab);
        double t = len2 > 1e-9 ? Math.Clamp(Vector3D.Dot(server.Position - a, ab) / len2, 0, 1) : 0;
        var error = server.Position - (a + ab * t);
        LastError = error.Length;
        double speed = move.Velocity.Length();
        bool atRest = speed < 0.1 && move.Intent.Move == System.Numerics.Vector2.Zero;

        if (LastError > CorrectionThreshold + speed * CorrectionPerSpeed)
        {
            local.Position += error;
            for (int i = 0; i < HistorySize; i++)
                if (_history[i].Seq > ack) _history[i].Pos += error;
            Corrections++;
            LogInfo($"Corrected prediction by {LastError:0.00} m (input {ack}, speed {speed:0.0} m/s).");
        }
        if (move.Mode == MovementMode.Float) FollowTurn(e, server.Rotation);
        else if (atRest && SameSide(LastServerPosition, local.Position) - local.Position is { Length: > 0.01 } off)
        {
            local.Position += off * 0.2;
        }
    }

    /// <summary>A tumble that began a moment apart stays apart, so a floating body eases toward how the server has it.</summary>
    private void FollowTurn(Entity e, System.Numerics.Quaternion server)
    {
        ref var local = ref e.Get<TransformComponent>();
        var off = System.Numerics.Quaternion.Normalize(server * System.Numerics.Quaternion.Inverse(local.Rotation));
        float height = _gravity.Rules.CenterHeight;
        var center = local.Position + (System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitY, local.Rotation) * height).ToDouble();
        _gravity.Turn(e, ref e.Get<CombatMovementComponent>(), ref local, center, System.Numerics.Quaternion.Slerp(System.Numerics.Quaternion.Identity, off, FollowShare), height);
    }

    /// <summary>The share of the difference a floating body makes up with each report.</summary>
    private const float FollowShare = 0.1f;

    private Vector3D<double> SameSide(in Vector3D<double> server, in Vector3D<double> ours) => _wormholes.SameSide(_ships.SameSide(server, ours), ours);

    /// <summary>
    /// The server's firearm replaces ours once it has simulated every input that carried a handling step or a trigger
    /// press; until then ours is ahead (a step or shot the server hasn't seen yet) and the server copy is skipped. Likewise
    /// while the server is still timing a step we already completed. Our own intent (held trigger, drawn state) is kept.
    /// </summary>
    private void ReconcileFirearm(Entity e, FirearmComponent server)
    {
        if (e != LocalPlayer || !e.Has<FirearmComponent>()) return;
        uint ack = e.Has<InputAckComponent>() ? e.Get<InputAckComponent>().Sequence : 0;
        if (ack < LastHandlingSequence) { FirearmHeld++; return; }

        ref var local = ref e.Get<FirearmComponent>();
        // The server runs a step's timer a little behind us (it started it one trip later). While it is still inside a step
        // we already finished, or a different one, we are ahead: keep ours until it catches up.
        if (server.Busy && (!local.Busy || local.Step != server.Step)) { FirearmHeld++; return; }
        float stepTime = server.Busy ? MathF.Max(server.StepTime, local.StepTime) : 0f;
        if (local.Initialized && !local.Busy && (local.MagazineInserted != server.MagazineInserted || local.MagazineRounds != server.MagazineRounds ||
            local.Chamber != server.Chamber || local.SlideLocked != server.SlideLocked || local.HammerCocked != server.HammerCocked ||
            local.Safety != server.Safety || local.ShotsFired != server.ShotsFired))
        {
            FirearmMispredicted++;
            LogInfo($"Firearm corrected by the server: {Asswipe.Shared.Weapons.FirearmMechanics.Describe(server)}");
        }
        var intent = local.Intent;
        local = server;
        local.Intent = intent;
        if (local.Busy) local.StepTime = stepTime;
        FirearmAdopted++;
    }

    private void DropReplicatedWorld()
    {
        _ghosts.Reset();
        if (LocalPlayer != Entity.Null) _aimCamera.Disable();
        AssignedNetId = 0;
        LocalPlayer = Entity.Null;

        _scratch.Clear();
        Core.World.Query(in Replicated, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
            if (e.IsAlive()) DespawnEntity(e);
        _registry.Clear();
        if (_scratch.Count > 0)
            LogInfo($"Disconnected: removed {_scratch.Count} replicated entities.");
    }
}
