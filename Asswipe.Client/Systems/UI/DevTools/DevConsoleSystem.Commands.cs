using System.Globalization;
using System.Text;
using Arch.Core.Extensions;
using Asswipe.Client.Services;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.UI;
using Asswipe.Shared.Systems.Maps;

namespace Asswipe.Client.Systems.UI.DevTools;

/// <summary>Built-in console commands. Register more from any system with <c>DevConsoleSystem.Commands.Register</c>.</summary>
public sealed partial class DevConsoleSystem
{
    [Dependency] private ClientNetworkManager _network = default!;
    [Dependency] private MapSystem _maps = default!;

    private void RegisterBuiltInCommands()
    {
        // --- Console -------------------------------------------------------------------------------
        Commands.Register("help", "help [command]", "List commands, or show one command's usage.", Help, "?");
        Commands.Register("clear", "clear", "Clear the console output.", _ =>
        {
            ref var console = ref _root.Get<DevConsoleComponent>();
            console.Lines.Clear();
            console.Dirty = true;
        }, "cls");
        Commands.Register("echo", "echo <text>", "Print text.", ctx => ctx.Print(ctx.Rest(0)));

        // --- Entities --------------------------------------------------------------------------------
        Commands.Register("spawn", "spawn <prototypeId> [x y z]", "Spawn an entity prototype, optionally at a position.", Spawn);
        Commands.Register("despawn", "despawn <entityId>", "Destroy an entity (not widgets).", Despawn, "kill");
        Commands.Register("protos", "protos [filter]", "List entity prototypes.", ListPrototypes);
        Commands.Register("widgets", "widgets [filter]", "List widget prototypes.", ListWidgets);
        Commands.Register("components", "components [filter]", "List registered component types.", ListComponents, "comps");
        Commands.Register("entities", "entities [filter]", "List live entities (filter by #id or component name).", ListEntities, "ls");
        Commands.Register("inspect", "inspect <entityId>", "Print every component and field of an entity.", Inspect);
        Commands.Register("set", "set <entityId> <Component>.<field> <value>", "Change a component field, e.g. set 12 Transform.Position 0 5 0", SetField);
        Commands.Register("addcomp", "addcomp <entityId> <Component>", "Add a default-initialised component.", AddComponent);
        Commands.Register("rmcomp", "rmcomp <entityId> <Component>", "Remove a component (refused for engine-managed ones).", RemoveComponent);

        // --- Visualizers ------------------------------------------------------------------------------
        Commands.Register("profiler", "profiler [system]", "Toggle the system profiler (optionally selecting a system).",
            ctx => UiRequests.ToggleVisualizer(Core.World, SystemProfilerViewSystem.VisualizerId, ctx.Rest(0)), "prof");
        Commands.Register("profreset", "profreset", "Reset the system profiler's rolling statistics.", ctx =>
        {
            Core.SystemRegistry.Profiler.Reset();
            ctx.Success("Profiler statistics reset.");
        });
        Commands.Register("profdump", "profdump [count]", "Print the slowest systems by average tick time.", DumpProfiler);
        Commands.Register("entityprofiler", "entityprofiler [entityId]", "Toggle the entity profiler (or open it on an entity).", EntityProfiler, "ents");
        Commands.Register("graph", "graph", "Toggle the frame-time graph (also F3).",
            _ => UiRequests.ToggleVisualizer(Core.World, FrameGraphSystem.VisualizerId), "fps");
        Commands.Register("visualizer", "visualizer <id>", "Toggle any visualizer window by widget prototype id.", ctx =>
        {
            if (ctx.Args.Length == 0) { ctx.Error("Usage: visualizer <id>"); return; }
            UiRequests.ToggleVisualizer(Core.World, ctx.Args[0], ctx.Rest(1));
        }, "vis");

        // --- Screens / app --------------------------------------------------------------------------------
        Commands.Register("screen", "screen <id|none>", "Show a menu screen (MainMenu, ServerBrowser, OptionsMenu, AudioMenu, GraphicsMenu, EditorSelector, AnimationEditor, ColliderEditor, CreatureEditor, CreatureParts, ConstraintsEditor, PoseGraphEditor) or close all.", ctx =>
        {
            string target = ctx.Args.Length == 0 ? "MainMenu" : ctx.Args[0];
            if (target.Equals("none", StringComparison.OrdinalIgnoreCase)) target = string.Empty;
            else if (Proto.TryIndex<WidgetPrototype>(target) == null) { ctx.Error($"No widget prototype '{target}'."); return; }
            UiRequests.ShowScreen(Core.World, target);
        }, "menu");
        Commands.Register("quit", "quit", "Close the game.", _ => UiRequests.Quit(Core.World), "exit");

        // --- Network ----------------------------------------------------------------------------------------
        Commands.Register("connect", "connect <host[:port]>", "Connect to a server.", ctx =>
        {
            if (ctx.Args.Length == 0) { ctx.Error("Usage: connect <host[:port]>"); return; }
            if (_network.Connect(ctx.Args[0])) ctx.Print(_network.Status);
            else ctx.Error(_network.Status);
        });
        Commands.Register("disconnect", "disconnect", "Leave the current server.", ctx =>
        {
            _network.Disconnect();
            ctx.Print("Disconnecting.");
        });
        Commands.Register("discover", "discover", "Broadcast a LAN discovery request (results show in the server browser).", ctx =>
        {
            _network.DiscoverLan();
            ctx.Print(_network.Status);
        });
        Commands.Register("netstatus", "netstatus", "Show connection status and discovered servers.", ctx =>
        {
            ctx.Print($"{_network.Status} (connected: {_network.IsConnected}, connecting: {_network.IsConnecting})");
            foreach (var server in _network.Servers)
                ctx.Print($"  {server.Name,-24} {server.Address,-22} {server.PlayerCount} players  {server.PingMs} ms");
        });
    }

