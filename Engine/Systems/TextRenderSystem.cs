using Asswipe.Engine.Components;
using Asswipe.Engine.Graphics;
using OpenFontSharp;

namespace Asswipe.Engine.Systems;

public class TextRenderSystem : EntitySystem
{
    private readonly Dictionary<string, Typeface> FontCache = new();

    public override void RegisterSystem(World world)
    {
        var meshManager = world.Get<EngineContext>().MeshManager;

        world.System<TextComponent>()
            .Each((Entity entity, ref TextComponent textComp) =>
            {
                if (!textComp.IsDirty && textComp.MeshCreated) return;

                // Cleanup existing mesh on re-build
                if (entity.Has<RenderableTextMeshComponent>())
                {
                    ref var oldRenderMesh = ref entity.GetMut<RenderableTextMeshComponent>();
                    if (oldRenderMesh.MeshId != 0)
                    {
                        meshManager.UnloadMesh(oldRenderMesh.MeshId);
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

                LogInfo($"Saving mesh");
                ObjExporter.SaveToObj(vertices, indices, "Assets/ass.obj");

                if (vertices.Count == 0 || indices.Count == 0)
                {
                    textComp.IsDirty = false;
                    return;
                }

                // 2. Upload mesh to GPU
                uint meshId = meshManager.UploadDynamicMesh(vertices.ToArray(), indices.ToArray());

                // 3. Attach RenderableTextMeshComponent handle
                entity.Set(new RenderableTextMeshComponent
                {
                    MeshId = meshId
                });

                textComp.IsDirty = false;
                textComp.MeshCreated = true;
            });

        world.Observer<RenderableTextMeshComponent>()
            .Event(Ecs.OnRemove)
            .Each((ref RenderableTextMeshComponent renderMesh) =>
            {
                if (renderMesh.MeshId != 0)
                {
                    meshManager.UnloadMesh(renderMesh.MeshId);
                    renderMesh.MeshId = 0;
                }
            });
    }
}