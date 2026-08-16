using Asswipe.Engine.Components;

namespace Asswipe.Engine.Systems;

public sealed partial class TextUIRenderSystem : EntitySystem
{
    public override void RegisterSystem(World world)
    {
        // Executes in OnRender or a PostRender phase
        world.System<TextUIComponent>("TextUIRenderSystem")
            .Kind(Ecs.OnStore)
            .Each((Entity e, ref TextUIComponent textUI) =>
            {
                if (string.IsNullOrEmpty(textUI.Text)) return;

                // 1. If text or position changed, rebuild the mesh/vertex buffer
                if (textUI.IsDirty)
                {
                    // Re-generate curve vertex buffer via FontCurveMeshBuilder
                    textUI.IsDirty = false;
                }

                // 2. Bind Text Pipeline (Alpha Blending Enabled, Depth Test Disabled)
                // 3. Push Screen Size Constants
                // 4. Draw Indexed Mesh
            });
    }
}