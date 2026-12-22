using Asswipe.Client.Services;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network.Accounts;
using Asswipe.Shared.Network.Messages;
using LiteNetLib;

namespace Asswipe.Client.Systems.Networking;

/// <summary>Logs in to a server with this installation's <see cref="AccountIdentity"/>, and the <c>name</c> command.</summary>
public sealed class AccountSystem : EntitySystem
{
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private ClientNetworkManager _network = default!;

    private AccountIdentity? _identity;

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    public override void RegisterSystem()
    {
        _console.Commands.Register("name", "name [new name]", "Show or set your player name (servers see it from your next connect).", Name);
        Core.NetworkMessageManager.Subscribe<AccountChallengeMessage>(OnChallenge);
        Core.NetworkMessageManager.Subscribe<AccountStatusMessage>(OnStatus);
    }

    public override void Update(float deltaTime) { }

    // Loaded on first use, so offline play never touches the file.
    private AccountIdentity? Identity()
    {
        try { return _identity ??= AccountIdentity.LoadOrCreate(AccountIdentity.DefaultPath); }
        catch (Exception ex) { LogError($"Could not read your account file {AccountIdentity.DefaultPath}: {ex.Message}"); return null; }
    }

    private void OnChallenge(NetPeer? _, AccountChallengeMessage m)
    {
        if (_network.Connection.ServerPeer is not { } peer) return;
        if (Identity() is not { } identity) { _network.Disconnect(); return; }
        var login = new AccountLoginMessage { PublicKey = identity.PublicKey, Signature = identity.Sign(m.Challenge), Name = identity.Name };
        Core.NetworkMessageManager.SendMessage(peer, login, DeliveryMethod.ReliableOrdered);
    }

    private void OnStatus(NetPeer? _, AccountStatusMessage m)
    {
        if (m.Refused.Length > 0)
        {
            LogWarning($"The server did not let you in: {m.Refused}");
            _network.Disconnect();
            return;
        }
        LogInfo($"Logged in as {m.Name}{(m.Admin ? " (admin)" : "")}.");
    }

    private void Name(ConsoleContext ctx)
    {
        if (Identity() is not { } identity) { ctx.Error("Your account file can't be read."); return; }
        string name = ctx.Rest(0).Trim();
        if (name.Length == 0) { ctx.Print(identity.Name.Length > 0 ? identity.Name : "No name set; servers give you one."); return; }
        if (name.Length > AccountStore.MaxNameLength) { ctx.Error($"At most {AccountStore.MaxNameLength} characters."); return; }
        identity.Rename(name);
        ctx.Success(_network.IsConnected ? "Saved. Reconnect to use it here." : "Saved.");
    }
}
