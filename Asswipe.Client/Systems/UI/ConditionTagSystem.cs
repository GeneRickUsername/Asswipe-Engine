using Asswipe.Shared.Systems.Movement;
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
    public float MaxDistance { get; set; } = 18f;
    /// <summary>Maximum number of nearest overhead condition tags shown at once (prevents 300-NPC UI layout stalls and visual clutter).</summary>
    public int MaxVisibleTags { get; set; } = 12;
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
    private readonly List<(Entity Rig, double DistSq)> _candidates = new();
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
            var eye = Asswipe.Client.Context.RenderFrameContext.Eye;
            var camFwd = Asswipe.Client.Context.RenderFrameContext.CameraForward;
            double maxTagDistSq = (double)MaxDistance * MaxDistance;
            _candidates.Clear();
            Core.World.Query(in Bodies, (Entity e, ref TransformComponent t) =>
            {
                if (!ShowSelf && IsLocalPlayer(e)) return;
                var d = t.Position - eye;
                double d2 = d.LengthSquared;
                if (d2 > maxTagDistSq) return;
                if (System.Numerics.Vector3.Dot(new System.Numerics.Vector3((float)d.X, (float)d.Y, (float)d.Z), camFwd) < -1.5f) return;
                _candidates.Add((e, d2));
            });
            int maxVisible = _candidates.Count > 40 ? Math.Min(MaxVisibleTags, 4)
                : (_candidates.Count > 24 ? Math.Min(MaxVisibleTags, 6) : Math.Max(1, MaxVisibleTags));
            int limit = Math.Min(_candidates.Count, maxVisible);
            if (_candidates.Count > limit)
                _candidates.Sort(static (a, b) => a.DistSq.CompareTo(b.DistSq));
            for (int i = 0; i < limit; i++)
            {
                var rig = _candidates[i].Rig;
                if (!SkeletonHierarchy.IsAlive(rig)) continue;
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
        var up = (CombatMovementSystem.UpOf(rig) * HeadClearance).ToDouble();
        if (SkeletonHierarchy.IsAlive(tag.Head) && tag.Head.Has<TransformComponent>())
            return tag.Head.Get<TransformComponent>().WorldMatrix.GetTranslation() + up;
        return CombatMovementSystem.Above(rig, 1.75f) + up;
    }
}