    private void Help(ConsoleContext ctx)
    {
        if (ctx.Args.Length > 0)
        {
            if (!Commands.TryGet(ctx.Args[0], out var command)) { ctx.Error($"Unknown command '{ctx.Args[0]}'."); return; }
            ctx.Print($"{command.Usage}  -  {command.Help}");
            if (command.Aliases.Length > 0) ctx.Print($"  aliases: {string.Join(", ", command.Aliases)}");
            return;
        }

        foreach (var command in Commands.Commands.OrderBy(c => c.Name))
            ctx.Print($"{command.Usage,-44} {command.Help}");
    }

    // =========================================================================
    // ENTITY COMMANDS
    // =========================================================================

    private void Spawn(ConsoleContext ctx)
    {
        if (ctx.Args.Length == 0) { ctx.Error("Usage: spawn <prototypeId> [x y z]"); return; }

        string id = ctx.Args[0];
        if (!Proto.HasEntityPrototype(id))
        {
            var close = Proto.EntityPrototypeIds.Where(p => p.Contains(id, StringComparison.OrdinalIgnoreCase)).Take(8).ToList();
            ctx.Error($"No entity prototype '{id}'." + (close.Count > 0 ? $" Did you mean: {string.Join(", ", close)}?" : ""));
            return;
        }

        Dictionary<Type, Dictionary<string, object>>? overrides = null;
        if (ctx.Args.Length >= 4)
        {
            if (!TryParseDouble(ctx.Args[1], out double x) || !TryParseDouble(ctx.Args[2], out double y) || !TryParseDouble(ctx.Args[3], out double z))
            {
                ctx.Error("Position must be three numbers: spawn <prototypeId> x y z");
                return;
            }

            overrides = new Dictionary<Type, Dictionary<string, object>>
            {
                [typeof(TransformComponent)] = new() { ["position"] = new List<object> { x, y, z } }
            };
        }
        else if (ctx.Args.Length > 1)
        {
            ctx.Error("Give all three coordinates or none: spawn <prototypeId> [x y z]");
            return;
        }

        Entity entity = Core.SpawnFromPrototype(id, overrides);
        if (entity == Entity.Null || !entity.IsAlive()) { ctx.Error($"Spawning '{id}' failed (see log)."); return; }

        if (entity.Has<TransformComponent>() && !entity.Has<TransformDirtyComponent>())
            entity.Add(new TransformDirtyComponent());
        _maps.Adopt(entity);

        ctx.Success($"Spawned '{id}' as #{entity.Id}" + (overrides != null ? $" at ({ctx.Args[1]}, {ctx.Args[2]}, {ctx.Args[3]})." : "."));
    }

