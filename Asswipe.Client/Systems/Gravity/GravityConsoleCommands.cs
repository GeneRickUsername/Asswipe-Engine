using System.Globalization;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Gravity;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Gravity;

namespace Asswipe.Client.Systems.Gravity;

/// <summary>
/// <c>gravity</c>: the pull where the player is. <c>gravity box &lt;size&gt; &lt;g&gt; [x y z]</c> puts a gravity box around them,
/// which pulls along x y z (down when left out). <c>gravity clear</c> takes them all away.
/// </summary>
public sealed class GravityConsoleCommands : EntitySystem
{
    private const string Usage = "gravity [box <size m> <g> [x y z] | clear]", Box = "GravityBox";

    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private CombatConsoleCommands _combat = default!;
    [Dependency] private GravitySystem _gravity = default!;
    [Dependency] private ClientNetworkManager _network = default!;

    public override void RegisterSystem() => _console.Commands.Register("gravity", Usage, "The gravity where you are, or a box with its own.", Run);

    private void Run(ConsoleContext ctx)
    {
        if (!_combat.TryGetTarget(ctx, int.MaxValue, out var player)) return;
        var at = player.Get<TransformComponent>().Position;
        if (ctx.Args.Length == 0)
        {
            Vector3 pull = _gravity.At(at);
            ctx.Print(string.Create(CultureInfo.InvariantCulture, $"{pull.Length():0.00} g, toward {pull.X:0.00} {pull.Y:0.00} {pull.Z:0.00}"));
            return;
        }
        if (_network.IsConnected) { ctx.Error("This only works in single player."); return; }
        if (ctx.Args[0] == "clear")
        {
            var boxes = new List<Entity>();
            Core.World.Query(new QueryDescription().WithAll<GravityBoxComponent>(), (Entity e) => boxes.Add(e));
            foreach (var box in boxes) DespawnEntity(box);
            ctx.Print($"{boxes.Count} gravity boxes gone.");
            return;
        }
        var numbers = ctx.Args.Skip(1).Select(a => float.TryParse(a, CultureInfo.InvariantCulture, out float n) && float.IsFinite(n) ? n : float.NaN).ToArray();
        if (ctx.Args[0] != "box" || numbers.Length is not (2 or 5) || numbers.Any(float.IsNaN) || numbers[0] <= 0f || numbers[1] < 0f) { ctx.Error(Usage); return; }
        Vector3 down = numbers.Length == 5 ? new Vector3(numbers[2], numbers[3], numbers[4]) : -Vector3.UnitY;
        if (down.LengthSquared() < 1e-6f) { ctx.Error(Usage); return; }
        var made = Core.PrototypeManager.SpawnFromPrototype(Box);
        ref var t = ref made.Get<TransformComponent>();
        t.Position = at;
        t.Rotation = QuaternionExtensions.CreateFromTwoVectors(-Vector3.UnitY, down);
        ref var field = ref made.Get<GravityBoxComponent>();
        (field.Size, field.Strength) = (new Vector3(numbers[0]), numbers[1]);
        ctx.Print("Made a gravity box around you.");
    }
}
