using Asswipe.Client.Components.Graphics;
using Asswipe.Client.Graphics;
using Asswipe.Client.Managers;
using Asswipe.Engine;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Engine;
using OpenFontSharp;

namespace Asswipe.Systems.MeshSetup;

public class TextRenderSystem : EntitySystem
{
    [Dependency] private VulkanMeshManager _mesh = default!;

    private readonly Dictionary<string, Typeface> FontCache = new();

    public override void RegisterSystem()
    {
        World.System<TextComponent>()
            .Each((entity, ref textComp) =>
            {
                if (!textComp.IsDirty && textComp.MeshCreated) return;

                // Cleanup existing mesh on re-build
                if (entity.Has<RenderableTextMeshComponent>())
                {
                    ref var oldRenderMesh = ref entity.GetMut<RenderableTextMeshComponent>();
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

                // 3. Attach RenderableTextMeshComponent handle
                entity.Set(new RenderableTextMeshComponent
                {
                    MeshId = meshId
                });

                textComp.IsDirty = false;
                textComp.MeshCreated = true;
            });

        World.Observer<RenderableTextMeshComponent>()
            .Event(Ecs.OnRemove)
            .Each((ref renderMesh) =>
            {
                if (renderMesh.MeshId != 0)
                {
                    _mesh.UnloadMesh(renderMesh.MeshId);
                    renderMesh.MeshId = 0;
                }
            });
    }
}
