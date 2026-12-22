using System.Collections.Concurrent;
using Arch.Core.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Accounts;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;
using LiteNetLib;
using LiteNetLib.Utils;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Weapons;

namespace Asswipe.Server;

public class ServerNetworkManager : EngineClass
{
    [Dependency] private readonly ServerEntityManager _entity = default!;
    [Dependency] private readonly NetworkEntityRegistry _net = default!;
    [Dependency] private readonly NetworkMessageManager _message = default!;
    [Dependency] private readonly Core _core = default!;
    [Dependency] private readonly PrototypeManager _proto = default!;
    // Systems register after this manager is constructed (and injected), so look MapSystem up when needed.
    private MapSystem _maps => _core.SystemRegistry.GetSystem<MapSystem>();

    // Arch World reference (injected or assigned during server initialization)
    private NetManager? _netServer;
    /// <summary>The players this server knows; set before <see cref="Start"/>.</summary>
    public AccountStore Accounts { get; set; } = null!;
    /// <summary>This server's identity; set before <see cref="Start"/>.</summary>
    public ServerKey Key { get; set; } = null!;
    private static readonly TimeSpan LoginTimeout = TimeSpan.FromMinutes(2); // long enough to type a password
    private readonly LoginLimiter _logins = new();
    private readonly ConcurrentQueue<Action> _hashed = new(); // password checks finished off the server thread
    private readonly ConcurrentQueue<string> _commands = new();
    private const int Port = 7777;
    private const string AppConnectionKey = "AsswipeEngine_Key";

    /// <summary>What a connecting client plays: the character with the pole + camera rig (Assets/Prototypes/PlayerCharacter.yml).</summary>
    public static string PlayerPrototype = "PlayerCharacter";
    // Track active client sessions thread-safely
    private readonly ConcurrentDictionary<NetPeer, ClientSession> _sessions = new();
    /// <summary>The logged-in sessions.</summary>
    public IEnumerable<ClientSession> ActiveSessions => _sessions.Values.Where(s => s.Account != null);

    public bool IsRunning => _netServer != null && _netServer.IsRunning;

    public void Start()
    {
        var listener = new EventBasedNetListener();

        // 1. Handle incoming connection requests
        listener.ConnectionRequestEvent += request =>
        {
            string clientKey = string.Empty;
            try
            {
                clientKey = request.Data.GetString();
            }
            catch
            {
                // Malformed payload
            }

            if (clientKey == AppConnectionKey)
            {
                request.Accept();
                LogInfo($"Client connection accepted from: {request.RemoteEndPoint}");
            }
            else
            {
                LogInfo($"Rejected connection from {request.RemoteEndPoint}: Invalid connection key.");
                request.Reject();
            }
        };

        // 2. Track peer connected: create the session and ask it to log in; its character spawns once it has.
        listener.PeerConnectedEvent += peer =>
        {
            var session = new ClientSession(peer);
            _sessions[peer] = session;
            LogInfo($"Session created for peer: {peer.Address}");
            _message.SendMessage(_netServer!, peer, LoginChannel.Hello(Key, session.Exchange), DeliveryMethod.ReliableOrdered);
        };

        // 3. Client gone: its character (and rig) goes too; PVS tells the other clients.
        listener.PeerDisconnectedEvent += (peer, disconnectInfo) =>
        {
            Contacts.Forget(peer.Id);
            // Its own character goes with it; anything it left or possessed stays in the world.
            if (_sessions.TryRemove(peer, out var session))
            {
                Logout(session);
                if (session.PlayerEntity.IsAlive())
                {
                    if (session.PlayerEntity == session.SpawnedBody) _entity.DespawnReplicated(_maps, session.PlayerEntity);
                    else Release(session);
                }
            }
            LogInfo($"Client disconnected: {peer.Address}, Reason: {disconnectInfo.Reason}");
        };

        // 4. Gameplay packets: [PacketType][...]. Messages (player input) are dispatched to their handlers.
        listener.NetworkReceiveEvent += (peer, reader, channelNumber, deliveryMethod) =>
        {
            if (reader.AvailableBytes < 1) return;
            var type = (PacketType)reader.GetByte();
            if (type == PacketType.Message)
            {
                try { _message.InvokeHandler(peer, reader); }
                catch (Exception ex) { LogWarning($"Bad message from {peer.Address}: {ex.Message}"); }
            }
        };
        _message.Subscribe<PlayerInputMessage>(OnPlayerInput);
        _message.Subscribe<ParryContactMessage>(OnParryContact);
        _message.Subscribe<MachineInputMessage>(OnMachineInput);
        _message.Subscribe<AccountLoginMessage>(OnAccountLogin);
        _message.Subscribe<AdminSpawnMessage>(OnAdminSpawn);
        _message.Subscribe<RoleRequestMessage>(OnRoleRequest);

        // 5. Handle LAN server discovery broadcasts
        listener.NetworkReceiveUnconnectedEvent += (remoteEndPoint, reader, messageType) =>
        {
            try
            {
                string msg = reader.GetString();
                if (msg == "DISCOVER_REQUEST")
                {
                    var responseWriter = new NetDataWriter();
                    responseWriter.Put("Asswipe Official Dev Server");
                    responseWriter.Put(_sessions.Count);
                    _netServer?.SendUnconnectedMessage(responseWriter, remoteEndPoint);
                }
            }
            catch
            {
                // Ignore invalid packets
            }
        };

        // Initialize NetManager
        _netServer = new NetManager(listener)
        {
            AutoRecycle = true,
            UnconnectedMessagesEnabled = true,
            BroadcastReceiveEnabled = true,
            UpdateTime = 15
        };

        if (!_netServer.Start(Port))
        {
            LogError($"Failed to bind to port {Port}. Is another instance running?");
            return;
        }

        LogInfo($"Network manager started successfully on port {Port}");
    }

