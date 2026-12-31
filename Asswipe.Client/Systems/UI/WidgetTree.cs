using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Components.UI;
using Asswipe.Shared.Components.UI;

namespace Asswipe.Client.Systems.UI;

/// <summary>Shared traversal helpers for the widget systems.</summary>
public static class WidgetTree
{
    private static readonly QueryDescription RootQuery = new QueryDescription()
        .WithAll<WidgetRootComponent, WidgetComponent, WidgetRectComponent>();

    /// <summary>Fills <paramref name="roots"/> with widget roots in draw order: panels in the world, then the rest, each by ascending layer, then creation order.</summary>
    public static void CollectRoots(World world, List<Entity> roots)
    {
        roots.Clear();
        var layers = new List<(Entity Entity, bool Flat, int Layer)>();

        world.Query(in RootQuery, (Entity entity, ref WidgetRootComponent root) => layers.Add((entity, !entity.Has<WorldPanelComponent>(), root.Layer)));

        layers.Sort((a, b) =>
        {
            if (a.Flat != b.Flat) return a.Flat.CompareTo(b.Flat);
            int byLayer = a.Layer.CompareTo(b.Layer);
            return byLayer != 0 ? byLayer : a.Entity.Id.CompareTo(b.Entity.Id);
        });

        foreach (var (entity, _, _) in layers)
            roots.Add(entity);
    }

    public static bool IsVisible(Entity widget) =>
        widget.IsAlive() && widget.Has<WidgetComponent>() && widget.Get<WidgetComponent>().Visible;

    public static Entity GetRoot(Entity widget)
    {
        Entity current = widget;
        while (current.IsAlive() && current.Has<WidgetComponent>())
        {
            Entity parent = current.Get<WidgetComponent>().Parent;
            if (parent == Entity.Null || !parent.IsAlive()) break;
            current = parent;
        }
        return current;
    }

    /// <summary>True if the widget is positioned by its parent's WidgetLayout rather than its own anchors.</summary>
    public static bool IsLayoutManaged(Entity widget)
    {
        Entity parent = widget.Get<WidgetComponent>().Parent;
        return parent != Entity.Null && parent.IsAlive() && parent.Has<WidgetLayoutComponent>();
    }

    public static Vector4 Intersect(Vector4 a, Vector4 b)
    {
        float x0 = MathF.Max(a.X, b.X);
        float y0 = MathF.Max(a.Y, b.Y);
        float x1 = MathF.Min(a.X + a.Z, b.X + b.Z);
        float y1 = MathF.Min(a.Y + a.W, b.Y + b.W);
        return new Vector4(x0, y0, MathF.Max(0f, x1 - x0), MathF.Max(0f, y1 - y0));
    }
}
