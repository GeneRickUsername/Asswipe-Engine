using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Client.Systems.Spills;

/// <summary>
/// Draws the mess: a disc for each patch, facing the way its surface does, as wide as its liquid lies at the fluids' film
/// thickness and in their mixed color. It spreads out to that size instead of jumping there.
/// </summary>
public sealed class SpillViewSystem : EntitySystem
{
    [Dependency] private PuddleRenderPass _renderPass = default!;
    [Dependency] private SpillSyncSystem _sync = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 905; // after the particles have landed this frame

    /// <summary>Seconds for a patch to spread most of the way (63%) to its size.</summary>
    public float SpreadTime { get; set; } = 0.6f;
    /// <summary>Widest disc (m): a full cell and enough past it to join the next ones.</summary>
    public float WidestRadius { get; set; } = 0.8f;
    /// <summary>How far off the surface it is drawn (m), so it never fights it in the depth test.</summary>
    public float Lift { get; set; } = 0.003f;
    public float Roughness { get; set; } = 0.05f;
    public float Specular { get; set; } = 0.5f;

    private readonly Dictionary<(Entity Grid, int Id), float> _radii = new();
    private readonly HashSet<(Entity Grid, int Id)> _seen = new();
    private readonly List<GpuPuddle> _discs = new();
    private GpuPuddle[] _gpu = new GpuPuddle[PuddleRenderPass.MaxPuddlesPerFrame];

    public override void Update(float deltaTime)
    {
        float closer = 1f - MathF.Exp(-Math.Clamp(deltaTime, 0f, 0.1f) / MathF.Max(0.05f, SpreadTime));
        _seen.Clear();
        _discs.Clear();
        foreach (var (grid, look) in _sync.Known())
        {
            var (color, litres, film) = Mix(look);
            float target = MathF.Min(WidestRadius, MathF.Sqrt(litres * 0.001f / (MathF.PI * MathF.Max(1e-4f, film))));
            var key = (grid, look.Id);
            _seen.Add(key);
            if (!_radii.TryGetValue(key, out float radius)) radius = target / 3f;
            _radii[key] = radius += (target - radius) * closer;

            Vector3 point = look.Cell.Corner + look.At + look.Normal * (Lift + (look.Normal.Y > 0.7f ? litres * 0.001f : 0f)), normal = look.Normal;
            if (grid != Entity.Null && grid.Has<TransformComponent>())
            {
                var t = grid.Get<TransformComponent>();
                point = t.Position.ToFloat() + Vector3.Transform(point, t.Rotation);
                normal = Vector3.Transform(normal, t.Rotation);
            }
            // Its own outline, the same on every machine.
            var seed = new Vector2(look.Id * 0.61803f % 1f, look.Id * 0.41421f % 1f);
            _discs.Add(new GpuPuddle { CenterRadius = new Vector4(point, radius), Color = color, Params = new Vector4(seed, Roughness, Specular), Normal = new Vector4(normal, 0f) });
        }
        foreach (var gone in _radii.Keys.Where(k => !_seen.Contains(k)).ToList()) _radii.Remove(gone);

        if (_discs.Count > _gpu.Length)
        {
            Vector4 view = RenderFrameContext.DeferredLightingPushConstants.CameraView;
            var eye = new Vector3(view.X, view.Y, view.Z);
            _discs.Sort((a, b) => Away(a).CompareTo(Away(b)));
            float Away(in GpuPuddle p) => Vector3.DistanceSquared(new Vector3(p.CenterRadius.X, p.CenterRadius.Y, p.CenterRadius.Z), eye);
        }
        int count = Math.Min(_discs.Count, _gpu.Length);
        _discs.CopyTo(0, _gpu, 0, count);
        _renderPass.Stage(_gpu, count);
    }

    /// <summary>The fluids' colors and film thickness by their share of the volume.</summary>
    private (Vector4 Color, float Litres, float Film) Mix(in SpillLook look)
    {
        Vector4 color = Vector4.Zero;
        float all = 0f, film = 0f;
        foreach (var (fluid, litres) in look.Holds)
        {
            var kind = Proto.TryIndex<FluidPrototype>(fluid) ?? new FluidPrototype();
            all += litres;
            color += kind.Color * litres;
            film += kind.FilmThickness * litres;
        }
        return all > 0f ? (color / all, all, film / all) : default;
    }
}
