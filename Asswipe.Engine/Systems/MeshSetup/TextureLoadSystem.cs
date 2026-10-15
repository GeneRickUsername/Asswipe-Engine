using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Managers;

namespace Asswipe.Engine.Systems.MeshSetup;

public sealed partial class TextureLoadSystem : EntitySystem
{
    [Dependency] private VulkanTextureManager _texture = default!;
    public override void RegisterSystem()
    {
        World.Observer<TextureComponent>("OnTextureAddedOrChanged")
            .Event(Ecs.OnSet)
            .Each((entity, ref texComp) =>
            {
                if (string.IsNullOrEmpty(texComp.TexturePath))
                {
                    LogError($"Texture path is empty for entity {entity.Id}");
                    return;
                }

                uint loadedId = _texture.GetOrLoad(texComp.TexturePath);

                if (texComp.TextureId != loadedId)
                {
                    ref var mutTex = ref entity.GetMut<TextureComponent>();
                    mutTex.TextureId = loadedId;
                }

                LogInfo($"Loaded Texture ID {loadedId} ('{texComp.TexturePath}') for entity {entity.Id}");
            });
    }
}