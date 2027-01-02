using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Engine.Actions;
using Asswipe.Client.Systems.Maps;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Interaction;
using Asswipe.Shared.Systems.Cars;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Cars;

/// <summary>
/// Client-side 1D Alt-click-and-hold hinge rotation for vehicle/bunker hatches (<see cref="HatchComponent"/>)
/// and hinged doors (<see cref="HingedDoorComponent"/>), plus interior lock-wheel spinning and 3D hinged lid visuals.
/// </summary>
public sealed class HingeDragInputSystem : EntitySystem
{
    [Dependency] private MapBrushSystem _brushes = default!;

    private static readonly QueryDescription Hatches = new QueryDescription().WithAll<HatchComponent, TransformComponent>();
    private static readonly QueryDescription Doors = new QueryDescription().WithAll<HingedDoorComponent, TransformComponent>();

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -57;

    private Entity _actor = Entity.Null;
    private Entity _active = Entity.Null;
    private bool _isDoor;
    private bool _spinningWheel;
    /// <summary>How far the mouse pulled. A click that hardly moves opens the lid all the way.</summary>
    private float _pulled;
    private const float JustAClick = 0.03f;

    private readonly Dictionary<Entity, Entity> _lidVisuals = new();
    private readonly List<Entity> _hatchScratch = new();
    private readonly List<Entity> _stale = new();

    [Event]
    public void OnHatchAltClick(Entity<HatchComponent> ent, ref AltClickEvent ev)
    {
        if (ev.Handled) return;
        ref var hatch = ref ent.Comp;
        bool inside = HatchSystem.IsActorInside(ent.Owner, in hatch, ev.Actor);
        bool shift = Input.IsKeyDownRaw(Key.ShiftLeft) || Input.IsKeyDownRaw(Key.ShiftRight);

        // From inside: Shift+Alt-drag (or Alt-drag when locked) spins the interior lock wheel!
        bool wantsWheel = inside && hatch.HasLockWheel && hatch.OpenProgress <= 0.08f && (shift || hatch.Locked);

        if (!ev.Click)
        {
            if (wantsWheel)
            {
                ev.Handled = true;
                ev.Result = hatch.Locked ? "Alt-hold & drag: Unlock wheel" : "Shift+Alt-drag: Lock wheel";
                return;
            }
            if (hatch.Locked && !inside)
            {
                ev.Handled = true;
                ev.Result = "Hatch locked from inside (wheel dogged)";
                return;
            }
            if (!hatch.IsOpen)
            {
                ev.Handled = true;
                ev.Result = "Alt-hold & drag: Swing hatch open";
                return;
            }
            return; // Let HatchSystem handle open-hatch climb-in / turn-out hover text
        }

        if (wantsWheel)
        {
            ev.Handled = true;
            (_actor, _active, _isDoor, _spinningWheel) = (ev.Actor, ent.Owner, false, true);
            ev.Result = hatch.Locked ? "Turning interior lock wheel..." : "Dogging interior lock wheel...";
            return;
        }

        if (hatch.Locked && !inside)
        {
            ev.Handled = true;
            ev.Result = "Locked from inside!";
            return;
        }

        // Start 1D Alt-click-and-hold drag on closed hatch (or when holding Shift on open hatch)
        if (!hatch.IsOpen || shift)
        {
            ev.Handled = true;
            hatch.ManualDrag = true;
            _pulled = 0f;
            (_actor, _active, _isDoor, _spinningWheel) = (ev.Actor, ent.Owner, false, false);
            ev.Result = "Swinging hatch (drag mouse)";
        }
    }

    [Event]
    public void OnDoorAltClick(Entity<HingedDoorComponent> ent, ref AltClickEvent ev)
    {
        if (ev.Handled) return;
        ref var door = ref ent.Comp;
        ev.Handled = true;
        if (!ev.Click)
        {
            ev.Result = door.Locked ? "Door locked" : "Alt-hold & drag: Swing door";
            return;
        }
        if (door.Locked)
        {
            ev.Result = "Door is locked.";
            return;
        }
        door.ManualDrag = true;
        (_actor, _active, _isDoor, _spinningWheel) = (ev.Actor, ent.Owner, true, false);
        ev.Result = "Swinging door (drag mouse)";
    }

    public override void Update(float deltaTime)
    {
        UpdateActiveDrag(deltaTime);
        UpdateLidVisuals();
    }

