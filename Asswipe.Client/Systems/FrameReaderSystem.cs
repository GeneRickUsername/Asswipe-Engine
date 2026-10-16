using Asswipe.Client.Components.Graphics;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Pipelines;

namespace Asswipe.Systems;

public sealed class FrameReaderSystem : EntitySystem
{
    public override void RegisterSystem()
    {
        World.System<TextComponent, FrameReaderComponent>()
            .Kind<PostPhysicsPipeline>()
            .Each((ref text, ref frameReader) =>
            {
                var fps = $"FPS: {1 / World.DeltaTime()}";
                if (text.Text == fps)
                    return;
                text.Text = fps;
                text.IsDirty = true;
            });
    }
}
