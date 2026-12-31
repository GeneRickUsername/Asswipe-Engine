using System.Numerics;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Managers;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Engine;

namespace Asswipe.Systems;

public sealed partial class LightGatherSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private VulkanBufferManager _buffer = default!;

    // Arch: Define declarative QueryDescriptions instead of World.Query<...>()
    private readonly QueryDescription _lightQueryDesc = new QueryDescription()
        .WithAll<TransformComponent, LightComponent>();

    /// <summary>The lamps that light the space the camera is in, where they are and which way they point, for their glare.</summary>
    public List<(Vector3 At, Vector3 Way, LightComponent Light)> Lamps { get; } = [];

    // Route to the Render phase in your SystemRegistry schedule
    public override ExecutionPhase Phase => ExecutionPhase.Render;
    /// <summary>Before VulkanRenderSystem: it bins this frame's lights into clusters and the cascades trace them.</summary>
    public override int Order => -20;

    public override void RegisterSystem()
    {
        // Arch queries are evaluated dynamically using descriptions
    }

    public override void Update(float deltaTime)
    {
        Lamps.Clear();
        unsafe
        {
            // =========================================================================
            // 1. GATHER GPU LIGHTS
            // =========================================================================
            int slot = RenderFrameContext.MapEditorView ? 0 : _spaces.SlotAt(RenderFrameContext.Eye);
            Core.World.Query(in _lightQueryDesc, (Entity entity, ref TransformComponent transform, ref LightComponent lightComp) =>
            {
                ref var lightCtx = ref RenderFrameContext.LightBufferContext;

                if (lightCtx.HostLightsPtr == null || lightCtx.ActiveLightCount >= lightCtx.MaxLights)
                    return;

                var world = transform.WorldMatrix;
                if (_spaces.Map.Several && _spaces.SlotOf(entity) is var at && at != slot)
                {
                    // The sun outside shines on a ship, but one aboard doesn't shine outside.
                    if (!_ships.Between(at, slot, out var pose) || lightComp.LightType == LightType.Directional && !_ships.Inside(slot, at)) return;
                    world *= pose.Matrix;
                }

                Vector3 worldPos = world.GetTranslation().ToFloat();
                Vector3 worldDir = Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, world.ToFloat()));

                Matrix4x4 lightView = Matrix4x4.CreateLookAt(worldPos, worldPos + worldDir, Vector3.UnitY);
                Matrix4x4 lightProj = Matrix4x4.Identity;

                if (lightComp.LightType == LightType.Spot)
                {
                    float fov = lightComp.OuterConeAngle * 2.0f;
                    lightProj = Matrix4x4.CreatePerspectiveFieldOfView(fov, 1.0f, 0.1f, lightComp.Range);
                }
                else if (lightComp.LightType == LightType.Directional)
                {
                    float orthoSize = 20.0f;
                    lightProj = Matrix4x4.CreateOrthographic(orthoSize, orthoSize, 0.1f, lightComp.Range);
                }

                ref GpuLightData dst = ref *(lightCtx.HostLightsPtr + lightCtx.ActiveLightCount);
                dst.PositionWS = new Vector4(worldPos, (float)lightComp.LightType);
                dst.Color = new Vector4(lightComp.Color, lightComp.Intensity);
                dst.DirectionWS = new Vector4(worldDir, lightComp.Range);
                dst.LightViewProj = lightView * lightProj;
                dst.SpotParams = new Vector4(MathF.Cos(lightComp.InnerConeAngle), MathF.Cos(lightComp.OuterConeAngle), 0.005f, lightComp.ShadowIndex);

                lightCtx.ActiveLightCount++;
                if (lightComp.LightType != LightType.Directional && !lightComp.Unseen) Lamps.Add((worldPos, worldDir, lightComp));
            });
        }

        // =========================================================================
        // 2. UPDATE GPU BUFFER COUNTS
        // =========================================================================
        _buffer.UpdateCounts(RenderFrameContext.LightBufferContext.ActiveLightCount);
    }
}