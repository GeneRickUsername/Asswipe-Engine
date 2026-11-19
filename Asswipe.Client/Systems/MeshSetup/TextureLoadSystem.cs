using Asswipe.Client.Components.Graphics;
using Asswipe.Client.Managers;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.MeshSetup;

public sealed partial class TextureLoadSystem : EntitySystem
{
    [Dependency] private VulkanTextureManager _texture = default!;

    // Arch: Declarative query description for entities with a TextureComponent
    private readonly QueryDescription _textureQueryDesc = new QueryDescription()
        .WithAll<TextureComponent>();

    // Route execution to your PrePhysics or Initialization phase
    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;

    public override void RegisterSystem()
    {
        // Initialization if needed
    }

    public override void Update(float deltaTime)
    {
        Core.World.Query(in _textureQueryDesc, (Entity entity, ref TextureComponent texComp) =>
        {
            if (string.IsNullOrEmpty(texComp.TexturePath))
            {
                LogError($"Texture path is empty for entity #{entity.Id}");
                return;
            }

            uint loadedId = _texture.GetOrLoad(texComp.TexturePath);

            if (texComp.TextureId != loadedId)
            {
                texComp.TextureId = loadedId;
                SetComponent(entity, texComp);
            }

            LogInfo($"Loaded Texture ID {loadedId} ('{texComp.TexturePath}') for entity #{entity.Id}");
        });
    }
}