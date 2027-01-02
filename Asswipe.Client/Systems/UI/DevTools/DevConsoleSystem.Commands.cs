using System.Globalization;
using System.Text;
using Arch.Core.Extensions;
using Asswipe.Client.Services;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes.UI;
using Asswipe.Shared.Systems.Maps;

namespace Asswipe.Client.Systems.UI.DevTools;

/// <summary>Built-in console commands. Register more from any system with <c>DevConsoleSystem.Commands.Register</c>.</summary>
public sealed partial class DevConsoleSystem
{
    [Dependency] private ClientNetworkManager _network = default!;
    [Dependency] private MapSystem _maps = default!;
    [Dependency] private Asswipe.Client.Systems.Vulkan.SceneGeometrySystem _sceneGeometry = default!;
    [Dependency] private Asswipe.Shared.Systems.Ground.GroundSystem _ground = default!;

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
        Commands.Register("spawn300", "spawn300 [squads=30] [perSquad=10] [proto=BlueHeavyTrooper] [versus|same]",
            "Spawn living squad squares (default: 30 squads x 10 = 300 soldiers) in front of the camera for performance benchmarking.", SpawnSquads);
        Commands.Register("ragdollall", "ragdollall [limp|active]",
            "Put all non-player characters with a RagdollComponent into Limp or Active ragdoll mode for stress testing.", RagdollAll);
        Commands.Register("woundall", "woundall [damage=45]",
            "Deal a gunshot-style torso hit to all non-player characters so they bleed, roll pain, clutch, and collapse in pain.", WoundAll);
        Commands.Register("spawnwar", "spawnwar [total=300]",
            "Spawn a 3-way faction firearm war (Blue Heavy, Red Belt-MG, Purple Laser/Plasma) with holstered rifles facing across a battlefield.", SpawnFactionWar);
        Commands.Register("cull", "cull [on|off]", "Toggle G-buffer camera frustum culling (leaves ray-traced shadows & reflections intact).", ctx =>
        {
            if (ctx.Args.Length > 0)
            {
                string a = ctx.Args[0].ToLowerInvariant();
                _sceneGeometry.FrustumCullingEnabled = a is "on" or "1" or "true";
            }
            else _sceneGeometry.FrustumCullingEnabled = !_sceneGeometry.FrustumCullingEnabled;
            ctx.Success($"G-buffer frustum culling: {(_sceneGeometry.FrustumCullingEnabled ? "ON" : "OFF")} (culled last frame: {_sceneGeometry.CulledMeshesLastFrame})");
        });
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
        Commands.Register("screen", "screen <id|none>", "Show a menu screen (MainMenu, ServerBrowser, OptionsMenu, AudioMenu, GraphicsMenu, EditorSelector, AnimationEditor, ColliderEditor, CreatureEditor, CreatureParts, PlantEditor, ConstraintsEditor, ArmsWorkshop, ArmorWorkshop, ClothingWorkshop) or close all.", ctx =>
        {
            string target = ctx.Args.Length == 0 ? "MainMenu" : ctx.Args[0];
            if (target.Equals("none", StringComparison.OrdinalIgnoreCase)) target = string.Empty;
            else if (Proto.TryIndex<WidgetPrototype>(target) == null) { ctx.Error($"No widget prototype '{target}'."); return; }
            UiRequests.ShowScreen(Core.World, target);
        }, "menu");
        Commands.Register("quit", "quit", "Close the game.", _ => UiRequests.Quit(Core.World), "exit");
        Commands.Register("handstand", "handstand", "Toggle the effector-driven somersault-to-handstand & balance test on the local player (H key).", ctx =>
        {
            bool found = false;
            var q = new QueryDescription().WithAll<Asswipe.Shared.Components.Movement.CombatMovementComponent>();
            Core.World.Query(in q, (ref Asswipe.Shared.Components.Movement.CombatMovementComponent m) =>
            {
                if (!m.PlayerControlled) return;
                m.Intent.HandstandToggle = true;
                found = true;
            });
            if (found) ctx.Success("Toggled somersault-to-handstand.");
            else ctx.Error("No player-controlled character found.");
        });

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

