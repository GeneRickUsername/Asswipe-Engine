using System.Globalization;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Managers;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.UI;

/// <summary>
/// Floating damage numbers: every blow that reaches a body (<see cref="DamageDealtEvent"/>: strikes, shots, cuts, and a
/// ragdoll smashing into the floor or a wall) pops a small badge with the body damage where it landed, which floats up and
/// fades. Bright red for cuts, dark red for holes, amber for blunt force, slate for a blow the armor stopped.
/// Rapid small hits on the same spot (a tumbling body scraping along the floor) add up in one badge instead of a spray of
/// them. Contest rolls (<see cref="ContestRollEvent"/>) float the same way as "a vs b": dark green for attribute rolls, dark
/// blue for skill rolls, between the two fighters when opposed and over the person when rolled on them alone.
/// Console: <c>damagenumbers [on|off]</c>.
///
/// <para>The badges are a pool of DamageNumber widgets under one full-screen DamageNumberLayer. They are placed and
/// sized here in the Overlay phase (before WidgetRenderSystem) with this frame's camera, so they never trail.</para>
/// </summary>
public sealed class DamageNumberSystem : EntitySystem
{
    [Dependency] private FontManager _fonts = default!;
    [Dependency] private UiScreenSystem _screens = default!;
    [Dependency] private DevConsoleSystem _console = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Overlay;
    public override int Order => -8;

    public const string LayerWidget = "DamageNumberLayer";
    public const string NumberWidget = "DamageNumber";
    /// <summary>Over the condition tags (3), under the debug overlay (4) and the firearm HUD (5).</summary>
    public const int Layer = 3;

    public bool Enabled { get; set; } = true;
    /// <summary>Seconds a number stays up; it fades over the last <see cref="FadeTime"/>.</summary>
    public float Lifetime { get; set; } = 1.4f;
    public float FadeTime { get; set; } = 0.45f;
    /// <summary>How far it floats up over its life (px).</summary>
    public float Rise { get; set; } = 46f;
    /// <summary>Hits on the same body within this time (s) and distance (m) of a fresh number add to it.</summary>
    public float MergeTime { get; set; } = 0.25f;
    public float MergeDistance { get; set; } = 0.35f;
    /// <summary>Smaller damage is not shown (unless the armor stopped the blow).</summary>
    public float MinDamage { get; set; } = 0.05f;
    /// <summary>Damage at which the badge is drawn bigger.</summary>
    public float BigHit { get; set; } = 25f;
    /// <summary>Numbers further than this from the camera (m) are not shown.</summary>
    public float MaxDistance { get; set; } = 40f;
    public int MaxNumbers { get; set; } = 48;

    public sealed class Number
    {
        public Entity Target;
        public Vector3D<double> Point;
        public float Damage;
        public bool Stopped;
        public WoundKind Wound;
        public float Age;
        /// <summary>Screen-space nudge so numbers landing together do not sit on top of each other (px).</summary>
        public float Jitter;
        /// <summary>Set for a contest roll: its kind, the fighters (Other is null for a roll on one person) and the two values.</summary>
        public ContestKind? Contest;
        public Entity Other = Entity.Null;
        public float FirstValue, SecondValue;
        /// <summary>The second value shows as "??" (a pickpocket against an unseen observer).</summary>
        public bool HideSecond;
        public Entity Widget = Entity.Null;
        public string Text = string.Empty;
    }

    /// <summary>Numbers on screen now (tests, debug).</summary>
    public IReadOnlyList<Number> Active => _active;
    /// <summary>Numbers popped so far (tests).</summary>
    public int Popped { get; private set; }

    private readonly List<Number> _active = new();
    private readonly Stack<Entity> _free = new();
    private Entity _layer = Entity.Null;
    private readonly Dictionary<Entity, (Vector3D<double> Point, int Frame)> _lastPoint = new();
    private readonly Dictionary<string, Entity> _bones = new(StringComparer.Ordinal);
    private int _frame;
    private int _spread;

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public override void RegisterSystem()
    {
        _console.Commands.Register("damagenumbers", "damagenumbers [on|off]",
            "Toggle the floating damage numbers that pop off a body where a blow lands.", ctx =>
            {
                if (ctx.Args.Length > 0) Enabled = ctx.Args[0].ToLowerInvariant() is "on" or "1" or "true";
                else Enabled = !Enabled;
                ctx.Success($"damagenumbers: {(Enabled ? "on" : "off")}");
            });
    }

    // Where the blow landed: the hit and impact events carry the point and are sent just before the damage.
    [Event]
    public void OnCharacterHit(ref CharacterHitEvent ev) => _lastPoint[ev.Target] = (ev.Point, _frame);

    [Event]
    public void OnRagdollImpact(ref RagdollImpactEvent ev) => _lastPoint[ev.Target] = (ev.Point, _frame);

