using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Economy;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Systems;

/// <summary>
/// Gives each <see cref="MachineShellComponent"/> the controls and lamps that are screwed into it, and takes them away
/// again. A fitting's place in the list is its number on the machine, and part of its hook's name.
/// </summary>
public sealed class MachineFittingSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -5; // before the controls move and the boards tick

    private static readonly QueryDescription Shells = new QueryDescription().WithAll<MachineShellComponent, MachineComponent>();
    private static readonly QueryDescription Parts = new QueryDescription().WithAny<MachineControlComponent, MachineIndicatorComponent>();

    /// <summary>What a doodad became, and what its hook is called without its number.</summary>
    private readonly record struct Part(Entity Entity, string Pin);

    /// <summary>What was last made of each shell's fittings, and what that spawned.</summary>
    private readonly Dictionary<Entity, (string[] Items, Part[] Made)> _made = new();
    private readonly List<Entity> _scratch = new();

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Shells, (Entity e) => _scratch.Add(e));
        foreach (var shell in _scratch.ToList()) Refresh(shell);
        foreach (var gone in _made.Keys.Where(e => !SkeletonHierarchy.IsAlive(e)).ToList()) _made.Remove(gone); // its controls go with it
    }

    /// <summary>What the doodad in a hole became, or nothing.</summary>
    public Entity Fitted(Entity shell, int hole) =>
        _made.TryGetValue(shell, out var made) && hole >= 0 && hole < made.Made.Length ? made.Made[hole].Entity : Entity.Null;

    /// <summary>Makes a shell's controls match its fittings now.</summary>
    public void Refresh(Entity shell)
    {
        var fittings = shell.Get<MachineShellComponent>().Fittings ?? new();
        var items = fittings.Select(f => f.State == FittingState.Hole ? string.Empty : f.Item).ToArray();
        var (before, made) = _made.TryGetValue(shell, out var last) ? last : ([], []);
        if (!items.SequenceEqual(before))
        {
            var now = new Part[items.Length];
            Array.Fill(now, new Part(Entity.Null, string.Empty));
            for (int i = 0; i < Math.Max(items.Length, made.Length); i++)
            {
                if (i < items.Length && i < before.Length && items[i] == before[i]) { now[i] = made[i]; continue; }
                if (i < made.Length && SkeletonHierarchy.IsAlive(made[i].Entity)) DespawnEntity(made[i].Entity);
                if (i < items.Length && items[i].Length > 0) now[i] = Spawn(items[i], fittings[i].At);
            }
            // One place for each, so that what is counted by place has room for all.
            ref var machine = ref shell.Get<MachineComponent>();
            machine.ControlsSpawned = true;
            machine.Controls = items.ToList();
            machine.Indicators = items.ToList();
            _made[shell] = (items, made = now);
        }

        for (int i = 0; i < made.Length; i++)
            if (SkeletonHierarchy.IsAlive(made[i].Entity)) Connect(made[i].Entity, shell, i, fittings[i].State == FittingState.Fixed ? $"{made[i].Pin}_{i + 1}" : string.Empty);
    }

    /// <summary>The control or lamp of a doodad item, moved to its hole.</summary>
    private Part Spawn(string item, Vector2 at)
    {
        if (Proto.TryGetEntityPrototype(item) == null) return new Part(Entity.Null, string.Empty);
        var held = Proto.SpawnFromPrototype(item);
        string fits = SkeletonHierarchy.IsAlive(held) && held.Has<DoodadItemComponent>() ? held.Get<DoodadItemComponent>().Fits : string.Empty;
        if (SkeletonHierarchy.IsAlive(held)) DespawnEntity(held);
        if (fits.Length == 0 || Proto.TryGetEntityPrototype(fits) == null) { LogWarning($"'{item}' doesn't fit into a machine."); return new Part(Entity.Null, string.Empty); }
        var made = Proto.SpawnFromPrototype(fits);
        var front = new Vector3(at, 0f);
        if (made.Has<MachineControlComponent>())
        {
            ref var control = ref made.Get<MachineControlComponent>();
            (control.Pivot, control.Handle) = (control.Pivot + front, control.Handle + front);
        }
        if (made.Has<MachineIndicatorComponent>()) made.Get<MachineIndicatorComponent>().Pivot += front;
        return new Part(made, made.Has<KeyboardComponent>() ? made.Get<KeyboardComponent>().Pin : made.Has<CoinHolderComponent>() ? made.Get<CoinHolderComponent>().Pin : made.Has<DoodadOutputComponent>() ? made.Get<DoodadOutputComponent>().Pin
            : made.Has<MachineIndicatorComponent>() ? made.Get<MachineIndicatorComponent>().Net : string.Empty);
    }

    /// <param name="hook">Empty while it is loose: it sits there, but the board neither hears nor lights it.</param>
    private static void Connect(Entity made, Entity shell, int index, string hook)
    {
        if (made.Has<MachineControlComponent>())
        {
            ref var control = ref made.Get<MachineControlComponent>();
            (control.Machine, control.Index) = (shell, index);
        }
        if (made.Has<DoodadOutputComponent>()) made.Get<DoodadOutputComponent>().Pin = hook;
        if (made.Has<CoinHolderComponent>()) made.Get<CoinHolderComponent>().Hook = hook.Length > 0 ? $"_{index + 1}" : null;
        if (made.Has<CashBoxComponent>()) made.Get<CashBoxComponent>().Hook = hook.Length > 0 ? $"_{index + 1}" : null;
        if (made.Has<KeyboardComponent>()) made.Get<KeyboardComponent>().Pin = hook;
        if (made.Has<MachineIndicatorComponent>())
        {
            ref var lamp = ref made.Get<MachineIndicatorComponent>();
            (lamp.Machine, lamp.Index, lamp.Net) = (shell, index, hook);
            if (made.Has<CarPlugComponent>()) made.Get<CarPlugComponent>().Hook = hook.Length > 0 ? $"_{index + 1}" : null;
            if (made.Has<PageScreenComponent>()) made.Get<PageScreenComponent>().Hook = hook.Length > 0 ? $"_{index + 1}" : null;
        }
    }
}
