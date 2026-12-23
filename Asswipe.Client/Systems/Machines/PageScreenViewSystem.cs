using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Components;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Data.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Maps;
using Asswipe.Systems.IK;

namespace Asswipe.Client.Systems.Machines;

/// <summary>
/// Draws each <see cref="PageScreenComponent"/>: a dark glass with small lit blocks for its text, kept on the machine it
/// belongs to even while that is in a hand. A row is only redone when it changes.
/// </summary>
public sealed class PageScreenViewSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 46; // after the hands have solved, for a device in one

    private const string Glass = "PageScreenGlass", Pixel = "MachineScreenPixel", Touch = "PageScreenTouchPixel";
    /// <summary>How thick the glass is, and how far text stands off it (m).</summary>
    private const float Thick = 0.004f, Proud = 0.0005f;

    private static readonly QueryDescription Screens = new QueryDescription().WithAll<PageScreenComponent, MachineIndicatorComponent>();

    private readonly record struct Piece(Entity Entity, Vector3 At);

    private sealed class Drawing
    {
        public BoardFrame? At;
        public Piece? Glass;
        public List<ScreenRow>? Shown;
        public readonly List<(ScreenRow Row, List<Piece> Pixels)> Rows = new();
        public IEnumerable<Piece> Pieces => Rows.SelectMany(r => r.Pixels).Concat(Glass is { } glass ? [glass] : []);
    }

    private readonly Dictionary<Entity, Drawing> _drawings = new();
    private readonly List<Entity> _found = new();

    public override void Update(float deltaTime)
    {
        _found.Clear();
        Core.World.Query(in Screens, (Entity e, ref MachineIndicatorComponent on) =>
        {
            if (on.Machine != Entity.Null && on.Machine.IsAlive() && on.Machine.Has<TransformComponent>() &&
                !on.Machine.Has<StoredMeshComponent>() && !on.Machine.Has<CarriedUnseenComponent>()) _found.Add(e);
        });
        foreach (var gone in _drawings.Keys.Where(e => !_found.Contains(e)).ToArray())
        {
            Erase(_drawings[gone].Pieces);
            _drawings.Remove(gone);
        }
        foreach (var e in _found) Show(e);
    }

    /// <summary>The middle of a screen's face.</summary>
    private static BoardFrame FrameOf(in MachineIndicatorComponent on)
    {
        var turn = FABRIKSolverSystem.ComputeWorldRotation(on.Machine);
        var at = SkeletonHierarchy.ComputeWorldMatrix(on.Machine).GetTranslation() + Vector3.Transform(on.Pivot, turn).ToDouble();
        return BoardFrame.From(at, Quaternion.Normalize(turn * MapMath.Euler(on.MountDegrees)));
    }

    private void Show(Entity e)
    {
        var screen = e.Get<PageScreenComponent>();
        if (!_drawings.TryGetValue(e, out var drawing)) _drawings[e] = drawing = new Drawing();
        bool changed = drawing.Glass == null;
        drawing.Glass ??= Box(Glass, default, new Vector3(screen.Size, Thick));
        if (!ReferenceEquals(drawing.Shown, screen.Shown))
        {
            changed = true;
            drawing.Shown = screen.Shown;
            for (int i = 0; i < Math.Max(drawing.Rows.Count, screen.Shown.Count); i++)
            {
                var row = i < screen.Shown.Count ? screen.Shown[i] : default;
                if (i >= drawing.Rows.Count) drawing.Rows.Add((default, new()));
                if (drawing.Rows[i].Row == row) continue;
                Erase(drawing.Rows[i].Pixels);
                drawing.Rows[i] = (row, Write(row, i, in screen));
            }
        }
        var frame = FrameOf(e.Get<MachineIndicatorComponent>());
        if (!changed && drawing.At == frame) return;
        drawing.At = frame;
        var rotation = frame.Rotation;
        foreach (var piece in drawing.Pieces)
        {
            if (!piece.Entity.IsAlive()) continue;
            ref var t = ref piece.Entity.Get<TransformComponent>();
            (t.Position, t.Rotation) = (frame.World(new Vector2(piece.At.X, piece.At.Y), piece.At.Z), rotation);
            t.WorldMatrix = t.LocalMatrix;
        }
    }

    /// <summary>One row of text: a block for each run of lit pixels beside each other.</summary>
    private List<Piece> Write(ScreenRow row, int index, in PageScreenComponent screen)
    {
        var pixels = new List<Piece>();
        if (string.IsNullOrEmpty(row.Text)) return pixels;
        float high = screen.Size.Y / screen.Rows;
        float size = MathF.Min(screen.Size.X / (screen.Columns * PixelFont.Advance + 1), high / (PixelFont.Height + 1.5f));
        var corner = new Vector2(-screen.Size.X / 2f + size, screen.Size.Y / 2f - high * index - (high - size * PixelFont.Height) / 2f);
        foreach (var line in PixelFont.Lit(row.Text).GroupBy(p => p.Y))
        {
            var lit = line.Select(p => p.X).Order().ToList();
            for (int from = 0, to; from < lit.Count; from = to)
            {
                for (to = from + 1; to < lit.Count && lit[to] == lit[to - 1] + 1; to++) { }
                int length = to - from;
                var at = corner + new Vector2(lit[from] + length / 2f, -(line.Key + 0.5f)) * size;
                pixels.Add(Box(row.Button == 0 ? Pixel : Touch, new Vector3(at, Thick / 2f + Proud), new Vector3(size * length * 0.96f, size * 0.9f, Proud * 2f)));
            }
        }
        return pixels;
    }

    private Piece Box(string prototype, Vector3 at, Vector3 size)
    {
        var e = Proto.SpawnFromPrototype(prototype);
        if (e != Entity.Null) e.Get<TransformComponent>().Scale = size;
        return new Piece(e, at);
    }

    private void Erase(IEnumerable<Piece> pieces)
    {
        foreach (var piece in pieces.ToList())
            if (piece.Entity != Entity.Null && piece.Entity.IsAlive()) DespawnEntity(piece.Entity);
    }
}
