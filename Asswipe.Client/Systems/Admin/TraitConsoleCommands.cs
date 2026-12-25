using Arch.Core.Extensions;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Data.Skills;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Systems.Skills;
using LiteNetLib;

namespace Asswipe.Client.Systems.Admin;

/// <summary>
/// The <c>skill</c>, <c>talent</c> and <c>attribute</c> commands: show or change what someone is good at, by name. On a server
/// they are for admins and only ask: the server makes the change and answers.
/// </summary>
public sealed class TraitConsoleCommands : EntitySystem
{
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private CombatConsoleCommands _combat = default!;
    [Dependency] private ClientNetworkManager _network = default!;
    [Dependency] private AdminSystem _admin = default!;
    [Dependency] private TraitSystem _traits = default!;

    private static readonly QueryDescription Bodies = new QueryDescription().WithAll<CombatMovementComponent>();

    public override void RegisterSystem()
    {
        Core.NetworkMessageManager.Subscribe<TraitAnswerMessage>((_, m) => _console.Print(m.Text, m.Done ? ConsoleLineKind.Success : ConsoleLineKind.Error));
        Add("skill", TraitKind.Skill, "skill <me|entity> [skill] [level|+n|-n]", "Show someone's skills, give them one, or set or shift its level (0 to 100).");
        Add("talent", TraitKind.Talent, "talent <me|entity> [talent] [level|+n|-n]", "Show someone's talents, give them one, or set or shift its level (0 takes it away).");
        Add("attribute", TraitKind.Attribute, "attribute <me|entity> [attribute] [n|-n]", "Show someone's attributes, or shift one up or down by a number.", "attr");
    }

    private void Add(string name, TraitKind kind, string usage, string help, params string[] aliases) =>
        _console.Commands.Register(name, usage, help, ctx => Run(ctx, kind, usage), aliases);

    private void Run(ConsoleContext ctx, TraitKind kind, string usage)
    {
        if (ctx.Args.Length == 0) { ctx.Error("Usage: " + usage); return; }
        if (!TryGetWho(ctx, out var who)) return;
        if (ctx.Args.Length == 1) { Show(ctx, who, kind); return; }
        if (!TraitChange.TryParse(kind, ctx.Args.AsSpan(1), out var change)) { ctx.Error("Usage: " + usage); return; }
        if (_network.IsConnected) { Ask(ctx, who, change); return; }
        if (_traits.Change(who, change, out string said)) ctx.Success(said);
        else ctx.Error(said);
    }

    private void Ask(ConsoleContext ctx, Entity who, TraitChange change)
    {
        if (!_admin.IsAdmin) { ctx.Error("Admins only."); return; }
        if (!who.Has<NetworkIdComponent>()) { ctx.Error("The server doesn't know who that is."); return; }
        if (_network.Connection.ServerPeer is not { } peer) { ctx.Error("Not connected."); return; }
        Core.NetworkMessageManager.SendMessage(peer, new TraitRequestMessage { Target = who.Get<NetworkIdComponent>().NetId.Id, Change = change }, DeliveryMethod.ReliableOrdered);
        ctx.Success("Asked the server.");
    }

    /// <summary>"me" (or "player") is the body being steered; anything else is as in the other commands.</summary>
    private bool TryGetWho(ConsoleContext ctx, out Entity who)
    {
        if (ctx.Args[0].ToLowerInvariant() is not ("me" or "player")) return _combat.TryGetTarget(ctx, 0, out who);
        var body = Entity.Null;
        Core.World.Query(in Bodies, (Entity e, ref CombatMovementComponent m) => { if (m.PlayerControlled) body = e; });
        who = body;
        if (who == Entity.Null) ctx.Error("You are not in a body.");
        return who != Entity.Null;
    }

    private void Show(ConsoleContext ctx, Entity who, TraitKind kind)
    {
        var section = CharacterSheet.Of(who, Proto.EnumeratePrototypes<SkillPrototype>())
            .Single(s => s.Title == kind + "s");
        ctx.Print(section.Entries.Count == 0 ? $"{section.Title}: none." : section.Title + ":");
        foreach (var entry in section.Entries) ctx.Print($"  {entry.Name,-20} {entry.Value}");
    }
}
