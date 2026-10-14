using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Pipelines;

namespace Asswipe.Engine.Systems;

public sealed class FrameReaderSystem : EntitySystem
{
    public override void RegisterSystem()
    {
        World.System<TextComponent, FrameReaderComponent>()
            .Kind<PostPhysicsPipeline>()
            .Each((ref TextComponent text, ref FrameReaderComponent frameReader) =>
            {
                var fps = $"FPS: {1 / World.DeltaTime()}";
                if (text.Text == fps)
                    return;
                text.Text = fps;
                text.IsDirty = true;
            });
    }
}