    /// <summary>
    /// Spawns <see cref="PlayerPrototype"/> at the map's next player spawn, replicates it, centres the session's PVS on it
    /// and tells the client which entity is theirs (AssignedPlayerEntityMessage). The character is not PlayerControlled on
    /// the server: its intents come from that client's PlayerInputMessages.
    /// </summary>
    public Entity SpawnPlayer(ClientSession session)
    {
        var site = _maps.FindSpawn(SpawnKind.Player);
        string proto = site.Prototype.Length > 0 ? site.Prototype : PlayerPrototype;
        Entity player = _maps.SpawnCharacter(proto, site.Position, site.YawDegrees, playerControlled: false);
        if (!player.IsAlive()) { LogError($"Could not spawn '{proto}' for {session.Peer.Address}."); return Entity.Null; }

        player.Add(new InputAckComponent());
        NetEntity netEntity = _entity.RegisterReplicated(player);
        session.PlayerEntity = session.SpawnedBody = player;
        session.CameraEntity = netEntity;
        _message.SendMessage(_netServer!, session.Peer, new AssignedPlayerEntityMessage { NetEntityId = netEntity.Id }, DeliveryMethod.ReliableOrdered);
        LogInfo($"Spawned '{proto}' (NetId {netEntity.Id}) for {session.Peer.Address} at {site.Position}.");
        return player;
    }

    private void OnPlayerInput(NetPeer? peer, PlayerInputMessage input)
    {
        if (peer == null || !_sessions.TryGetValue(peer, out var session)) return;
        Entity e = session.PlayerEntity;
        if (!e.IsAlive()) return;
        if (input.Sequence != 0 && input.Sequence <= session.LastInputSequence) return; // stale / duplicate
        session.LastInputSequence = input.Sequence;
        PlayerInputApplier.Apply(e, input);
        if (e.Has<InputAckComponent>())
            e.Get<InputAckComponent>().Received = input.Sequence; // acked after the tick simulates it
    }

    private void OnMachineInput(NetPeer? peer, MachineInputMessage input)
    {
        if (peer == null || !_sessions.TryGetValue(peer, out var session) || !session.PlayerEntity.IsAlive()) return;
        _core.SystemRegistry.GetSystem<Systems.MachineServerSystem>().Receive(session.PlayerEntity, input);
    }

    private void OnAccountLogin(NetPeer? peer, AccountLoginMessage login)
    {
        if (peer == null || !_sessions.TryGetValue(peer, out var session) || session.Account != null || session.LoginPending) return;
        if (LoginChannel.Open(session.Exchange, login) is not { } credentials) { Reject(peer, "Your login could not be read."); return; }
        var (register, username, password) = credentials;
        if (register && AccountStore.Problem(username, password) is { } problem) { Reject(peer, problem); return; }
        if (!register && (username.Length > AccountStore.MaxNameLength || password.Length > AccountStore.MaxPasswordLength))
        {
            Reject(peer, "Wrong username or password.");
            return;
        }
        string address = peer.Address.ToString();
        if (!_logins.TryBegin(address, DateTime.UtcNow)) { Reject(peer, "Too many attempts. Try again in a few minutes."); return; }

        // Hashing takes a good fraction of a second, so it runs off the server thread and the answer comes back to it.
        session.LoginPending = true;
        string? stored = Accounts.Find(username)?.PasswordHash;
        Task.Run(() =>
        {
            string? created = register ? PasswordHash.Create(password) : null;
            bool right = !register && PasswordHash.Verify(password, stored);
            _hashed.Enqueue(() => FinishLogin(session, address, username, created, right));
        });
    }

