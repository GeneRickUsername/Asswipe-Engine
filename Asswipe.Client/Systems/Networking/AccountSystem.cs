using Asswipe.Client.Services;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network.Accounts;
using Asswipe.Shared.Network.Messages;
using LiteNetLib;

namespace Asswipe.Client.Systems.Networking;

/// <summary>
/// The <c>login</c> and <c>register</c> commands. What was typed is held in memory (never saved), so it can be typed
/// before connecting and is used again on reconnect.
/// </summary>
public sealed class AccountSystem : EntitySystem
{
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private ClientNetworkManager _network = default!;

    private readonly KnownServers _known = new(KnownServers.DefaultPath);
    private Credentials? _credentials;
    private AccountHelloMessage? _hello; // the current connection's, once it has checked out
    private bool _loggedIn;

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    public override void RegisterSystem()
    {
        _console.Commands.Register("login", "login <username> <password>", "Log in to a server (before or after connecting).", ctx => Enter(ctx, register: false));
        _console.Commands.Register("register", "register <username> <password>", "Make an account on a server and log in.", ctx => Enter(ctx, register: true));
        _console.Commands.HideArguments("login");
        _console.Commands.HideArguments("register");
        Core.NetworkMessageManager.Subscribe<AccountHelloMessage>(OnHello);
        Core.NetworkMessageManager.Subscribe<AccountStatusMessage>(OnStatus);
        _network.Disconnected += _ => (_hello, _loggedIn) = (null, false);
    }

    public override void Update(float deltaTime) { }

    private void Enter(ConsoleContext ctx, bool register)
    {
        if (ctx.Args.Length < 2) { ctx.Error($"Usage: {(register ? "register" : "login")} <username> <password>"); return; }
        if (_loggedIn) { ctx.Error("You are already logged in. Disconnect first."); return; }
        var credentials = new Credentials(register, ctx.Args[0], ctx.Rest(1));
        if (register && AccountStore.Problem(credentials.Username, credentials.Password) is { } problem) { ctx.Error(problem); return; }
        _credentials = credentials;
        if (_hello != null) Send();
        else ctx.Success("Will be used when you connect.");
    }

    private void OnHello(NetPeer? _, AccountHelloMessage hello)
    {
        if (_network.Connection.ServerPeer is not { } peer) return;
        string address = $"{peer.Address}:{peer.Port}";
        bool trusted;
        try { trusted = ServerKey.Verify(hello.IdentityKey, hello.ExchangeKey, hello.Signature) && _known.Trust(address, hello.IdentityKey); }
        catch (Exception ex) { LogError($"Could not read {_known.FilePath}: {ex.Message}"); trusted = false; }
        if (!trusted)
        {
            Tell($"Not logging in: {address} is not the server it was before. If you reset it yourself, remove it from {_known.FilePath}.");
            _network.Disconnect();
            return;
        }
        _hello = hello;
        if (_credentials != null) Send();
        else Tell("Log in with: login <username> <password> (or register <username> <password>).");
    }

    private void Send()
    {
        if (_network.Connection.ServerPeer is not { } peer || _hello is not { } hello || _credentials is not { } credentials) return;
        if (LoginChannel.Seal(hello, credentials) is { } login)
            Core.NetworkMessageManager.SendMessage(peer, login, DeliveryMethod.ReliableOrdered);
    }

    private void OnStatus(NetPeer? _, AccountStatusMessage m)
    {
        if (m.Refused.Length > 0)
        {
            _credentials = null;
            Tell($"The server did not let you in: {m.Refused}");
            return;
        }
        _loggedIn = true;
        if (_credentials is { } used) _credentials = used with { Register = false };
        LogInfo($"Logged in as {m.Name}{(m.Admin ? " (admin)" : "")}.");
    }

    // Something the player has to act on: show it in the console and open it.
    private void Tell(string message)
    {
        LogWarning(message);
        _console.Print(message);
        _console.SetOpen(true);
    }
}
