using Arch.Core;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Engine;

namespace Asswipe.Systems;

public sealed class FrameReaderSystem : EntitySystem
{
    // Arch: Declarative query description for entities needing frame/FPS updates
    private readonly QueryDescription _frameReaderQueryDesc = new QueryDescription()
        .WithAll<TextComponent, FrameReaderComponent>();

    // Route execution to the PostPhysics phase in your SystemRegistry schedule
    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;

    public override void RegisterSystem()
    {
        // Initialization if needed
    }

    public override void Update(float deltaTime)
    {
        // Guard against division by zero if deltaTime is 0
        if (deltaTime <= 0f) return;

        var fps = $"FPS: {1f / deltaTime:F1}";

        // Arch query execution over all matching entities
        Core.World.Query(in _frameReaderQueryDesc, (ref TextComponent text, ref FrameReaderComponent frameReader) =>
        {
            if (text.Text == fps)
                return;

            text.Text = fps;
            text.IsDirty = true;
        });
    }
}