using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Components.UI;
using Asswipe.Client.Systems.UI;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;
using Asswipe.Shared.YAML;

namespace Asswipe.Client.Systems.Machines;

/// <summary>Widgets on the faces of machines and devices.</summary>
internal static class ScreenPanels
{
    /// <summary>How far a panel stands off what it is on (m), so that it is not hidden by it.</summary>
    public const float Proud = 0.001f;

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

    public static void Move(Entity root, BoardFrame face) => root.Get<WorldPanelComponent>().At = face with { Center = face.World(Vector2.Zero, Proud) };
}