    private void FinishLogin(ClientSession session, string address, string username, string? created, bool right)
    {
        session.LoginPending = false;
        NetPeer peer = session.Peer;
        if (!_sessions.TryGetValue(peer, out var current) || current != session) return; // left while we were hashing

        Account? account;
        if (created != null)
        {
            account = Accounts.Register(username, created, DateTime.UtcNow);
            if (account == null) { Reject(peer, "That username is taken."); return; }
        }
        else
        {
            account = right ? Accounts.Find(username) : null;
            if (account == null) { Reject(peer, "Wrong username or password."); return; }
            _logins.Succeeded(address);
        }
        if (ActiveSessions.Any(other => other.Account == account)) { Reject(peer, "That account is already playing here."); return; }

        session.Account = account;
        session.LoggedInAt = DateTime.UtcNow;
        LogInfo($"{peer.Address} {(created != null ? "registered" : "logged in")} as {account.Name}{(session.IsAdmin ? ", admin" : "")}.");
        SendStatus(session);
        SpawnPlayer(session);
    }

    private void SendStatus(ClientSession session) =>
        _message.SendMessage(_netServer!, session.Peer, new AccountStatusMessage { Name = session.Account!.Name, Admin = session.IsAdmin }, DeliveryMethod.ReliableOrdered);

    // The connection stays open for another try, until the login timeout.
    private void Reject(NetPeer peer, string reason)
    {
        LogWarning($"Login refused for {peer.Address}: {reason}");
        _message.SendMessage(_netServer!, peer, new AccountStatusMessage { Refused = reason }, DeliveryMethod.ReliableOrdered);
    }

    private void Logout(ClientSession session)
    {
        if (session.Account is not { } account) return;
        try { Accounts.Logout(account, session.LoggedInAt, DateTime.UtcNow); }
        catch (Exception ex) { LogError($"Could not save accounts: {ex.Message}"); }
    }

    /// <summary>A line typed at the server console; it runs on the server thread. Safe to call from any thread.</summary>
    public void QueueCommand(string line) => _commands.Enqueue(line);

    private void RunCommand(string line)
    {
        var parts = line.Trim().Split(' ', 2, StringSplitOptions.TrimEntries);
        string command = parts[0].ToLowerInvariant(), who = parts.Length > 1 ? parts[1] : "";
        if (command == "accounts")
        {
            foreach (var a in Accounts.All.OrderByDescending(a => a.LastSeen))
                LogInfo($"{a.Name}{(a.Admin ? "  [admin]" : "")}  last seen {a.LastSeen:u}  {a.SecondsPlayed / 3600:0.0} h");
        }
        else if (command is "admin" or "unadmin")
        {
            if (Accounts.Find(who) is not { } account) { LogWarning($"No account '{who}'. They have to register first; see 'accounts'."); return; }
            Accounts.SetAdmin(account, command == "admin");
            foreach (var session in ActiveSessions.Where(s => s.Account == account)) SendStatus(session);
            LogInfo($"{account.Name} is {(account.Admin ? "now" : "no longer")} an admin.");
        }
        else LogWarning("Commands: accounts, admin <name>, unadmin <name>, exit.");
    }

    private void OnAdminSpawn(NetPeer? peer, AdminSpawnMessage spawn)
    {
        if (peer == null || !_sessions.TryGetValue(peer, out var session)) return;
        if (!session.IsAdmin) { LogWarning($"Spawn refused: {peer.Address} is not an admin."); return; }
        var at = new System.Numerics.Vector3(spawn.X, spawn.Y, spawn.Z);
        if (!float.IsFinite(at.X) || !float.IsFinite(at.Y) || !float.IsFinite(at.Z)) return;
        if (string.IsNullOrEmpty(spawn.Prototype) || _proto.TryGetEntityPrototype(spawn.Prototype) is not { } prototype) return;
        if (prototype.Components.ContainsKey("CombatMovement"))
        {
            var character = _maps.SpawnCharacter(spawn.Prototype, at, 0f, playerControlled: false);
            if (character.IsAlive()) _entity.RegisterReplicated(character);
        }
        else _entity.SpawnReplicated(_core.World, spawn.Prototype, at);
        LogInfo($"Admin {peer.Address} spawned '{spawn.Prototype}' at {at}.");
    }