    private void SpawnSquads(ConsoleContext ctx)
    {
        int squads = ctx.Args.Length > 0 && int.TryParse(ctx.Args[0], out int s) ? Math.Clamp(s, 1, 60) : 30;
        int perSquad = ctx.Args.Length > 1 && int.TryParse(ctx.Args[1], out int m) ? Math.Clamp(m, 1, 20) : 10;
        string protoId = ctx.Args.Length > 2 ? ctx.Args[2] : "BlueHeavyTrooper";
        bool versus = ctx.Args.Length <= 3 || !ctx.Args[3].Equals("same", StringComparison.OrdinalIgnoreCase);
        if (!Proto.HasEntityPrototype(protoId))
        {
            ctx.Error($"Unknown prototype '{protoId}'. Try BlueHeavyTrooper, ArmoredFoe, RedGunnerTrooper, PurpleLaserTrooper, or PlayerEntity.");
            return;
        }

        // Compute local tangent basis at camera so squad squares lie flush on curved planets as well as flat maps!
        var eye = Asswipe.Client.Context.RenderFrameContext.Eye;
        var up = System.Numerics.Vector3.UnitY;
        var planet = _ground.Nearest(eye, out _);
        if (planet != Entity.Null)
        {
            var rel = eye - planet.Get<TransformComponent>().Position;
            if (rel.LengthSquared > 1.0)
                up = System.Numerics.Vector3.Normalize(new System.Numerics.Vector3((float)rel.X, (float)rel.Y, (float)rel.Z));
        }
        var fwd = Asswipe.Client.Context.RenderFrameContext.CameraForward;
        fwd -= up * System.Numerics.Vector3.Dot(fwd, up);
        fwd = fwd.LengthSquared() > 1e-4f ? System.Numerics.Vector3.Normalize(fwd) : System.Numerics.Vector3.UnitZ;
        var right = System.Numerics.Vector3.Normalize(System.Numerics.Vector3.Cross(fwd, up));

        int squadCols = Math.Max(1, (int)MathF.Ceiling(MathF.Sqrt(squads)));
        int memCols = Math.Max(1, (int)MathF.Ceiling(MathF.Sqrt(perSquad)));
        const float memberSpacing = 1.65f;
        const float squadGap = 9.5f;
        int spawned = 0;

        for (int sq = 0; sq < squads; sq++)
        {
            int sc = sq % squadCols;
            int sr = sq / squadCols;
            float sqOffX = (sc - (squadCols - 1) * 0.5f) * squadGap;
            float sqOffZ = 14f + sr * squadGap;
            // Checkerboard teams (1 vs 2) so adjacent squads immediately spot each other and engage in combat!
            int squadTeam = versus ? (((sc + sr) & 1) == 0 ? 1 : 2) : 1;

            for (int k = 0; k < perSquad; k++)
            {
                int mc = k % memCols;
                int mr = k / memCols;
                float mx = sqOffX + (mc - (memCols - 1) * 0.5f) * memberSpacing;
                float mz = sqOffZ + mr * memberSpacing;

                var offset = right * mx + fwd * mz;
                var pos = eye + new Silk.NET.Maths.Vector3D<double>(offset.X, offset.Y, offset.Z);

                // Snap cleanly onto planet surface / floor directly beneath each soldier
                var probeStart = pos + new Silk.NET.Maths.Vector3D<double>(up.X * 15.0, up.Y * 15.0, up.Z * 15.0);
                if (Core.WorldQuery != null && Core.WorldQuery.RaycastWorld(probeStart, -up, 40f, out var hit))
                {
                    float dist = hit.Distance - 0.1f;
                    pos = probeStart - new Silk.NET.Maths.Vector3D<double>(up.X * dist, up.Y * dist, up.Z * dist);
                }

                var ov = new Dictionary<Type, Dictionary<string, object>>
                {
                    [typeof(TransformComponent)] = new() { ["position"] = new List<object> { pos.X, pos.Y, pos.Z } }
                };
                var spawnedEntity = Core.SpawnFromPrototype(protoId, ov);
                if (spawnedEntity != Entity.Null && spawnedEntity.IsAlive())
                {
                    if (spawnedEntity.Has<Asswipe.Shared.Components.AI.AiComponent>())
                    {
                        ref var ai = ref spawnedEntity.Get<Asswipe.Shared.Components.AI.AiComponent>();
                        ai.Team = squadTeam;
                    }
                    if (spawnedEntity.Has<TransformComponent>() && !spawnedEntity.Has<TransformDirtyComponent>())
                        spawnedEntity.Add(new TransformDirtyComponent());
                    _maps.Adopt(spawnedEntity);
                    spawned++;
                }
            }
        }

        ctx.Success($"Spawned {spawned} '{protoId}' ({squads} squads x {perSquad}, {(versus ? "2 opposing teams" : "single team")}). Run 'profdump 15' or press F3 to inspect frame time!");
    }

