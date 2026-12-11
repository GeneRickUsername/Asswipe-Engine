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
/// The overhead condition tag: a small panel over every body's head listing what it is going through right now (pain,
/// concussion, stunned, knocked down or thrown, blood loss, ...) with the rate or the time left, and its vital organs'
/// integrity (<see cref="ConditionReadout"/>). Console: <c>conditions [on|off]</c>.
///
/// <para>Two steps a frame. PrePhysics / -101 (just before WidgetLayoutSystem) writes the rows, so the panel is sized to
/// this frame's text; <see cref="ConditionTagPlacementSystem"/> (Overlay, after the camera and the final pose) pins the laid-out
/// panel over the head with this frame's camera, so it does not trail the body by a frame.</para>
/// </summary>
public sealed class ConditionTagSystem : EntitySystem
{
    [Dependency] private BodySystem _body = default!;
    [Dependency] private NerveSystem _nerves = default!;
    [Dependency] private RagdollSystem _ragdolls = default!;
    [Dependency] private UiScreenSystem _screens = default!;
    [Dependency] private DevConsoleSystem _console = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -101;

    public const string TagWidget = "ConditionTag";
    public const string RowWidget = "ConditionTagRow";
    /// <summary>Under the damage numbers (3), the debug overlay (4), the firearm HUD (5) and every screen (10+).</summary>
    public const int Layer = 2;

    /// <summary>Show the tags (console: conditions on|off).</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>Also tag the body the local player controls (console: conditions self). Off by default: from the
    /// third-person camera its tag sits right over the tag of whoever the player is facing.</summary>
    public bool ShowSelf { get; set; }
    /// <summary>Tags further than this from the camera (m) are hidden.</summary>
    public float MaxDistance { get; set; } = 30f;
    /// <summary>Height of the tag's bottom edge over the head bone (m).</summary>
    public float HeadClearance { get; set; } = 0.32f;

    internal sealed class Tag
    {
        public Entity Root = Entity.Null;
        public readonly List<Entity> Rows = new();
        public Entity Head = Entity.Null;
        public bool HeadLooked;
        public bool Seen;
        public readonly List<ConditionLine> Lines = new();
    }

    internal readonly Dictionary<Entity, Tag> Tags = new();
    private readonly List<Entity> _rigs = new();
    private readonly List<Entity> _gone = new();
    private readonly Dictionary<string, Entity> _bones = new(StringComparer.Ordinal);

    private static readonly QueryDescription Bodies = new QueryDescription()
        .WithAll<TransformComponent>()
        .WithAny<BodyComponent, NerveComponent>();

    /// <summary>The lines last shown for a body (tests, debug); empty when it has no tag.</summary>
    public IReadOnlyList<ConditionLine> LinesOf(Entity rig) =>
        Tags.TryGetValue(rig, out var tag) ? tag.Lines : Array.Empty<ConditionLine>();

    /// <summary>The tag's root widget for a body, Entity.Null when none.</summary>
    public Entity TagOf(Entity rig) => Tags.TryGetValue(rig, out var tag) ? tag.Root : Entity.Null;

    public override void RegisterSystem()
    {
        _console.Commands.Register("conditions", "conditions [on|off|self]",
            "Toggle the condition tags over characters' heads (pain, concussion, stun, blood loss, organs); 'self' toggles your own.", ctx =>
            {
                string arg = ctx.Args.Length > 0 ? ctx.Args[0].ToLowerInvariant() : string.Empty;
                if (arg == "self") ShowSelf = !ShowSelf;
                else if (arg.Length > 0) Enabled = arg is "on" or "1" or "true";
                else Enabled = !Enabled;
                ctx.Success($"conditions: {(Enabled ? "on" : "off")}, own tag {(ShowSelf ? "on" : "off")}");
            });
    }

    /// <summary>Tags are for the game view: hidden while a menu, pause screen or editor is up.</summary>
    internal bool Showing => Enabled && _screens.CurrentScreen.Length == 0;

    public override void Update(float deltaTime)
    {
        foreach (var tag in Tags.Values) tag.Seen = false;

        if (Showing)
        {
            _rigs.Clear();
            Core.World.Query(in Bodies, (Entity e) => _rigs.Add(e));
            foreach (var rig in _rigs)
            {
                if (!SkeletonHierarchy.IsAlive(rig)) continue;
                if (!ShowSelf && IsLocalPlayer(rig)) continue;
                if (!Tags.TryGetValue(rig, out var tag)) Tags[rig] = tag = new Tag();
                tag.Seen = true;
                Fill(rig, tag);
            }
        }

        _gone.Clear();
        foreach (var (rig, tag) in Tags)
        {
            if (tag.Seen) continue;
            if (!SkeletonHierarchy.IsAlive(rig)) { Proto.DespawnWidget(tag.Root); _gone.Add(rig); continue; }
            tag.Lines.Clear();
            if (tag.Root.IsAlive()) tag.Root.Get<WidgetComponent>().Visible = false;
        }
        foreach (var rig in _gone) Tags.Remove(rig);
    }

    /// <summary>The body this client's player steers (not a networked one predicted elsewhere).</summary>
    public static bool IsLocalPlayer(Entity rig)
    {
        if (!rig.Has<CombatMovementComponent>() || !rig.Get<CombatMovementComponent>().PlayerControlled) return false;
        return !rig.Has<NetworkIdComponent>() || rig.Has<PredictedLocallyComponent>();
    }

    private void Fill(Entity rig, Tag tag)
    {
        ConditionReadout.Describe(rig, _body, _nerves, _ragdolls, tag.Lines);

        if (!tag.Root.IsAlive())
        {
            tag.Rows.Clear();
            tag.Root = Proto.SpawnWidget(TagWidget, layer: Layer);
            if (!tag.Root.IsAlive()) return;
        }

        while (tag.Rows.Count < tag.Lines.Count)
        {
            var row = Proto.SpawnWidget(RowWidget, parent: tag.Root);
            if (!row.IsAlive()) return;
            tag.Rows.Add(row);
        }

        for (int i = 0; i < tag.Rows.Count; i++)
        {
            var row = tag.Rows[i];
            bool used = i < tag.Lines.Count;
            row.Get<WidgetComponent>().Visible = used;
            if (!used) continue;
            ref var text = ref row.Get<WidgetTextComponent>();
            text.Text = tag.Lines[i].Text;
            text.Color = ConditionReadout.Color(tag.Lines[i].Severity);
        }

        tag.Root.Get<WidgetComponent>().Visible = tag.Lines.Count > 0;
    }

    /// <summary>World point the tag's bottom edge sits on: over the head bone (or the rig's origin when it has none).</summary>
    internal Vector3D<double> Anchor(Entity rig, Tag tag)
    {
        if (!tag.HeadLooked || (tag.Head != Entity.Null && !SkeletonHierarchy.IsAlive(tag.Head)))
        {
            _bones.Clear();
            SkeletonHierarchy.BuildBoneNameMap(rig, _bones);
            tag.Head = _bones.TryGetValue("head", out var head) ? head : Entity.Null;
            tag.HeadLooked = true;
        }
        var up = new Vector3D<double>(0, HeadClearance, 0);
        if (SkeletonHierarchy.IsAlive(tag.Head) && tag.Head.Has<TransformComponent>())
            return tag.Head.Get<TransformComponent>().WorldMatrix.GetTranslation() + up;
        return rig.Get<TransformComponent>().Position + new Vector3D<double>(0, 1.75, 0) + up;
    }
}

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