    private void UpdateActiveDrag(float dt)
    {
        if (_active == Entity.Null) return;
        bool held = InputActions.IsDown(GameAction.Interact)
                    && Input.IsMouseButtonDown(MouseButton.Left)
                    && !Input.IsGameplayBlockedByUi;

        if (!held || !SkeletonHierarchy.IsAlive(_active))
        {
            if (SkeletonHierarchy.IsAlive(_active))
            {
                if (_isDoor && _active.Has<HingedDoorComponent>()) _active.Get<HingedDoorComponent>().ManualDrag = false;
                else if (!_isDoor && _active.Has<HatchComponent>())
                {
                    ref var let = ref _active.Get<HatchComponent>();
                    let.ManualDrag = false;
                    if (!_spinningWheel && _pulled < JustAClick) HatchSystem.Swing(ref let, open: !let.IsOpen);
                }
            }
            _active = _actor = Entity.Null;
            _spinningWheel = false;
            return;
        }

        Vector2 deltaPx = Input.MouseDelta;
        float drag1D = (-deltaPx.Y * 0.0045f + deltaPx.X * 0.0035f);

        if (_isDoor && _active.Has<HingedDoorComponent>())
        {
            ref var door = ref _active.Get<HingedDoorComponent>();
            HatchSystem.DragDoor(ref door, drag1D, dt);
        }
        else if (!_isDoor && _active.Has<HatchComponent>())
        {
            ref var hatch = ref _active.Get<HatchComponent>();
            if (_spinningWheel)
                HatchSystem.SpinLockWheel(ref hatch, deltaPx.X * 0.006f);
            else
            {
                _pulled += MathF.Abs(drag1D);
                HatchSystem.DragHatch(ref hatch, drag1D, dt);
            }
        }
    }

    /// <summary>Renders and pivots the 3D hinged cupola hatch lid around <see cref="HatchComponent.LidPivot"/>.</summary>
    private void UpdateLidVisuals()
    {
        _hatchScratch.Clear();
        Core.World.Query(in Hatches, (Entity e) => _hatchScratch.Add(e));

        for (int i = 0; i < _hatchScratch.Count; i++)
        {
            Entity e = _hatchScratch[i];
            // HullLidMeshSystem draws those that are stamped into a hull.
            if (!SkeletonHierarchy.IsAlive(e) || e.Has<Asswipe.Shared.Components.Craft.HullLidComponent>() || !e.Has<HatchComponent>() || !e.Has<TransformComponent>()) continue;
            ref var hatch = ref e.Get<HatchComponent>();
            ref var t = ref e.Get<TransformComponent>();

            if (!_lidVisuals.TryGetValue(e, out var lid) || !SkeletonHierarchy.IsAlive(lid))
            {
                uint mesh = _brushes.CubeMesh(new Vector4(0.22f, 0.25f, 0.18f, 1.0f));
                if (mesh == 0) continue;
                lid = SpawnEntity();
                AddComponent(lid, new TransformComponent { Scale = hatch.LidSize });
                AddComponent(lid, new RenderMeshComponent { MeshId = mesh });
                _lidVisuals[e] = lid;
            }

            Vector3 axis = hatch.HingeAxis.LengthSquared() > 1e-6f ? Vector3.Normalize(hatch.HingeAxis) : Vector3.UnitX;
            float angleRad = hatch.OpenAngleDeg * hatch.OpenProgress * (MathF.PI / 180f);
            Quaternion lidLocalRot = Quaternion.CreateFromAxisAngle(axis, -angleRad);
            Vector3 centerFromPivot = new(0f, 0f, hatch.LidSize.Z * 0.45f);
            Vector3 localPos = hatch.LidPivot + Vector3.Transform(centerFromPivot, lidLocalRot);

            ref var lt = ref lid.Get<TransformComponent>();
            lt.Position = t.Position + Vector3.Transform(localPos, t.Rotation).ToDouble();
            lt.Rotation = Quaternion.Normalize(t.Rotation * lidLocalRot);
            lt.Scale = hatch.LidSize;
            lt.WorldMatrix = lt.LocalMatrix;
        }

        // Clean up lid visuals for despawned hatches
        _stale.Clear();
        foreach (var kv in _lidVisuals)
            if (!SkeletonHierarchy.IsAlive(kv.Key) || !kv.Key.Has<HatchComponent>()) _stale.Add(kv.Key);
        foreach (var k in _stale)
        {
            if (SkeletonHierarchy.IsAlive(_lidVisuals[k])) DespawnEntity(_lidVisuals[k]);
            _lidVisuals.Remove(k);
        }
    }
}
