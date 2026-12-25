using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Movement;
using Asswipe.Client.Systems.UI;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// The reticle of a gun aimed in third person: a dot on what the player looks at, and a circle on what the gun's sights point at. They fade in
/// as the gun comes up. In first person the sights themselves are aimed with.
/// </summary>
public sealed class AimReticleSystem : EntitySystem
{
    [Dependency] private AimCameraSystem _aimCamera = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Overlay;
    public override int Order => -7; // before WidgetRenderSystem, after this frame's camera

    private const string CircleWidget = "AimReticleCircle", DotWidget = "AimReticleDot";

    private readonly Mark _circle = new(CircleWidget), _dot = new(DotWidget);

    /// <summary>How opaque the reticle is (0 to 1), and where on the screen its circle and dot are (tests).</summary>
    public float Opacity { get; private set; }
    public Vector2 Circle => _circle.At;
    public Vector2 Dot => _dot.At;

    public override void Update(float deltaTime)
    {
        var e = _aimCamera.Active ? _aimCamera.Player : Entity.Null;
        Opacity = 0f;
        AimComponent aim = default;
        if (SkeletonHierarchy.IsAlive(e) && e.Has<HeldFirearmComponent>() && e.Has<AimComponent>() && e.Has<CharacterRigComponent>())
        {
            aim = e.Get<AimComponent>();
            if (aim.HasGunTarget) Opacity = Math.Clamp(aim.Zoom, 0f, 1f) * (1f - e.Get<CharacterRigComponent>().FirstBlend);
        }
        Show(_circle, aim.GunTarget);
        Show(_dot, aim.Target);
    }

    private void Show(Mark mark, in Vector3D<double> at)
    {
        if (!SkeletonHierarchy.IsAlive(mark.Widget))
        {
            if (Opacity <= 0f) return;
            mark.Widget = Proto.SpawnWidget(mark.Prototype, layer: 4);
            if (!SkeletonHierarchy.IsAlive(mark.Widget)) return;
            mark.Panels.Clear();
            Collect(mark.Widget, mark.Panels);
        }
        bool seen = WorldLabels.TryProject(at, out var screen, out _) && Opacity > 0f;
        mark.Widget.Get<WidgetComponent>().Visible = seen;
        if (!seen) return;
        mark.At = screen;
        foreach (var (part, color, border) in mark.Panels)
        {
            ref var panel = ref part.Get<WidgetPanelComponent>();
            (panel.Color, panel.BorderColor) = (color with { W = color.W * Opacity }, border with { W = border.W * Opacity });
        }
        var corner = screen - mark.Widget.Get<WidgetRectComponent>().Size / 2f;
        WorldLabels.MoveTo(mark.Widget, corner, corner);
    }

    private static void Collect(Entity widget, List<(Entity, Vector4, Vector4)> into)
    {
        if (widget.Has<WidgetPanelComponent>()) into.Add((widget, widget.Get<WidgetPanelComponent>().Color, widget.Get<WidgetPanelComponent>().BorderColor));
        foreach (var child in widget.Get<WidgetComponent>().Children) Collect(child, into);
    }

    private sealed class Mark(string prototype)
    {
        public readonly string Prototype = prototype;
        public readonly List<(Entity Part, Vector4 Color, Vector4 Border)> Panels = new();
        public Entity Widget = Entity.Null;
        public Vector2 At;
    }
}