    private void RagdollAll(ConsoleContext ctx)
    {
        bool active = ctx.Args.Length > 0 && ctx.Args[0].Equals("active", StringComparison.OrdinalIgnoreCase);
        int count = 0;
        var q = new QueryDescription().WithAll<Asswipe.Shared.Components.Physics.RagdollComponent, TransformComponent>();
        Core.World.Query(in q, (Entity entity, ref Asswipe.Shared.Components.Physics.RagdollComponent rag, ref TransformComponent t) =>
        {
            if (entity.Has<Asswipe.Shared.Components.Movement.CombatMovementComponent>()
                && entity.Get<Asswipe.Shared.Components.Movement.CombatMovementComponent>().PlayerControlled)
                return;

            rag.Mode = active ? Asswipe.Shared.Components.Physics.RagdollMode.Active : Asswipe.Shared.Components.Physics.RagdollMode.Limp;
            rag.Asleep = false;
            rag.ModeTime = 0f;
            if (!active)
            {
                rag.Consciousness = 0f;
                rag.Balance = 0f;
                rag.PoseMatch = 0f;
            }
            // Lift slightly so every ragdoll visibly falls and tumbles on activation.
            t.Position = new Silk.NET.Maths.Vector3D<double>(t.Position.X, t.Position.Y + 0.35, t.Position.Z);
            count++;
        });
        ctx.Success($"Ragdolled {count} NPCs in {(active ? "Active" : "Limp")} mode.");
    }