    [Event]
    public void OnDamageDealt(ref DamageDealtEvent ev)
    {
        if (!Enabled || !SkeletonHierarchy.IsAlive(ev.Target)) return;
        float damage = MathF.Max(0f, ev.Result.BodyDamage);
        bool stopped = ev.Result.Glancing && damage < MinDamage;
        if (damage < MinDamage && !stopped) return;

        Vector3D<double> point;
        if (_lastPoint.TryGetValue(ev.Target, out var last) && last.Frame + 1 >= _frame)
            point = last.Point;
        else if (!BonePoint(ev.Target, ev.Bone, out point))
            return;
        Pop(ev.Target, point, damage, ev.Result.Wound, stopped);
    }

    [Event]
    public void OnContestRoll(ref ContestRollEvent ev) => PopContest(ev.Kind, ev.First, ev.Second, ev.FirstValue, ev.SecondValue, ev.HideSecond);

    /// <summary>Shows a contest roll as "first vs second": between the two bodies, or over <paramref name="first"/> when
    /// <paramref name="second"/> is null.</summary>
    public void PopContest(ContestKind kind, Entity first, Entity second, float firstValue, float secondValue, bool hideSecond = false)
    {
        if (!Enabled || !SkeletonHierarchy.IsAlive(first)) return;
        if (!ContestPoint(first, second, out var point)) return;
        if (_active.Count >= MaxNumbers) Release(0);
        if (_active.Count == 0) _spread = 0;
        int step = _spread++ % 6;
        float jitter = (step % 2 == 0 ? -1f : 1f) * ((step / 2) + (step == 0 ? 0f : 0.5f)) * 14f;
        _active.Add(new Number
        {
            Target = first,
            Other = second,
            Point = point,
            Contest = kind,
            Jitter = jitter,
            FirstValue = firstValue,
            SecondValue = secondValue,
            HideSecond = hideSecond,
        });
        Popped++;
    }

    /// <summary>Over the head, or halfway between the two heads.</summary>
    private static bool ContestPoint(Entity first, Entity second, out Vector3D<double> point)
    {
        point = default;
        if (!first.Has<TransformComponent>()) return false;
        var head = new Vector3D<double>(0, 2.1, 0);
        point = first.Get<TransformComponent>().Position + head;
        if (second != Entity.Null && SkeletonHierarchy.IsAlive(second) && second.Has<TransformComponent>())
            point = (point + second.Get<TransformComponent>().Position + head) * 0.5;
        return true;
    }

    /// <summary>Shows a number at a world point (merging into a fresh one on the same spot of the same body).</summary>
    public void Pop(Entity target, Vector3D<double> point, float damage, WoundKind wound, bool stopped = false)
    {
        foreach (var n in _active)
        {
            if (n.Target != target || n.Age > MergeTime || n.Stopped != stopped) continue;
            if (Vector3D.Distance(n.Point, point) > MergeDistance) continue;
            n.Damage += damage;
            if (wound != WoundKind.Crushing) n.Wound = wound; // an open wound in the mix shows as one
            n.Age = MathF.Min(n.Age, MergeTime * 0.5f);
            return;
        }

        if (_active.Count >= MaxNumbers) Release(0);
        // Spread numbers that land together: -1, +1, -2, +2 ... steps of 14 px, reset when the screen is quiet.
        if (_active.Count == 0) _spread = 0;
        int step = _spread++ % 6;
        float jitter = (step % 2 == 0 ? -1f : 1f) * ((step / 2) + (step == 0 ? 0f : 0.5f)) * 14f;
        _active.Add(new Number { Target = target, Point = point, Damage = damage, Wound = wound, Stopped = stopped, Jitter = jitter });
        Popped++;
    }

    public override void Update(float deltaTime)
    {
        _frame++;
        bool showing = Enabled && _screens.CurrentScreen.Length == 0;

        for (int i = _active.Count - 1; i >= 0; i--)
        {
            _active[i].Age += deltaTime;
            if (_active[i].Age >= Lifetime || !showing) Release(i);
        }
        if (_active.Count == 0) return;

        if (!_layer.IsAlive())
        {
            _layer = Proto.SpawnWidget(LayerWidget, layer: Layer);
            _free.Clear();
            foreach (var n in _active) n.Widget = Entity.Null;
            if (!_layer.IsAlive()) return;
        }

        foreach (var n in _active) Place(n);
    }

