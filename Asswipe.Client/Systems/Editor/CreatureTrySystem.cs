using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Graphics.Creatures;
using Asswipe.Client.Managers;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.MeshSetup;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Gravity;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Movement;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Prototypes.Physics;
using Asswipe.Shared.Systems.Body;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Systems.Physics;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// "Try it" in the body part editor (<see cref="CreaturePartsSystem"/>): the creature as it is now, saved or not, gets its real
/// body on a floor. WASD walks it, a click cuts it, and buttons bend its joints one after another or drop it as a ragdoll.
/// Any change to its parts ends it.
/// </summary>
public sealed class CreatureTrySystem : EntitySystem
{
    [Dependency] private UiScreenSystem _screens = default!;
    [Dependency] private CreaturePartsSystem _parts = default!;
    [Dependency] private CreatureBodySystem _bodies = default!;
    [Dependency] private VulkanMeshManager _meshes = default!;
    [Dependency] private DamageSystem _damage = default!;
    [Dependency] private RagdollSystem _ragdolls = default!;

    private const string Prefix = "try:";
    private const float FloorSize = 60f, FloorDepth = 0.5f, Away = 200f, ToRadians = MathF.PI / 180f;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    /// <summary>After the editor, and before the movement.</summary>
    public override int Order => -75;

    private readonly Queue<string> _pending = new();
    private CreatureEditorRulesPrototype _rules = new();
    private Entity _floor = Entity.Null;
    private string _draft = string.Empty;
    private int _count;
    private bool _bending;
    private float _bendTime;

    /// <summary>The creature that is tried out.</summary>
    public Entity Creature { get; private set; } = Entity.Null;
    public bool Active => _draft.Length > 0;
    public bool Bending => _bending;
    /// <summary>Where it is told to walk, besides the keys (tests).</summary>
    public Vector3 Walk { get; set; }

    [Event]
    public void OnWidgetClicked(ref WidgetClickedEvent ev)
    {
        if (ev.Action.StartsWith(Prefix, StringComparison.Ordinal)) _pending.Enqueue(ev.Action);
    }

    public override void Update(float deltaTime)
    {
        bool shown = _screens.CurrentScreen == CreaturePartsSystem.ScreenId && _screens.CurrentRoot.IsAlive();
        if (Active && (!shown || !_parts.Trying || !SkeletonHierarchy.IsAlive(Creature))) Stop();
        if (!shown) { _pending.Clear(); return; }
        while (_pending.TryDequeue(out string? action)) Handle(action);
        if (Active)
        {
            Steer(deltaTime);
            _bendTime += deltaTime;
            bool overUi = Input.IsMouseCapturedByUi;
            if (!overUi && Input.IsMouseButtonPressed(MouseButton.Left) && EditorViewport.TryMouseRay(out var from, out var way)) CutAt(from, way);
        }
        Show(_screens.CurrentRoot);
    }

    /// <summary>Does what a button does (tests go the same way).</summary>
    public void Handle(string action)
    {
        switch (action)
        {
            case "try:start" when Active: Stop(); break;
            case "try:start": Start(); break;
            case "try:bend" when Active: (_bending, _bendTime) = (!_bending, 0f); break;
            case "try:drop" when Active: Drop(); break;
        }
    }

    // ------------------------------------------------------------------ start and stop