    private void WoundAll(ConsoleContext ctx)
    {
        float dmg = ctx.Args.Length > 0 && float.TryParse(ctx.Args[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed) ? parsed : 45f;
        var targets = new List<(Entity Ent, Silk.NET.Maths.Vector3D<double> Pos)>();
        var q = new QueryDescription().WithAll<Asswipe.Shared.Components.Body.NerveComponent, TransformComponent>();
        Core.World.Query(in q, (Entity entity, ref TransformComponent t) =>
        {
            if (entity.Has<Asswipe.Shared.Components.Movement.CombatMovementComponent>()
                && entity.Get<Asswipe.Shared.Components.Movement.CombatMovementComponent>().PlayerControlled)
                return;
            targets.Add((entity, t.Position));
        });
        int count = 0;
        foreach (var (ent, pos) in targets)
        {
            if (!SkeletonHierarchy.IsAlive(ent)) continue;
            var hitPoint = new Silk.NET.Maths.Vector3D<double>(pos.X, pos.Y + 1.15, pos.Z);
            var hit = new Asswipe.Shared.Events.Combat.CharacterHitEvent(
                Target: ent,
                Bone: "spine.002",
                Point: hitPoint,
                Direction: new System.Numerics.Vector3(0f, 0f, -1f),
                Impulse: 6f,
                Damage: dmg,
                Flags: Asswipe.Shared.Combat.HitFlags.None,
                Wound: Asswipe.Shared.Combat.WoundKind.Piercing,
                Bleeds: 1.5f);
            RaiseLocalEvent(ref hit);
            if (ent.Has<Asswipe.Shared.Components.Body.NerveComponent>())
            {
                ref var nerve = ref ent.Get<Asswipe.Shared.Components.Body.NerveComponent>();
                nerve.PainLeft = MathF.Max(nerve.PainLeft, 25f);
                nerve.PainFadeSeconds = 0.5f;
                nerve.PainWeakness = 1f;
            }
            count++;
        }
        ctx.Success($"Wounded {count} NPCs with {dmg:F0} piercing torso damage + pain collapse.");
    }

    private void SpawnFactionWar(ConsoleContext ctx)
    {
        int total = ctx.Args.Length > 0 && int.TryParse(ctx.Args[0], out int t) ? Math.Clamp(t, 6, 600) : 300;
        int perFaction = Math.Max(2, total / 3);
        var eye = Asswipe.Client.Context.RenderFrameContext.Eye;
        var up = System.Numerics.Vector3.UnitY;
        var planet = _ground.Nearest(eye, out _);
        if (planet != Entity.Null)
        {
            var rel = eye - planet.Get<TransformComponent>().Position;
            if (rel.LengthSquared > 1.0)
                up = System.Numerics.Vector3.Normalize(new System.Numerics.Vector3((float)rel.X, (float)rel.Y, (float)rel.Z));
        }
        var fwd = Asswipe.Client.Context.RenderFrameContext.CameraForward;
        fwd -= up * System.Numerics.Vector3.Dot(fwd, up);
        fwd = fwd.LengthSquared() > 1e-4f ? System.Numerics.Vector3.Normalize(fwd) : System.Numerics.Vector3.UnitZ;
        var right = System.Numerics.Vector3.Normalize(System.Numerics.Vector3.Cross(fwd, up));

        var center = eye + new Silk.NET.Maths.Vector3D<double>(fwd.X * 26.0, fwd.Y * 26.0, fwd.Z * 26.0);
        // Three opposing faction armies around a 14 m radius battlefield (~24-30 m across so rifles engage immediately!)
        (string ProtoA, string ProtoB, int Team, float AngleDeg)[] armies =
        [
            ("BlueHeavyTrooper", "BlueHeavyTrooper", 1, -120f),
            ("RedGunnerTrooper", "RedGunnerTrooper", 2, 0f),
            ("PurpleLaserTrooper", "PurplePlasmaTrooper", 3, 120f),
        ];

        int spawned = 0;
        const float spacing = 1.65f;
        int cols = Math.Max(4, (int)MathF.Ceiling(MathF.Sqrt(perFaction * 1.6f)));
        foreach (var (protoA, protoB, team, angleDeg) in armies)
        {
            float rad = angleDeg * MathF.PI / 180f;
            var radial = right * MathF.Cos(rad) + fwd * MathF.Sin(rad);
            var tangent = System.Numerics.Vector3.Normalize(System.Numerics.Vector3.Cross(up, radial));
            var faceIn = -radial;
            float yaw = Asswipe.Shared.Systems.Movement.CombatMovementSystem.YawOf(up, faceIn);

            for (int k = 0; k < perFaction; k++)
            {
                int col = k % cols;
                int row = k / cols;
                float lat = (col - (cols - 1) * 0.5f) * spacing;
                float depth = 13.5f + row * spacing;
                var off = radial * depth + tangent * lat;
                var pos = center + new Silk.NET.Maths.Vector3D<double>(off.X, off.Y, off.Z);

                var probeStart = pos + new Silk.NET.Maths.Vector3D<double>(up.X * 15.0, up.Y * 15.0, up.Z * 15.0);
                if (Core.WorldQuery != null && Core.WorldQuery.RaycastWorld(probeStart, -up, 40f, out var hit))
                {
                    float d = hit.Distance - 0.1f;
                    pos = probeStart - new Silk.NET.Maths.Vector3D<double>(up.X * d, up.Y * d, up.Z * d);
                }

                string protoId = (k % 3 == 2) ? protoB : protoA;
                var ov = new Dictionary<Type, Dictionary<string, object>>
                {
                    [typeof(TransformComponent)] = new() { ["position"] = new List<object> { pos.X, pos.Y, pos.Z } }
                };
                var ent = Core.SpawnFromPrototype(protoId, ov);
                if (ent != Entity.Null && ent.IsAlive())
                {
                    if (ent.Has<Asswipe.Shared.Components.AI.AiComponent>())
                    {
                        ref var ai = ref ent.Get<Asswipe.Shared.Components.AI.AiComponent>();
                        ai.Team = team;
                        ai.DrawWeapons = true;
                        ai.Look = faceIn;
                    }
                    if (ent.Has<Asswipe.Shared.Components.Movement.CombatMovementComponent>())
                        ent.Get<Asswipe.Shared.Components.Movement.CombatMovementComponent>().Yaw = yaw;
                    if (ent.Has<TransformComponent>() && !ent.Has<TransformDirtyComponent>())
                        ent.Add(new TransformDirtyComponent());
                    _maps.Adopt(ent);
                    spawned++;
                }
            }
        }
        ctx.Success($"Spawned 3-faction firearm war: {spawned} soldiers (Blue vs Red vs Purple, holstered rifles).");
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
