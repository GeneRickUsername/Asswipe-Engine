using Silk.NET.Maths;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Data.Building;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Systems.Economy;

namespace Asswipe.Shared.Systems.Building;

/// <summary>The steps on a machine: the mount for its board, in any panel socket, and on a shell also holes in its front and what goes in them.</summary>
public sealed class MachineShellSystem : EntitySystem
{
    [Dependency] private BuildStockSystem _stock = default!;
    [Dependency] private MachineFittingSystem _fittings = default!;
    [Dependency] private CashBoxLockSystem _boxes = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    /// <summary>All four of the cover's screws are out.</summary>
    private const int NoScrews = 0b1111;

    private static Vector3 ToLocal(in TransformComponent t, in Vector3D<double> world) =>
        Vector3.Transform((world - t.Position).ToFloat(), Quaternion.Inverse(t.Rotation));

    /// <summary>Whether a step can be done at a point (world) of a shell with this in hand.</summary>
    public static bool Fits(Entity shell, Vector3D<double> point, BuildMove move, Entity held)
    {
        if (move.Step.Shell == ShellWork.Mount) return FitsPanel(shell, point, move.Undo);
        if (!shell.Has<MachineShellComponent>()) return move.Step.Shell == ShellWork.None;
        var box = shell.Get<MachineShellComponent>();
        // The shell itself only comes apart once nothing is in it any more.
        if (move.Step.Shell == ShellWork.None)
            return !shell.Has<BoardBayComponent>() && (box.Fittings?.All(f => f.State == FittingState.Hole) ?? true);
        if (MachineShells.OnFront(box, ToLocal(shell.Get<TransformComponent>(), point)) is not { } at) return false;
        int hole = MachineShells.HoleAt(box, at);
        FittingState? state = hole < 0 ? null : box.Fittings![hole].State;
        return (move.Step.Shell, move.Undo) switch
        {
            (ShellWork.Cut, false) => MachineShells.Room(box, at),
            (ShellWork.Fit, false) => state == FittingState.Hole && SkeletonHierarchy.IsAlive(held) && held.Has<DoodadItemComponent>(),
            (ShellWork.Fit, true) or (ShellWork.Fasten, false) => state == FittingState.Loose,
            (ShellWork.Fasten, true) => state == FittingState.Fixed,
            _ => false,
        };
    }

    /// <summary>Whether a wiring panel can go in the socket at a point (world) of any machine, or come out of it.</summary>
    private static bool FitsPanel(Entity machine, Vector3D<double> point, bool undo)
    {
        int at = PanelSockets.At(machine, point);
        if (at < 0) return false;
        var socket = PanelSockets.Of(machine)[at];
        return undo
            ? machine.Has<BoardBayComponent>() && machine.Get<BoardBayComponent>() is { CoverOff: true, BoardOut: true } bay && bay.Center == socket.Center && bay.Normal == socket.Normal
            : !machine.Has<BoardBayComponent>() && PanelSockets.Free(World.Worlds[machine.WorldId], machine, in socket);
    }

    /// <summary>Which work belongs together: the socket or hole it is about, or roughly the place on the front.</summary>
    public static int KeyOf(Entity shell, Vector3D<double> point, ShellWork work)
    {
        if (work == ShellWork.Mount) return PanelSockets.At(shell, point);
        var box = shell.Get<MachineShellComponent>();
        if (MachineShells.OnFront(box, ToLocal(shell.Get<TransformComponent>(), point)) is not { } at) return -1;
        int hole = MachineShells.HoleAt(box, at);
        return hole >= 0 ? hole : 1000 + (int)MathF.Floor(at.X / box.Apart) * 100 + (int)MathF.Floor(at.Y / box.Apart);
    }

    public void Finish(Entity actor, Entity shell, Vector3D<double> point, BuildMove move, Entity held, Vector3D<double> lands)
    {
        if (move.Step.Shell == ShellWork.Mount)
        {
            if (move.Undo)
            {
                RemoveComponent<BoardComponent>(shell);
                RemoveComponent<BoardBayComponent>(shell);
                return;
            }
            int socket = PanelSockets.At(shell, point);
            if (socket < 0) return;
            // A machine that came without a panel can have a board all the same. That one is in the mount then, and stays connected.
            bool has = shell.Has<BoardComponent>();
            var bay = new BoardBayComponent { CoverOff = true, ScrewsOut = NoScrews, BoardOut = !has, Mount = has ? 0f : 1f, MountOpen = !has };
            PanelSockets.Place(ref bay, PanelSockets.Of(shell)[socket]);
            AddComponent(shell, bay);
            if (!has) AddComponent(shell, new BoardComponent { Parts = new() });
            return;
        }
        var box = shell.Get<MachineShellComponent>();
        if (MachineShells.OnFront(box, ToLocal(shell.Get<TransformComponent>(), point)) is not { } at) return;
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
