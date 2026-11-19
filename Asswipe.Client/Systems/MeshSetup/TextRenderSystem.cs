using Arch.Core.Extensions;
using Asswipe.Client.Graphics;
using Asswipe.Client.Managers;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Engine;
using OpenFontSharp;

namespace Asswipe.Client.Systems.MeshSetup;

public sealed class TextRenderSystem : EntitySystem
{
    [Dependency] private VulkanMeshManager _mesh = default!;

    private readonly Dictionary<string, Typeface> FontCache = new();

    // Arch: Declarative query description for text rendering entities
    private readonly QueryDescription _textQueryDesc = new QueryDescription()
        .WithAll<TextComponent>();

    // Route execution to the PostPhysics phase in your SystemRegistry schedule
    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;

    public override void RegisterSystem()
    {
        // Initialization if needed
    }

    public override void Update(float deltaTime)
    {
        Core.World.Query(in _textQueryDesc, (Entity entity, ref TextComponent textComp) =>
        {
            if (!textComp.IsDirty && textComp.MeshCreated) return;

            // Cleanup existing mesh on re-build
            if (entity.Has<RenderableTextMeshComponent>())
            {
                ref var oldRenderMesh = ref entity.Get<RenderableTextMeshComponent>();
                if (oldRenderMesh.MeshId != 0)
                {
                    _mesh.UnloadMesh(oldRenderMesh.MeshId);
                    oldRenderMesh.MeshId = 0;
                }
            }

            if (string.IsNullOrEmpty(textComp.Text) || !File.Exists(textComp.FontPath))
            {
                textComp.IsDirty = false;
                return;
            }

            if (!FontCache.TryGetValue(textComp.FontPath, out var typeface))
            {
                using var fs = File.OpenRead(textComp.FontPath);
                var reader = new OpenFontReader();
                typeface = reader.Read(fs);
                FontCache[textComp.FontPath] = typeface;
                LogInfo($"Font loaded and cached: {textComp.FontPath}.");
            }

            // 1. Generate 3D vector glyph mesh using FontSize as base mesh resolution
            float baseFontSize = textComp.FontSize > 0 ? textComp.FontSize : 1.0f;
            var (vertices, indices) = GlyphTriangulator.BuildTextMesh(
                typeface,
                textComp.Text,
                baseFontSize,
                textComp.Color
            );

            if (vertices.Count == 0 || indices.Count == 0)
            {
                textComp.IsDirty = false;
                return;
            }

            // 2. Upload mesh to GPU
            uint meshId = _mesh.UploadDynamicMesh(vertices.ToArray(), indices.ToArray());

            // 3. Attach or update RenderableTextMeshComponent handle using Arch world API
            var renderableTextMesh = new RenderableTextMeshComponent { MeshId = meshId };
            if (entity.Has<RenderableTextMeshComponent>())
                SetComponent(entity, renderableTextMesh);
            else
                AddComponent(entity, renderableTextMesh);

            textComp.IsDirty = false;
            textComp.MeshCreated = true;
        });
    }

    // Note on Ecs.OnRemove: 
    // Since Arch lacks native component-removal hooks, GPU resource cleanup for unmanaged 
    // meshes upon entity destruction should be managed via your world disposal pipeline 
    // or an explicit cleanup event published via `Arch.Arch.Bus.EventBus`.
}