    public bool Start()
    {
        if (!_parts.Settled) { _parts.SetStatus("The skin is still being joined."); return false; }
        if (_parts.Placing || _parts.Assembly.Last!.Problems.Count > 0) { _parts.SetStatus("Every part has to be on it first."); return false; }
        _rules = Proto.TryIndex<CreatureEditorRulesPrototype>(CreatureEditorRulesPrototype.DefaultId) ?? _rules;
        var origin = _parts.View.Origin;
        _draft = $"{_parts.View.PreviewPrototype}#try{++_count}";
        _bodies.Offer(_draft, CreatureAuthoring.Clone(_parts.Assembly.Creature, _draft));

        Creature = Proto.SpawnFromPrototype(_parts.View.PreviewPrototype);
        AddOrSet(Creature, new LoadMeshComponent { MeshPath = CreatureMesh.Prefix + _draft });
        AddOrSet(Creature, new TransformComponent { Position = origin, Rotation = Quaternion.Identity, Scale = Vector3.One });
        if (!Creature.Has<TransformDirtyComponent>()) AddComponent(Creature, new TransformDirtyComponent());
        if (Creature.Has<AiComponent>()) RemoveComponent<AiComponent>(Creature);
        bool legs = _parts.Assembly.Joints.Any(j => Proto.TryIndex<CreaturePartPrototype>(j.Part.Id ?? string.Empty)?.Kind == PartKind.Leg);
        if (legs && !Creature.Has<CombatMovementComponent>()) AddComponent(Creature, new CombatMovementComponent { PlayerControlled = false, VelocityFacing = true });
        else if (!legs && Creature.Has<CombatMovementComponent>()) RemoveComponent<CombatMovementComponent>(Creature);

        _floor = SpawnEntity();
        AddComponent(_floor, new TransformComponent { Position = origin - new Vector3D<double>(0, FloorDepth / 2, 0), Rotation = Quaternion.Identity, Scale = Vector3.One });
        AddComponent(_floor, new MapBrushComponent { Size = new Vector3(FloorSize, FloorDepth, FloorSize), Color = new Vector4(0.3f, 0.3f, 0.32f, 1f) });
        // Nothing pulls on the stage by itself.
        AddComponent(_floor, new GravityBoxComponent { Size = new Vector3(FloorSize), Strength = 1f });

        // The one that is worked on waits out of sight.
        MovePreview(origin - new Vector3D<double>(0, Away, 0));
        _parts.Trying = true;
        _parts.SetStatus(legs ? "WASD: walk   Shift: run   click: cut it" : "It has no legs to walk on.   click: cut it");
        return true;
    }

    public void Stop()
    {
        if (SkeletonHierarchy.IsAlive(Creature)) DespawnEntity(Creature);
        if (_floor.IsAlive()) DespawnEntity(_floor);
        (Creature, _floor, _bending, Walk) = (Entity.Null, Entity.Null, false, Vector3.Zero);
        _bodies.Withdraw(_draft);
        _meshes.Forget(CreatureMesh.Prefix + _draft);
        _draft = string.Empty;
        MovePreview(_parts.View.Origin);
        _parts.View.PreciseFocus = new Vector3D<double>(0, 1, 0);
        _parts.Trying = false;
        _parts.SetStatus(string.Empty);
    }

    private void MovePreview(Vector3D<double> to)
    {
        var preview = _parts.View.Preview;
        if (!SkeletonHierarchy.IsAlive(preview)) return;
        preview.Get<TransformComponent>().Position = to;
        if (!preview.Has<TransformDirtyComponent>()) AddComponent(preview, new TransformDirtyComponent());
    }

    private void AddOrSet<T>(Entity e, T component) where T : struct, IComponent
    {
        if (e.Has<T>()) e.Get<T>() = component;
        else AddComponent(e, component);
    }

    // ------------------------------------------------------------------ what it does

    private void Steer(float dt)
    {
        var at = (Creature.Get<TransformComponent>().Position - _parts.View.Origin);
        _parts.View.PreciseFocus = at + new Vector3D<double>(0, 1, 0);
        if (!Creature.Has<CombatMovementComponent>()) return;
        _parts.View.Basis(out var forward, out var right, out _);
        static float Axis(Key plus, Key minus) => (Input.IsKeyDown(plus) ? 1f : 0f) - (Input.IsKeyDown(minus) ? 1f : 0f);
        var way = forward with { Y = 0f } * Axis(Key.W, Key.S) + right with { Y = 0f } * Axis(Key.D, Key.A) + Walk;
        ref var move = ref Creature.Get<CombatMovementComponent>();
        move.Intent.Move = Vector2.Zero;
        move.Intent.Run = Input.IsKeyDown(Key.ShiftLeft);
        if (way.LengthSquared() < 1e-4f) return;
        float off = LaneMath.WrapAngle(CombatMovementSystem.YawOf(Vector3.UnitY, Vector3.Normalize(way)) - move.Yaw), most = _rules.TryTurn * ToRadians * dt;
        move.Yaw = LaneMath.WrapAngle(move.Yaw + Math.Clamp(off, -most, most));
        // It turns first, then goes. The push is told in its own frame, as the AI does.
        var ahead = CombatMovementSystem.Forward(Vector3.UnitY, move.Yaw);
        way = Vector3.Normalize(way);
        move.Intent.Move = new Vector2(Vector3.Dot(way, Vector3.Cross(ahead, Vector3.UnitY)), Vector3.Dot(way, ahead)) * MathF.Max(_rules.TryCreep, MathF.Cos(off));
    }

