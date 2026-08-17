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

        // System that updates mesh data whenever a text component is modified or created
        world.System<TextComponent>()
            .Each((Entity entity, ref TextComponent textComp) =>
            {
                if (!textComp.IsDirty && textComp.MeshCreated) return;

                // Cleaning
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

                // 2. Generate vector glyph geometry
                var (vertices, indices) = GlyphTriangulator.BuildTextMesh(
                    typeface,
                    textComp.Text,
                    textComp.FontSize,
                    textComp.Color
                );

                // 3. Upload or update GPU Mesh Handle
                uint meshId = meshManager.UploadDynamicMesh(vertices.ToArray(), indices.ToArray());

                // 4. Attach/Update Render Mesh component on the Flecs Entity
                entity.Set(new RenderableTextMeshComponent
                {
                    MeshId = meshId,
                    Position = textComp.ScreenPosition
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