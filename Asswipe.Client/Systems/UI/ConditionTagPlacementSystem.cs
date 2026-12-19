using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Systems.Physics;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.UI;

/// <summary>
/// Pins each laid-out <see cref="ConditionTagSystem"/> tag over its body's head with this frame's camera (Overlay / -9, after
/// the camera and the final pose, before WidgetRenderSystem draws); hides tags off screen, behind the camera or too far.
/// Tags that would overlap are stacked: the nearest body keeps its spot and farther ones are pushed up above it.
/// </summary>
public sealed class ConditionTagPlacementSystem : EntitySystem
{
    [Dependency] private ConditionTagSystem _tags = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Overlay;
    public override int Order => -9;

    /// <summary>Gap kept between stacked tags (px).</summary>
    public float StackGap { get; set; } = 2f;

    private readonly List<(Entity Root, Vector2 Anchor, Vector2 Size, float Depth)> _pending = new();
    private readonly List<Vector4> _placed = new();

    public override void Update(float deltaTime)
    {
        _pending.Clear();
        foreach (var (rig, tag) in _tags.Tags)
        {
            if (!tag.Root.IsAlive()) continue;
            ref var node = ref tag.Root.Get<WidgetComponent>();
            if (!node.Visible) continue;
            if (!SkeletonHierarchy.IsAlive(rig)) { node.Visible = false; continue; }

            Vector2 size = tag.Root.Get<WidgetRectComponent>().ComputedSize;
            if (!WorldLabels.TryProject(_tags.Anchor(rig, tag), out Vector2 anchor, out float depth) || depth > _tags.MaxDistance
                || size.X <= 0f || size.Y <= 0f)
            {
                node.Visible = false; // shown again by the next fill if it comes back into view
                continue;
            }
            _pending.Add((tag.Root, anchor, size, depth));
        }

        // Nearest first: it keeps its spot over the head, farther tags move up out of its way.
        _pending.Sort((a, b) => a.Depth.CompareTo(b.Depth));
        _placed.Clear();
        foreach (var (root, anchor, size, _) in _pending)
        {
            // Pivot at the bottom centre, on whole pixels so the text stays crisp.
            Vector2 topLeft = new(MathF.Round(anchor.X - size.X * 0.5f), MathF.Round(anchor.Y - size.Y));
            for (int guard = 0; guard < 16; guard++)
            {
                bool moved = false;
                foreach (var r in _placed)
                {
                    if (topLeft.X >= r.X + r.Z || r.X >= topLeft.X + size.X || topLeft.Y >= r.Y + r.W || r.Y >= topLeft.Y + size.Y) continue;
                    topLeft.Y = r.Y - size.Y - StackGap;
                    moved = true;
                }
                if (!moved) break;
            }

            if (!WorldLabels.OnScreen(topLeft, size)) { root.Get<WidgetComponent>().Visible = false; continue; }
            _placed.Add(new Vector4(topLeft, size.X, size.Y));
            WorldLabels.MoveTo(root, topLeft, anchor);
        }
    }
}