    private void Despawn(ConsoleContext ctx)
    {
        if (!TryGetEntityArg(ctx, 0, out var entity)) return;
        if (entity.Has<WidgetComponent>()) { ctx.Error($"#{entity.Id} is a widget; close its window or screen instead."); return; }

        int id = entity.Id;
        DespawnEntity(entity);
        ctx.Success($"Despawned #{id}.");
    }

    private void ListPrototypes(ConsoleContext ctx)
    {
        string filter = ctx.Rest(0);
        var ids = Proto.EntityPrototypeIds
            .Where(p => filter.Length == 0 || p.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p).ToList();

        PrintColumns(ctx, ids, $"{ids.Count} entity prototype(s)");
    }

    private void ListWidgets(ConsoleContext ctx)
    {
        string filter = ctx.Rest(0);
        var ids = Proto.EnumeratePrototypes<WidgetPrototype>().Select(p => p.ID)
            .Where(p => filter.Length == 0 || p.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p).ToList();

        PrintColumns(ctx, ids, $"{ids.Count} widget prototype(s)");
    }

    private void ListComponents(ConsoleContext ctx)
    {
        string filter = ctx.Rest(0);
        var names = Core.ComponentRegistry.ComponentTypes.Keys
            .Where(n => filter.Length == 0 || n.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(n => n).ToList();

        PrintColumns(ctx, names, $"{names.Count} component type(s)");
    }

    private void ListEntities(ConsoleContext ctx)
    {
        string filter = ctx.Rest(0);
        var matches = new List<Entity>();
        bool includeUi = filter.Contains("widget", StringComparison.OrdinalIgnoreCase);

        Core.World.Query(new QueryDescription(), (Entity entity) =>
        {
            if (!includeUi && entity.Has<WidgetComponent>()) return;
            if (entity.Has<UiRequestComponent>()) return;

            if (filter.Length > 0)
            {
                bool idMatch = filter.TrimStart('#') == entity.Id.ToString();
                bool componentMatch = entity.GetComponentTypes().Components.ToArray().Any(t => t.Type.Name.Contains(filter, StringComparison.OrdinalIgnoreCase));
                if (!idMatch && !componentMatch) return;
            }

            matches.Add(entity);
        });

        matches.Sort((a, b) => a.Id.CompareTo(b.Id));
        ctx.Print($"{matches.Count} entit{(matches.Count == 1 ? "y" : "ies")}{(includeUi ? "" : " (widgets hidden; filter 'widget' to include)")}:");

        foreach (var entity in matches.Take(40))
        {
            string components = string.Join(", ", entity.GetComponentTypes().Components.ToArray().Select(t => ComponentEditor.ShortName(t.Type)).OrderBy(n => n));
            ctx.Print($"  #{entity.Id,-5} {components}");
        }

        if (matches.Count > 40)
            ctx.Print($"  ... {matches.Count - 40} more (narrow the filter or use 'ents')");
    }

    private void Inspect(ConsoleContext ctx)
    {
        if (!TryGetEntityArg(ctx, 0, out var entity)) return;

        ctx.Success($"#{entity.Id} (version {entity.Version})");
        foreach (var component in ComponentEditor.GetComponents(entity).OrderBy(c => c.GetType().Name))
        {
            var type = component.GetType();
            ctx.Print($"  {ComponentEditor.ShortName(type)}");
            foreach (var field in ComponentEditor.GetFields(type))
                ctx.Print($"    {field.Name,-22} = {ComponentEditor.Format(field.GetValue(component))}");
        }
    }

    private void SetField(ConsoleContext ctx)
    {
        if (ctx.Args.Length < 3) { ctx.Error("Usage: set <entityId> <Component>.<field> <value>"); return; }
        if (!TryGetEntityArg(ctx, 0, out var entity)) return;

        string path = ctx.Args[1];
        int dot = path.LastIndexOf('.');
        if (dot <= 0 || dot == path.Length - 1) { ctx.Error("Field must be written as Component.field, e.g. Transform.Position"); return; }

        Type? type = ComponentEditor.ResolveComponentType(Core.ComponentRegistry, entity, path[..dot]);
        if (type == null) { ctx.Error($"Unknown component '{path[..dot]}'."); return; }

        if (ComponentEditor.TrySetField(entity, type, path[(dot + 1)..], ctx.Rest(2), out string message)) ctx.Success(message);
        else ctx.Error(message);
    }

    private void AddComponent(ConsoleContext ctx)
    {
        if (ctx.Args.Length < 2) { ctx.Error("Usage: addcomp <entityId> <Component>"); return; }
        if (!TryGetEntityArg(ctx, 0, out var entity)) return;

        if (!Core.ComponentRegistry.TryGetType(ctx.Args[1], out var type)) { ctx.Error($"Unknown component '{ctx.Args[1]}' (see 'components')."); return; }

        if (ComponentEditor.TryAddComponent(Core.World, entity, type, out string message)) ctx.Success(message);
        else ctx.Error(message);
    }

    private void RemoveComponent(ConsoleContext ctx)
    {
        if (ctx.Args.Length < 2) { ctx.Error("Usage: rmcomp <entityId> <Component>"); return; }
        if (!TryGetEntityArg(ctx, 0, out var entity)) return;

        Type? type = ComponentEditor.ResolveComponentType(Core.ComponentRegistry, entity, ctx.Args[1]);
        if (type == null) { ctx.Error($"Unknown component '{ctx.Args[1]}'."); return; }

        if (ComponentEditor.TryRemoveComponent(Core.World, entity, type, out string message)) ctx.Success(message);
        else ctx.Error(message);
    }

    private void EntityProfiler(ConsoleContext ctx)
    {
        if (ctx.Args.Length == 0)
        {
            UiRequests.ToggleVisualizer(Core.World, EntityProfilerSystem.VisualizerId);
            return;
        }

        if (!TryGetEntityArg(ctx, 0, out var entity)) return;
        UiRequests.OpenVisualizer(Core.World, EntityProfilerSystem.VisualizerId, entity.Id.ToString());
        ctx.Print($"Inspecting #{entity.Id}.");
    }

    private void DumpProfiler(ConsoleContext ctx)
    {
        int count = ctx.Args.Length > 0 && int.TryParse(ctx.Args[0], out int n) ? n : 10;
        var profiler = Core.SystemRegistry.Profiler;
        profiler.ComputeAggregates();

        ctx.Print($"{"System",-36} {"Phase",-12} {"Last",8} {"Avg",8} {"Max",8} {"%",6}");
        foreach (var stats in profiler.Systems.OrderByDescending(s => s.AverageMs).Take(count))
            ctx.Print($"{stats.Name,-36} {stats.Phase,-12} {stats.LastMs,8:F3} {stats.AverageMs,8:F3} {stats.MaxMs,8:F3} {stats.PercentOfFrame,6:F1}");
    }

    // =========================================================================
    // HELPERS
    // =========================================================================

    public bool TryGetEntityArg(ConsoleContext ctx, int index, out Entity entity)
    {
        entity = Entity.Null;
        if (index >= ctx.Args.Length) { ctx.Error("Missing entity id."); return false; }

        if (!int.TryParse(ctx.Args[index].TrimStart('#'), out int id)) { ctx.Error($"'{ctx.Args[index]}' is not an entity id."); return false; }
        if (!ComponentEditor.TryFindEntity(Core.World, id, out entity)) { ctx.Error($"No live entity #{id}."); return false; }
        return true;
    }

    private static bool TryParseDouble(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private static void PrintColumns(ConsoleContext ctx, List<string> items, string header)
    {
        ctx.Print(header + ":");
        var line = new StringBuilder("  ");
        foreach (var item in items)
        {
            if (line.Length + item.Length > 110)
            {
                ctx.Print(line.ToString());
                line.Clear().Append("  ");
            }
            line.Append(item).Append("  ");
        }
        if (line.Length > 2) ctx.Print(line.ToString());
    }
}
