using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Components;
using Asswipe.Client.Components.UI;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Overlay;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Data.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Maps;
using Asswipe.Systems.IK;

namespace Asswipe.Client.Systems.Machines;

/// <summary>
/// Draws each <see cref="PageScreenComponent"/> with widgets on its glass, kept on the machine it belongs to even while that
/// is in a hand. The picture of the <see cref="Lifted"/> screen comes out of the glass, big enough to read and click.
/// </summary>
public sealed class PageScreenViewSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 46; // after the hands have solved, for a device in one

    private const string Back = "PageScreenBack", Panel = "PageScreenPanel", Row = "PageScreenRow", Rays = "ScreenRays", Press = "glass:press";
    /// <summary>How thick the plate behind the picture is (m).</summary>
    private const float Thick = 0.004f;

    private static readonly QueryDescription Screens = new QueryDescription().WithAll<PageScreenComponent, MachineIndicatorComponent>();

    private sealed class Drawing
    {
        public Entity Back, Pane, Root;
        public readonly List<Entity> Rows = new();
        /// <summary>How far its picture is out of the glass, 0 to 1.</summary>
        public float Lift;
    }

    private readonly Dictionary<Entity, Drawing> _drawings = new();
    private readonly List<Entity> _found = new();
    private readonly OverlayPen _pen = new();
    private Entity _rays = Entity.Null;

    /// <summary>The screen whose picture is out of its glass, or none.</summary>
    public Entity Lifted { get; set; } = Entity.Null;

    /// <summary>The screen the mouse can click, on its glass or out of it, or none.</summary>
    public Entity Worked { get; set; } = Entity.Null;

    /// <summary>The widget a screen is drawn with, or none.</summary>
    public Entity PanelOf(Entity screen) => _drawings.TryGetValue(screen, out var drawing) ? drawing.Root : Entity.Null;

    [Event]
    public void OnClick(ref WidgetClickedEvent ev)
    {
        if (ev.Action != Press) return;
        foreach (var (screen, drawing) in _drawings)
            if (drawing.Rows.IndexOf(ev.Widget) is >= 0 and var row && screen.IsAlive()) screen.Get<PageScreenComponent>().Press(row);
    }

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
            Erase(_drawings[gone]);
            _drawings.Remove(gone);
        }
        OverlayPen.Clear(_rays);
        foreach (var e in _found) Show(e, deltaTime);
    }

    /// <summary>The middle of a screen's face.</summary>
    private static BoardFrame FrameOf(in MachineIndicatorComponent on)
    {
        var turn = FABRIKSolverSystem.ComputeWorldRotation(on.Machine);
        var at = SkeletonHierarchy.ComputeWorldMatrix(on.Machine).GetTranslation() + Vector3.Transform(on.Pivot, turn).ToDouble();
        return BoardFrame.From(at, Quaternion.Normalize(turn * MapMath.Euler(on.MountDegrees)));
    }

    private void Show(Entity e, float deltaTime)
    {
        var screen = e.Get<PageScreenComponent>();
        if (!_drawings.TryGetValue(e, out var drawing) || !drawing.Root.IsAlive())
        {
            if (drawing != null) Erase(drawing);
            var root = ScreenPanels.Spawn(this, Proto, Panel);
            if (!root.IsAlive()) return;
            _drawings[e] = drawing = new Drawing { Root = root, Back = Proto.SpawnFromPrototype(Back), Pane = ScreenPanels.SpawnPane(Proto, root) };
            while (drawing.Rows.Count < screen.Rows) drawing.Rows.Add(Proto.SpawnWidget(Row, parent: root));
        }
        ScreenPanels.Resize(drawing.Root, screen.Size, screen.Columns, screen.Rows);
        Fill(drawing, in screen);

        var frame = FrameOf(e.Get<MachineIndicatorComponent>());
        if (drawing.Back.IsAlive()) ScreenPanels.Box(drawing.Back, frame, new Vector3(screen.Size, Thick));
        var face = frame with { Center = frame.World(Vector2.Zero, Thick / 2f) };
        ScreenPanels.Move(drawing.Root, face);
        ScreenPanels.Cover(drawing.Pane, drawing.Root, face, screen.Size);
        Lift(drawing, face, e == Lifted, e == Worked, deltaTime);
    }

    private static void Fill(Drawing drawing, in PageScreenComponent screen)
    {
        var look = drawing.Root.Get<ScreenPanelComponent>();
        // Rows share the glass evenly, which is also how a machine's cursor finds the one it is on.
        float high = drawing.Root.Get<WorldPanelComponent>().Pixels.Y / screen.Rows;
        for (int i = 0; i < drawing.Rows.Count; i++)
        {
            var row = i < screen.Shown.Count ? screen.Shown[i] : new ScreenRow("", 0);
            var widget = drawing.Rows[i];
            bool button = row.Button != 0, pointed = button && (screen.Pointed == i || widget.Get<WidgetInteractableComponent>().IsHovered);
            widget.Get<WidgetRectComponent>().Size = new Vector2(0f, high);
            widget.Get<WidgetPanelComponent>().Color = pointed ? look.PointedBack : button ? look.ButtonBack : default;
            ref var text = ref widget.Get<WidgetTextComponent>();
            text.Text = row.Text;
            text.Color = pointed ? look.PointedColor : button ? look.ButtonColor : look.TextColor;
        }
    }

    /// <summary>Moves the picture between the glass and a place over it that faces the camera.</summary>
    private void Lift(Drawing drawing, BoardFrame face, bool lifted, bool worked, float deltaTime)
    {
        var how = drawing.Root.Get<ScreenLiftComponent>();
        drawing.Lift = Math.Clamp(drawing.Lift + (lifted ? 1f : -1f) * deltaTime / MathF.Max(how.Seconds, 1e-3f), 0f, 1f);
        ref var panel = ref drawing.Root.Get<WorldPanelComponent>();
        panel.Clickable = worked;
        panel.InFront = drawing.Lift > 0f;
        // One that is out is over the glass of the others.
        drawing.Root.Get<WidgetRootComponent>().Layer = panel.InFront ? 1 : 0;
        if (!panel.InFront) return;

        var (at, size) = ScreenLift.Place(panel.At, panel.Size, in how, RenderFrameContext.Eye, RenderFrameContext.CameraForward, RenderFrameContext.CameraRight,
            RenderFrameContext.CameraUp, RenderFrameContext.CameraFovY, RenderFrameContext.CameraAspect);
        float share = drawing.Lift * drawing.Lift * (3f - 2f * drawing.Lift);
        var glass = panel.Size;
        panel.Size = Vector2.Lerp(glass, size, share);
        panel.At = BoardFrame.From(panel.At.Center + (at.Center - panel.At.Center) * (double)share, Quaternion.Slerp(panel.At.Rotation, at.Rotation, share));

        if (!_rays.IsAlive()) _rays = Proto.SpawnWidget(Rays, layer: -1);
        if (!_pen.Begin(this, _rays)) return;
        foreach (float side in (ReadOnlySpan<float>)[-0.5f, 0.5f])
            _pen.Line(face.World(new Vector2(side * glass.X, glass.Y / 2f)), panel.At.World(new Vector2(side * panel.Size.X, -panel.Size.Y / 2f)), how.RayColor, how.RayWidth);
    }

    private void Erase(Drawing drawing)
    {
        if (drawing.Root.IsAlive()) Proto.DespawnWidget(drawing.Root);
        foreach (var part in (ReadOnlySpan<Entity>)[drawing.Back, drawing.Pane])
            if (part != Entity.Null && part.IsAlive()) DespawnEntity(part);
    }
}
