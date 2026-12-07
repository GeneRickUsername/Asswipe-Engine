using Arch.Core.Extensions;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.Movement;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Components;
using LiteNetLib;
using Silk.NET.Maths;
using Asswipe.Engine.Extensions;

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

    // ------------------------------------------------------------------ reconciliation
    private const int HistorySize = 256;
    private readonly (uint Seq, Vector3D<double> Pos)[] _history = new (uint, Vector3D<double>)[HistorySize];
    /// <summary>Accept this much disagreement with the server (plus a little per m/s, for tick/frame timing) before correcting.</summary>
    public const double CorrectionThreshold = 0.5;
    public const double CorrectionPerSpeed = 0.1;
    public Vector3D<double> LastServerPosition { get; private set; }
    public double LastError { get; private set; }
    public int Corrections { get; private set; }

    private bool _connectPending;
    private bool _disconnectPending;

    public override void RegisterSystem()
    {
        Core.NetworkMessageManager.Subscribe<AssignedPlayerEntityMessage>(OnAssigned);
        _packets.EntityReplicated += OnEntityReplicated;
        _packets.PredictedTransformReceived += Reconcile;
        _network.Connected += () => _connectPending = true;
        _network.Disconnected += _ => _disconnectPending = true;
    }

    private void OnAssigned(NetPeer? peer, AssignedPlayerEntityMessage msg)
    {
        AssignedNetId = msg.NetEntityId;
        LocalPlayer = Entity.Null;
        LogInfo($"Server assigned player entity NetId {msg.NetEntityId}.");
        if (_registry.TryGetEntity(new NetEntity(msg.NetEntityId), out var e) && e.IsAlive())
            Bind(e);
    }

    private void OnEntityReplicated(Entity e, uint netId)
    {
        if (AssignedNetId != 0 && netId == AssignedNetId)
            Bind(e);
    }

    private void Bind(Entity e)
    {
        if (!e.Has<PredictedLocallyComponent>())
            AddComponent(e, new PredictedLocallyComponent());
        if (e.Has<CombatMovementComponent>())
        {
            ref var move = ref e.Get<CombatMovementComponent>();
            move.PlayerControlled = true;
            move.TankLaneControls = true;
        }
        LocalPlayer = e;
        _network.Connection.LocalPlayerEntity = e;
        if (e.Has<CharacterRigComponent>())
            _aimCamera.Enable();
        LogInfo($"Local player is entity #{e.Id} (NetId {AssignedNetId}); predicting it locally.");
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
        var peer = _network.Connection.ServerPeer;
        if (peer == null) return;

        var msg = PlayerInputApplier.Capture(LocalPlayer, ++InputSequence);
        // Where we were when this input went out: the server's position once it has applied input N should match the
        // position we had when we sent N + 1 (one simulation step later).
        _history[InputSequence % HistorySize] = (InputSequence, LocalPlayer.Get<TransformComponent>().Position);
        Core.NetworkMessageManager.SendMessage(peer, msg, DeliveryMethod.ReliableOrdered);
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
        else if (atRest && (server.Position - local.Position).Length > 0.01)
        {
            local.Position += (server.Position - local.Position) * 0.2;
        }
    }

    private void DropReplicatedWorld()
    {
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
