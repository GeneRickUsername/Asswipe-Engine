using System.Numerics;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Pipelines;
using Silk.NET.Assimp;

namespace Asswipe.Engine.Systems;

public sealed class FrameReaderSystem : EntitySystem
{
    public override void RegisterSystem(EngineApp engine, Core core, World world)
    {
        world.System<TextComponent, FrameReaderComponent>()
            .Kind<PostPhysicsPipeline>()
            .Each((ref TextComponent text, ref FrameReaderComponent frameReader) =>
            {
                var fps = $"FPS: {1 / world.DeltaTime()}";
                if (text.Text == fps)
                    return;
                text.Text = fps;
                text.IsDirty = true;
            });
    }
}