    private void Place(Number n)
    {
        if (n.Contest != null && SkeletonHierarchy.IsAlive(n.Target) && ContestPoint(n.Target, n.Other, out var follow))
            n.Point = follow; // follows the fighters while it floats
        if (!n.Widget.IsAlive())
        {
            n.Widget = _free.Count > 0 ? _free.Pop() : Proto.SpawnWidget(NumberWidget, parent: _layer);
            if (!n.Widget.IsAlive()) return;
            n.Text = string.Empty;
        }
        ref var node = ref n.Widget.Get<WidgetComponent>();

        if (!WorldLabels.TryProject(n.Point, out Vector2 at, out float depth) || depth > MaxDistance)
        {
            node.Visible = false;
            return;
        }
        node.Visible = true;

        string text = n.Contest != null ? ContestText(n) : n.Stopped ? "0" : Format(n.Damage);
        ref var label = ref n.Widget.Get<WidgetTextComponent>();
        if (!ReferenceEquals(text, n.Text) && text != n.Text) { label.Text = text; n.Text = text; }
        label.FontSize = n.Contest == null && n.Damage >= BigHit ? 28f : 22f;

        float life = Math.Clamp(n.Age / MathF.Max(0.01f, Lifetime), 0f, 1f);
        float alpha = Math.Clamp((Lifetime - n.Age) / MathF.Max(0.01f, FadeTime), 0f, 1f);
        // Pops up quickly, then drifts.
        float rise = Rise * (1f - (1f - life) * (1f - life));

        var (badge, ink) = Colors(n);
        label.Color = ink with { W = ink.W * alpha };
        if (n.Widget.Has<WidgetPanelComponent>())
        {
            ref var panel = ref n.Widget.Get<WidgetPanelComponent>();
            panel.Color = badge with { W = badge.W * alpha };
            panel.BorderColor = panel.BorderColor with { W = 0.85f * alpha };
        }

        var font = _fonts.GetFont(label.Font, label.FontSize);
        Vector2 size = font == null ? new Vector2(40f, 26f) : FontManager.MeasureText(font, text)
            + new Vector2(label.Padding.X + label.Padding.Z, label.Padding.Y + label.Padding.W);
        Vector2 topLeft = new(MathF.Round(at.X + n.Jitter - size.X * 0.5f), MathF.Round(at.Y - rise - size.Y * 0.5f));

        ref var rect = ref n.Widget.Get<WidgetRectComponent>();
        rect.ComputedSize = size;
        rect.Size = Vector2.Zero;
        WorldLabels.MoveTo(n.Widget, topLeft, topLeft);
    }

    private static string ContestText(Number n) =>
        MathF.Round(n.FirstValue).ToString("0", Inv) + " vs " + (n.HideSecond ? "??" : MathF.Round(n.SecondValue).ToString("0", Inv));

    /// <summary>Dark green for an attribute contest, dark blue for a skill contest.</summary>
    public static (Vector4 Badge, Vector4 Ink) ContestColors(ContestKind kind) => kind == ContestKind.Skill
        ? (new Vector4(0.05f, 0.14f, 0.45f, 0.92f), new Vector4(0.86f, 0.92f, 1f, 1f))
        : (new Vector4(0.04f, 0.32f, 0.1f, 0.92f), new Vector4(0.88f, 1f, 0.9f, 1f));

    private static string Format(float damage) =>
        damage >= 9.5f ? damage.ToString("0", Inv) : damage >= 0.95f ? damage.ToString("0", Inv) : damage.ToString("0.0", Inv);

    private static (Vector4 Badge, Vector4 Ink) Colors(Number n)
    {
        if (n.Contest is { } kind) return ContestColors(kind);
        if (n.Stopped) return (new Vector4(0.22f, 0.3f, 0.42f, 0.88f), new Vector4(0.85f, 0.92f, 1f, 1f));
        return n.Wound switch
        {
            WoundKind.Piercing => (new Vector4(0.36f, 0.03f, 0.04f, 0.9f), new Vector4(1f, 0.92f, 0.92f, 1f)),
            WoundKind.Hacking => (new Vector4(0.9f, 0.12f, 0.1f, 0.9f), new Vector4(1f, 1f, 1f, 1f)),
            _ => (new Vector4(0.55f, 0.36f, 0.06f, 0.9f), new Vector4(1f, 0.97f, 0.88f, 1f)),
        };
    }

    private void Release(int index)
    {
        var n = _active[index];
        _active.RemoveAt(index);
        if (!n.Widget.IsAlive()) return;
        n.Widget.Get<WidgetComponent>().Visible = false;
        _free.Push(n.Widget);
    }

    private bool BonePoint(Entity rig, string bone, out Vector3D<double> point)
    {
        _bones.Clear();
        SkeletonHierarchy.BuildBoneNameMap(rig, _bones);
        if (!string.IsNullOrEmpty(bone) && _bones.TryGetValue(bone, out var b) && b.Has<TransformComponent>())
        {
            point = b.Get<TransformComponent>().WorldMatrix.GetTranslation();
            return true;
        }
        point = rig.Has<TransformComponent>() ? rig.Get<TransformComponent>().Position + new Vector3D<double>(0, 1.2, 0) : default;
        return rig.Has<TransformComponent>();
    }
}
