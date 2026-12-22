using Asswipe.Client.Services;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network.Messages;
using LiteNetLib;

namespace Asswipe.Client.Systems.Admin;

/// <summary>
/// Whether this player may use admin tools (the spawn menu, <c>aghost</c>): always offline; on a server only after
/// <c>adminlogin</c> with the server's admin password.
/// </summary>
public sealed class AdminSystem : EntitySystem
{
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private ClientNetworkManager _network = default!;

    private bool _granted;

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    public bool IsAdmin => !_network.IsConnected || _granted;

    public override void RegisterSystem()
    {
        _console.Commands.Register("adminlogin", "adminlogin <password>", "Become an admin on the server you are connected to.", Login);
        Core.NetworkMessageManager.Subscribe<AdminStatusMessage>((_, m) =>
        {
            _granted = m.Admin;
            if (m.Admin) LogInfo("The server made you an admin.");
            else LogWarning("The server refused the admin login.");
        });
    }

    private void Login(ConsoleContext ctx)
    {
        if (!_network.IsConnected || _network.Connection.ServerPeer is not { } peer) { ctx.Error("Offline you are always an admin."); return; }
        string password = ctx.Rest(0);
        if (password.Length == 0) { ctx.Error("Usage: adminlogin <password>"); return; }
        Core.NetworkMessageManager.SendMessage(peer, new AdminLoginMessage { Password = password }, DeliveryMethod.ReliableOrdered);
        ctx.Success("Sent.");
    }

    public override void Update(float deltaTime)
    {
        if (!_network.IsConnected) _granted = false;
    }
}
