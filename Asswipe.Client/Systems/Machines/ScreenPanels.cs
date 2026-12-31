using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Components.UI;
using Asswipe.Client.Systems.UI;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;
using Asswipe.Shared.YAML;

namespace Asswipe.Client.Systems.Machines;

/// <summary>Widgets on the faces of machines and devices.</summary>
internal static class ScreenPanels
{
    /// <summary>A widget (with a <see cref="ScreenPanelComponent"/>) on a canvas in the world. It is placed by <see cref="Move"/>.</summary>
    public static Entity Spawn(EntitySystem owner, PrototypeManager prototypes, string widget)
    {
        var root = prototypes.SpawnWidget(widget);
        if (root.IsAlive()) owner.AddComponent(root, new WorldPanelComponent());
        return root;
    }

    /// <summary>Gives it a canvas with room for this much text.</summary>
    public static void Resize(Entity root, Vector2 size, int columns, int rows)
    {
        var look = root.Get<ScreenPanelComponent>();
        ref var panel = ref root.Get<WorldPanelComponent>();
        panel.Pixels = WorldPanels.Fit(size, new Vector2(columns * look.ColumnWidth + look.Margin, rows * look.RowHeight));
        panel.Size = size;
    }

    /// <summary>Puts it on a face.</summary>
    public static void Move(Entity root, BoardFrame face) =>
        root.Get<WorldPanelComponent>().At = face with { Center = face.World(Vector2.Zero, root.Get<ScreenPanelComponent>().Lift) };

    /// <summary>The glass that goes over it, or none. It is placed by <see cref="Cover"/>.</summary>
    public static Entity SpawnPane(PrototypeManager prototypes, Entity root) =>
        root.Get<ScreenPanelComponent>().Pane is { Length: > 0 } pane ? prototypes.SpawnFromPrototype(pane) : Entity.Null;

    /// <summary>Puts the glass over the picture on a face.</summary>
    public static void Cover(Entity pane, Entity root, BoardFrame face, Vector2 size)
    {
        if (pane == Entity.Null || !pane.IsAlive()) return;
        var look = root.Get<ScreenPanelComponent>();
        Box(pane, face with { Center = face.World(Vector2.Zero, look.PaneGap + look.PaneThickness / 2f) }, new Vector3(size, look.PaneThickness));
    }

    /// <summary>Stretches a box of a metre over a place.</summary>
    public static void Box(Entity box, BoardFrame at, Vector3 size)
    {
        ref var t = ref box.Get<TransformComponent>();
        (t.Position, t.Rotation, t.Scale) = (at.Center, at.Rotation, size);
        t.WorldMatrix = t.LocalMatrix;
    }
}