    private void OnRoleRequest(NetPeer? peer, RoleRequestMessage m)
    {
        if (peer == null || !_sessions.TryGetValue(peer, out var session) || session.Account == null) return;
        switch (m.Request)
        {
            case RoleRequest.Ghost:
            case RoleRequest.AdminGhost:
                bool admin = m.Request == RoleRequest.AdminGhost;
                if (admin && !session.IsAdmin) { Refuse(peer, "Admins only."); return; }
                Release(session);
                Assign(peer, 0, admin ? PlayerRole.AdminGhost : PlayerRole.Ghost);
                break;
            case RoleRequest.Possess:
                Possess(peer, session, m.Target);
                break;
            case RoleRequest.Respawn:
                Release(session);
                SpawnPlayer(session);
                break;
        }
    }

    private void Possess(NetPeer peer, ClientSession session, uint netId)
    {
        if (!_net.TryGetEntity(new NetEntity(netId), out var target) || !target.IsAlive() ||
            !target.Has<TransformComponent>() || !target.Has<SpawnedFromComponent>() || target.Has<NotPossessableComponent>())
        {
            Refuse(peer, "That can't be possessed.");
            return;
        }
        if (_sessions.Values.Any(other => other != session && other.PlayerEntity == target))
        {
            Refuse(peer, "Another player is in that.");
            return;
        }
        Release(session);
        if (!target.Has<InputAckComponent>()) target.Add(new InputAckComponent());
        session.PlayerEntity = target;
        session.CameraEntity = new NetEntity(netId);
        Assign(peer, netId, PlayerRole.Body);
        LogInfo($"{peer.Address} possessed NetId {netId}.");
    }

    /// <summary>The session stops steering; the body stays where it is.</summary>
    private static void Release(ClientSession session)
    {
        var body = session.PlayerEntity;
        session.PlayerEntity = Entity.Null;
        if (!body.IsAlive()) return;
        if (body.Has<CombatMovementComponent>()) body.Get<CombatMovementComponent>().Intent = default;
        if (body.Has<CombatActionComponent>()) body.Get<CombatActionComponent>().Intent = default;
        if (body.Has<FirearmComponent>()) body.Get<FirearmComponent>().Intent = default;
    }

    private void Assign(NetPeer peer, uint netId, PlayerRole role) =>
        _message.SendMessage(_netServer!, peer, new AssignedPlayerEntityMessage { NetEntityId = netId, Role = role }, DeliveryMethod.ReliableOrdered);

    private void Refuse(NetPeer peer, string reason) =>
        _message.SendMessage(_netServer!, peer, new RoleRefusedMessage { Reason = reason }, DeliveryMethod.ReliableOrdered);

    /// <summary>
    /// The server's whole part in combat: the clients simulate it, and the server checks their numbers. Each parry a client
    /// reports is checked against the weapons' stats and, when both sides are clients, against the other's report; a client
    /// whose numbers are mostly off is marked (<see cref="Contacts"/>), nothing is rolled back.
    /// </summary>
    private void OnParryContact(NetPeer? peer, ParryContactMessage m)
    {
        if (peer == null || !_sessions.TryGetValue(peer, out var session) || session.Account == null) return;
        var weapon = string.IsNullOrEmpty(m.AttackerWeapon) ? null : _proto.TryIndex<CombatWeaponPrototype>(m.AttackerWeapon);
        var verdict = Contacts.Submit(peer.Id, m, _clock.Elapsed.TotalSeconds, weapon);
        if (verdict is ContactVerdict.Implausible or ContactVerdict.Disagreed)
        {
            var t = Contacts.TallyOf(peer.Id);
            LogWarning($"Contact from {peer.Address} {verdict} ({t.LastFault}): {t.Failed} of {t.Contacts} contacts failed.");
            if (Contacts.Suspect(peer.Id)) LogWarning($"Client {peer.Address} is marked: most of its reported contacts do not check out.");
        }
    }

    /// <summary>The book of contacts clients reported, and how each client's numbers have checked out.</summary>
    public ContactLedger Contacts { get; } = new();
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();

    public void PollEvents()
    {
        _netServer?.PollEvents();
        while (_hashed.TryDequeue(out var finish))
        {
            try { finish(); }
            catch (Exception ex) { LogError($"Login failed: {ex.Message}"); }
        }
        while (_commands.TryDequeue(out var line))
        {
            try { RunCommand(line); }
            catch (Exception ex) { LogError($"'{line}' failed: {ex.Message}"); }
        }
        foreach (var session in _sessions.Values)
            if (session.Account == null && DateTime.UtcNow - session.ConnectedAt > LoginTimeout) session.Peer.Disconnect();
    }

    public void Stop()
    {
        _netServer?.Stop();
        foreach (var session in _sessions.Values) Logout(session);
        _sessions.Clear();
        LogInfo("Network manager stopped.");
    }
}