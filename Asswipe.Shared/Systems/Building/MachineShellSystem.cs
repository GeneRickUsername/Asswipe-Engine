using Silk.NET.Maths;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Data.Building;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Systems.Blocks;
using Asswipe.Shared.Systems.Economy;

namespace Asswipe.Shared.Systems.Building;

/// <summary>The steps on a machine shell: holes in its front, what goes in them, and the mount for its board.</summary>
public sealed class MachineShellSystem : EntitySystem
{
    [Dependency] private BuildStockSystem _stock = default!;
    [Dependency] private MachineFittingSystem _fittings = default!;
    [Dependency] private CashBoxLockSystem _boxes = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    /// <summary>All four of the cover's screws are out.</summary>
    private const int NoScrews = 0b1111;

    /// <summary>Whether a step can be done at a point (world) of a shell with this in hand.</summary>
    public static bool Fits(Entity shell, Vector3D<double> point, BuildMove move, Entity held)
    {
        if (!shell.Has<MachineShellComponent>()) return move.Step.Shell == ShellWork.None;
        var box = shell.Get<MachineShellComponent>();
        // The shell itself only comes apart once nothing is in it any more.
        if (move.Step.Shell == ShellWork.None)
            return !shell.Has<BoardBayComponent>() && (box.Fittings?.All(f => f.State == FittingState.Hole) ?? true);
        if (MachineShells.OnFront(box, BlockGridSystem.ToGrid(shell.Get<TransformComponent>(), point)) is not { } at) return false;
        int hole = MachineShells.HoleAt(box, at);
        FittingState? state = hole < 0 ? null : box.Fittings![hole].State;
        return (move.Step.Shell, move.Undo) switch
        {
            (ShellWork.Cut, false) => MachineShells.Room(box, at),
            (ShellWork.Fit, false) => state == FittingState.Hole && SkeletonHierarchy.IsAlive(held) && held.Has<DoodadItemComponent>(),
            (ShellWork.Fit, true) or (ShellWork.Fasten, false) => state == FittingState.Loose,
            (ShellWork.Fasten, true) => state == FittingState.Fixed,
            (ShellWork.Mount, false) => at.Y < box.PanelMin.Y && !shell.Has<BoardBayComponent>(),
            (ShellWork.Mount, true) => at.Y < box.PanelMin.Y && shell.Has<BoardBayComponent>() && shell.Get<BoardBayComponent>() is { CoverOff: true, BoardOut: true },
            _ => false,
        };
    }

    /// <summary>Which work belongs together: the hole it is about, or roughly the place on the front.</summary>
    public static int KeyOf(Entity shell, Vector3D<double> point)
    {
        var box = shell.Get<MachineShellComponent>();
        if (MachineShells.OnFront(box, BlockGridSystem.ToGrid(shell.Get<TransformComponent>(), point)) is not { } at) return -1;
        int hole = MachineShells.HoleAt(box, at);
        return hole >= 0 ? hole : 1000 + (int)MathF.Floor(at.X / box.Apart) * 100 + (int)MathF.Floor(at.Y / box.Apart);
    }

    public void Finish(Entity actor, Entity shell, Vector3D<double> point, BuildMove move, Entity held, Vector3D<double> lands)
    {
        var box = shell.Get<MachineShellComponent>();
        if (move.Step.Shell == ShellWork.Mount)
        {
            if (move.Undo)
            {
                RemoveComponent<BoardComponent>(shell);
                RemoveComponent<BoardBayComponent>(shell);
                return;
            }
            AddComponent(shell, new BoardBayComponent { Center = box.Bay, Normal = Vector3.UnitZ, CoverOff = true, ScrewsOut = NoScrews, BoardOut = true, Mount = 1f, MountOpen = true });
            AddComponent(shell, new BoardComponent { Parts = new() });
            return;
        }
        if (MachineShells.OnFront(box, BlockGridSystem.ToGrid(shell.Get<TransformComponent>(), point)) is not { } at) return;
        var fittings = new List<MachineFitting>(box.Fittings ?? new());
        int hole = MachineShells.HoleAt(box, at);
        if (move.Step.Shell == ShellWork.Cut) fittings.Add(new MachineFitting { At = at, State = FittingState.Hole, Item = string.Empty });
        else if (hole < 0) return;
        else
        {
            var fitting = fittings[hole];
            switch (move.Step.Shell, move.Undo)
            {
                case (ShellWork.Fit, false):
                    (fitting.State, fitting.Item) = (FittingState.Loose, held.Get<DoodadItemComponent>().Id);
                    fittings[hole] = fitting;
                    box.Fittings = fittings;
                    shell.Set(box);
                    _fittings.Refresh(shell);
                    _boxes.Carry(held, _fittings.Fitted(shell, hole));
                    _stock.Take(actor, held, 1);
                    break;
                case (ShellWork.Fit, true):
                    _boxes.Carry(_fittings.Fitted(shell, hole), _stock.Make(fitting.Item, lands));
                    (fitting.State, fitting.Item) = (FittingState.Hole, string.Empty);
                    break;
                default:
                    fitting.State = move.Undo ? FittingState.Loose : FittingState.Fixed;
                    break;
            }
            fittings[hole] = fitting;
        }
        box.Fittings = fittings;
        shell.Set(box);
        DirtyReliable<MachineShellComponent>(shell);
    }
}
