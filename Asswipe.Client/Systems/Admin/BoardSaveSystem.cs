using Arch.Core.Extensions;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Admin;

/// <summary>The <c>saveboard</c> command: writes the nearest machine's board to a file that can be copied into a prototype.</summary>
public sealed class BoardSaveSystem : EntitySystem
{
    [Dependency] private DevConsoleSystem _console = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    private static readonly QueryDescription Boards = new QueryDescription().WithAll<BoardComponent, TransformComponent>();
    private static readonly QueryDescription Cameras = new QueryDescription().WithAll<CameraComponent, TransformComponent>();

    public static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create),
        "AsswipeEngine", "boards");

    public override void RegisterSystem() =>
        _console.Commands.Register("saveboard", "saveboard <name>", "Save the nearest machine's logic board to a file.", Save);

    private void Save(ConsoleContext ctx)
    {
        string name = ctx.Args.Length > 0 ? ctx.Args[0] : string.Empty;
        if (name.Length == 0 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_' && c != '-'))
        {
            ctx.Error("Usage: saveboard <name> (letters, digits, - and _)");
            return;
        }

        var from = new Vector3D<double>();
        Core.World.Query(in Cameras, (ref CameraComponent c, ref TransformComponent t) => { if (c.IsActive) from = t.Position; });
        var nearest = Entity.Null;
        double best = double.MaxValue;
        Core.World.Query(in Boards, (Entity e, ref TransformComponent t) =>
        {
            double distance = (t.Position - from).Length;
            if (distance < best) { best = distance; nearest = e; }
        });
        if (nearest == Entity.Null) { ctx.Error("There is no machine with a board."); return; }

        try
        {
            Directory.CreateDirectory(Folder);
            string path = Path.Combine(Folder, name + ".yml");
            File.WriteAllText(path, BoardYaml.Write(nearest.Get<BoardComponent>().Parts ?? new(),
                nearest.Get<BoardComponent>().Wires));
            ctx.Success($"Saved the board of machine #{nearest.Id} ({best:F1} m away) to {path}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ctx.Error($"Could not save: {e.Message}");
        }
    }
}
