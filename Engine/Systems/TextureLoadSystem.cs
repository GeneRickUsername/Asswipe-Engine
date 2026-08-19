using Asswipe.Engine.Components.Graphics;

namespace Asswipe.Engine.Systems;

public sealed partial class TextureLoadSystem : EntitySystem
{
    public override void RegisterSystem(World world)
    {
        var textureManager = world.Get<EngineContext>().TextureManager;

        world.Observer<TextureComponent>("OnTextureAddedOrChanged")
            .Event(Ecs.OnSet)
            .Each((Entity entity, ref TextureComponent texComp) =>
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