    private void Drop()
    {
        bool lies = Creature.Has<RagdollComponent>() && Creature.Get<RagdollComponent>().Mode is RagdollMode.Limp or RagdollMode.Active;
        if (lies) _ragdolls.ExitRagdoll(Creature);
        else if (!_ragdolls.EnterLimp(Creature)) _parts.SetStatus("It has no hit shapes to fall with.");
        _bending = false;
    }

    /// <summary>A cut where a ray meets it. It bleeds as any other wound.</summary>
    public bool CutAt(Vector3D<double> from, Vector3 way)
    {
        if (!_damage.Raycast(from, way, Away, out var hit) || hit.Target != Creature) return false;
        _damage.ApplyHit(hit, DamageInput.Melee(DamageType.Blade, _rules.CutMass, _rules.CutSpeed, _rules.CutDamage, _rules.CutSharpness).WithDirection(way));
        return true;
    }

    [Event]
    public void OnPose(ref PoseEvaluationEvent ev)
    {
        if (!Active || ev.RootEntity != Creature) return;
        if (ev.Stage == PoseEvaluationStage.IkPriority && Creature.Has<FabrikChainSourceComponent>())
        {
            // While the joints bend, no foot is held on the ground.
            var chains = Creature.Get<FabrikChainSourceComponent>().Chains;
            for (int i = 0; i < chains.Count; i++) chains[i] = chains[i] with { PoseLock = _bending ? 1f : 0f };
        }
        if (ev.Stage != PoseEvaluationStage.Priority || !_bending || _damage.ProfileOf(Creature) is not { } profile) return;
        var joints = profile.Bodies.Where(b => b.Joint.Kind != RagdollJointKind.None).ToList();
        if (joints.Count == 0) return;
        float turn = _bendTime / MathF.Max(_rules.BendSeconds, 0.1f);
        var body = joints[(int)turn % joints.Count];
        if (!ev.WorkingBones.TryGetValue(body.Bone, out var sample)) return;
        sample.Rotation = Quaternion.Normalize(Quaternion.Concatenate(BendAt(body.Joint, turn % 1f), sample.Rotation));
        ev.WorkingBones[body.Bone] = sample;
    }

    /// <summary>How a joint is turned (in its bone's own frame) on its way through all it can do, from 0 to 1.</summary>
    public static Quaternion BendAt(BoneJointDefinition joint, float t)
    {
        if (joint.Kind == RagdollJointKind.Hinge)
        {
            float wave = MathF.Sin(MathF.Tau * t);
            var axis = joint.HingeAxis.LengthSquared() > 1e-6f ? Vector3.Normalize(joint.HingeAxis) : Vector3.UnitX;
            return Quaternion.CreateFromAxisAngle(axis, (wave > 0f ? wave * joint.HingeMaxDegrees : -wave * joint.HingeMinDegrees) * ToRadians);
        }
        // To the front and back, then to the sides.
        return Quaternion.CreateFromAxisAngle(t < 0.5f ? Vector3.UnitX : Vector3.UnitZ, MathF.Sin(2f * MathF.Tau * t) * joint.SwingLimitDegrees * ToRadians);
    }

    // ------------------------------------------------------------------ the panel

    private void Show(Entity root)
    {
        bool lies = Active && Creature.Has<RagdollComponent>() && Creature.Get<RagdollComponent>().Mode is RagdollMode.Limp or RagdollMode.Active;
        SetText(root, "TryButton", Active ? "Back to work" : "Try it");
        SetText(root, "BendButton", _bending ? "Stop bending" : "Bend joints");
        SetText(root, "DropButton", lies ? "Stand up" : "Drop it");
    }

    private void SetText(Entity root, string name, string text)
    {
        var widget = Proto.FindWidget(root, name);
        if (widget.IsAlive() && widget.Has<WidgetTextComponent>() && widget.Get<WidgetTextComponent>().Text != text) widget.Get<WidgetTextComponent>().Text = text;
    }
}
