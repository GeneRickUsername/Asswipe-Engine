using Asswipe.Engine.Components.Context;
using Asswipe.Engine.Components.Graphics;

namespace Asswipe.Engine.Systems.MeshSetup;

public sealed partial class TextureLoadSystem : EntitySystem
{
    public override void RegisterSystem(EngineApp engine, Core core, World world)
    {
        var textureManager = engine.TextureManager;

        world.Observer<TextureComponent>("OnTextureAddedOrChanged")
            .Event(Ecs.OnSet)
            .Each((entity, ref texComp) =>
            {
                if (string.IsNullOrEmpty(texComp.TexturePath))
                {
                    LogError($"Texture path is empty for entity {entity.Id}");
                    return;
                }

                uint loadedId = textureManager.GetOrLoad(texComp.TexturePath);

                if (texComp.TextureId != loadedId)
                {
                    ref var mutTex = ref entity.GetMut<TextureComponent>();
                    mutTex.TextureId = loadedId;
                }

                LogInfo($"Loaded Texture ID {loadedId} ('{texComp.TexturePath}') for entity {entity.Id}");
            });
    }
}