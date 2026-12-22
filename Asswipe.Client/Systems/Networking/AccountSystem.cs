using Asswipe.Client.Services;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network.Accounts;
using Asswipe.Shared.Network.Messages;
using LiteNetLib;

namespace Asswipe.Client.Systems.Networking;

/// <summary>
/// Joins servers with a username and password: from the server browser's login panel, or the <c>login</c> command before
/// <c>connect</c>. They are held in memory until the game closes, never saved. The server registers a username nobody has.
/// </summary>
public sealed class AccountSystem : EntitySystem
{
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private ClientNetworkManager _network = default!;

    private readonly KnownServers _known = new(KnownServers.DefaultPath);
    private Credentials? _credentials;
    private bool _loggedIn;

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    public string Username => _credentials?.Username ?? string.Empty;
    public string Password => _credentials?.Password ?? string.Empty;

    /// <summary>Why the last join failed or the server threw us out; empty once a new try starts.</summary>
    public string Error { get; private set; } = string.Empty;

    /// <summary>Connecting, or connected and waiting for the server's answer.</summary>
    public bool Joining => _network.IsConnecting || (_network.IsConnected && !_loggedIn);

    public event Action? LoggedIn;

    public override void RegisterSystem()
    {
        _console.Commands.Register("login", "login <username> <password>", "Set the login used by 'connect' and the server browser.", Login);
        _console.Commands.HideArguments("login");
        Core.NetworkMessageManager.Subscribe<AccountHelloMessage>(OnHello);
        Core.NetworkMessageManager.Subscribe<AccountStatusMessage>(OnStatus);
        _network.Disconnected += OnDisconnected;
    }

    public override void Update(float deltaTime) { }

    public void Join(string address, string username, string password)
    {
        _credentials = new Credentials(username, password);
        Error = AccountStore.Problem(username, password) ?? string.Empty;
        if (Error.Length == 0 && !_network.Connect(address)) Error = _network.Status;
    }

    private void Login(ConsoleContext ctx)
    {
        if (ctx.Args.Length < 2) { ctx.Error("Usage: login <username> <password>"); return; }
        string username = ctx.Args[0], password = ctx.Rest(1);
        if (AccountStore.Problem(username, password) is { } problem) { ctx.Error(problem); return; }
        _credentials = new Credentials(username, password);
        ctx.Success("Will be used the next time you connect.");
    }

    private void OnHello(NetPeer? _, AccountHelloMessage hello)
    {
        if (_network.Connection.ServerPeer is not { } peer) return;
        if (_credentials is not { } credentials) { Fail("Enter a username and password first."); return; }

        string address = $"{peer.Address}:{peer.Port}";
        bool trusted;
        try { trusted = ServerKey.Verify(hello.IdentityKey, hello.ExchangeKey, hello.Signature) && _known.Trust(address, hello.IdentityKey); }
        catch (Exception ex) { Fail($"Could not read {_known.FilePath}: {ex.Message}"); return; }
        if (!trusted)
        {
            LogWarning($"If {address} was reset on purpose, remove it from {_known.FilePath}.");
            Fail("This is not the same server as before, so your password was not sent. See the console.");
            return;
        }
        if (LoginChannel.Seal(hello, credentials) is { } login)
            Core.NetworkMessageManager.SendMessage(peer, login, DeliveryMethod.ReliableOrdered);
    }

    private void OnStatus(NetPeer? _, AccountStatusMessage m)
    {
        if (m.Refused.Length > 0) { Fail(m.Refused); return; }
        LogInfo($"Playing as {m.Name}{(m.Admin ? " (admin)" : "")}.");
        if (_loggedIn) return; // admin rights changed while playing
        _loggedIn = true;
        Error = string.Empty;
        LoggedIn?.Invoke();
    }

    private void Fail(string error)
    {
        Error = error;
        LogWarning(error);
        _console.Print(error, ConsoleLineKind.Error);
        _network.Disconnect();
    }

    private void OnDisconnected(DisconnectReason reason)
    {
        // Our own disconnects have already said why, if there was a reason.
        if (!_loggedIn && Error.Length == 0 && reason != DisconnectReason.DisconnectPeerCalled)
            Error = $"Could not join: {reason}.";
        _loggedIn = false;
    }
}
