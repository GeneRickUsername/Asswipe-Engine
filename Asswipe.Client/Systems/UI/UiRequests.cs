using Asswipe.Shared.Components.UI;

namespace Asswipe.Client.Systems.UI;

/// <summary>
/// Creates one-shot <see cref="UiRequestComponent"/> entities. Safe to call from event handlers (clicks, console
/// commands, network callbacks): the screen/visualizer systems apply them on their next Update.
/// </summary>
public static class UiRequests
{
    public static void ShowScreen(World world, string screenId) =>
        world.Create(new UiRequestComponent { Kind = UiRequestKind.ShowScreen, Target = screenId ?? string.Empty });

    public static void ToggleVisualizer(World world, string visualizerId, string argument = "") =>
        world.Create(new UiRequestComponent { Kind = UiRequestKind.ToggleVisualizer, Target = visualizerId, Argument = argument });

    public static void OpenVisualizer(World world, string visualizerId, string argument = "") =>
        world.Create(new UiRequestComponent { Kind = UiRequestKind.OpenVisualizer, Target = visualizerId, Argument = argument });

    public static void CloseVisualizer(World world, string visualizerId) =>
        world.Create(new UiRequestComponent { Kind = UiRequestKind.CloseVisualizer, Target = visualizerId });

    public static void Quit(World world) =>
        world.Create(new UiRequestComponent { Kind = UiRequestKind.Quit });

    private static readonly QueryDescription RequestQuery = new QueryDescription().WithAll<UiRequestComponent>();

    /// <summary>Collects (and destroys) pending requests whose kind matches <paramref name="accept"/>.</summary>
    public static void Drain(World world, Func<UiRequestKind, bool> accept, List<UiRequestComponent> output)
    {
        output.Clear();
        var consumed = new List<Entity>();

        world.Query(in RequestQuery, (Entity entity, ref UiRequestComponent request) =>
        {
            if (!accept(request.Kind)) return;
            output.Add(request);
            consumed.Add(entity);
        });

        foreach (var entity in consumed)
            world.Destroy(entity);
    }
}
