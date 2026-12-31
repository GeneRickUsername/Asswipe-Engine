using System.Numerics;
using Silk.NET.Input;
using Silk.NET.Maths;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Engine.Actions;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Maps;
using Asswipe.Shared.Events.Hands;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Maps;
using Asswipe.Shared.Machines;

namespace Asswipe.Client.Systems.Machines;

/// <summary>
/// The local player's mouse at a machine: moves the cursor over the panel (a small box), hovers controls, and holds,
/// drags and releases them with the attack button. Switching the active hand leaves what it holds held, until that hand is
/// active again or the player leaves.
/// </summary>
public sealed class MachineCursorSystem : EntitySystem
{
    [Dependency] private MapBrushSystem _brushes = default!;
    [Dependency] private MapSystem _maps = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -58;

    private static readonly QueryDescription Controls = new QueryDescription().WithAll<MachineControlComponent>();
    private static readonly Vector4 Idle = new(0.85f, 0.85f, 0.85f, 1f), Over = new(1f, 0.75f, 0.1f, 1f);
    private Entity _marker = Entity.Null;

    public override void Update(float deltaTime)
    {
        var player = LocalOperator.Find(Core.World);
        Entity machine = player == Entity.Null ? Entity.Null : player.Get<MachineOperatorComponent>().Machine;
        if (machine == Entity.Null || !machine.IsAlive() || !machine.Has<MachineComponent>() || !player.Has<CharacterRigComponent>())
        {
            ShowMarker(null, Idle);
            Point(Entity.Null, default);
            return;
        }

        var t = machine.Get<TransformComponent>();
        var m = machine.Get<MachineComponent>();
        ref var op = ref player.Get<MachineOperatorComponent>();
        if (op.Held != Entity.Null && !HandsSystem.Valid(op.HeldHand)) MachineCursor.ReleaseHeld(ref op);
        if (op.Away)
        {
            // Zoomed out, the mouse looks around and the hands stay on without the button, until Alt lets go (MachineLeaveSystem).
            op.Hover = Entity.Null;
            ShowMarker(null, Idle);
            Point(Entity.Null, default);
            return;
        }
        // Menus take the mouse: then the active hand lets go. Alt frees it only while no hand holds anything (AimCameraSystem).
        bool active = Input.CursorMode == EngineCursorMode.Raw && !Input.IsGameplayBlockedByUi;
        if (active) op.Cursor = MachineCursor.Move(op.Cursor, Input.MouseDelta, MachineView.Panel(in t, in m).HalfSize);
        var surface = MachineCursor.SurfacePoint(in t, in m, op.Cursor);
        op.Hover = Pick(machine, in t, player.Get<CharacterRigComponent>().MachineCameraPosition, surface);

        var touched = Point(op.Hover == Entity.Null ? machine : Entity.Null, op.Cursor);

        if (!active || !InputActions.IsDown(GameAction.Attack)) MachineCursor.Release(ref op);
        else if (InputActions.IsPressed(GameAction.Attack) && op.Hover != Entity.Null)
            MachineCursor.Begin(ref op, op.Hover, ref op.Hover.Get<MachineControlComponent>(), in t, in m);
        else if (InputActions.IsPressed(GameAction.Attack) && touched is var (screen, row)) screen.Press(row);

        if (op.Grab != Entity.Null && op.Grab.IsAlive())
        {
            ref var ctrl = ref op.Grab.Get<MachineControlComponent>();
            MachineCursor.Drag(ref op, ref ctrl, in t, in m);
            if (ctrl.Kind == ControlKind.Joystick)
            {
                float twist = Input.ScrollDelta.Y * 8f;
                if (Input.IsKeyDownRaw(Key.Q)) twist += 90f * deltaTime;
                if (Input.IsKeyDownRaw(Key.E)) twist -= 90f * deltaTime;
                if (MathF.Abs(twist) > 1e-4f) MachineCursor.Twist(ref ctrl, twist);
            }
        }

        ShowMarker(surface, op.Hover != Entity.Null || op.Grab != Entity.Null ? Over : Idle);
    }

    [Event]
    public void OnHandSwitched(Entity<MachineOperatorComponent> ent, ref ActiveHandChangedEvent ev)
    {
        ref var op = ref ent.Owner.Get<MachineOperatorComponent>();
        if (!op.Machine.IsAlive() || !op.Machine.Has<MachineComponent>()) return;
        MachineCursor.SwitchHand(ref op, ev.Previous, ev.Current, in op.Machine.Get<TransformComponent>(), in op.Machine.Get<MachineComponent>());
    }

    private static readonly QueryDescription Screens = new QueryDescription().WithAll<PageScreenComponent, MachineIndicatorComponent>();

    /// <summary>The touch screen of a machine the cursor is on, and which of its rows. That row lights up, and no other.</summary>
    private (PageScreenComponent Screen, int Row)? Point(Entity machine, Vector2 cursor)
    {
        (PageScreenComponent, int)? found = null;
        Core.World.Query(in Screens, (ref PageScreenComponent screen, ref MachineIndicatorComponent on) =>
        {
            screen.Pointed = -1;
            if (machine == Entity.Null || on.Machine != machine) return;
            var at = cursor - MachineCursor.PanelPoint(machine.Get<TransformComponent>(), machine.Get<MachineComponent>(), on.Pivot);
            if (MathF.Abs(at.X) > screen.Size.X / 2f || MathF.Abs(at.Y) >= screen.Size.Y / 2f) return;
            screen.Pointed = (int)((0.5f - at.Y / screen.Size.Y) * screen.Rows);
            found = (screen, screen.Pointed);
        });
        return found;
    }

    private Entity Pick(Entity machine, in TransformComponent t, Vector3D<double> eye, Vector3D<double> surface)
    {
        var transform = t;
        Entity found = Entity.Null;
        float best = float.PositiveInfinity;
        Core.World.Query(in Controls, (Entity e) =>
        {
            var c = e.Get<MachineControlComponent>();
            if (c.Machine != machine) return;
            var grip = MachineControlGeometry.ToWorld(in transform, MachineControlGeometry.LocalHandle(in c, c.Value));
            float miss = MachineCursor.Miss(eye, surface, grip, c.Radius);
            if (miss < best) { best = miss; found = e; }
        });
        return found;
    }

    private void ShowMarker(Vector3D<double>? at, Vector4 color)
    {
        if (at == null && !SkeletonHierarchy.IsAlive(_marker)) return;
        uint mesh = _brushes.CubeMesh(color);
        if (mesh == 0) return;
        if (!SkeletonHierarchy.IsAlive(_marker))
        {
            _marker = SpawnEntity();
            AddComponent(_marker, new TransformComponent { Scale = Vector3.Zero });
            AddComponent(_marker, new RenderMeshComponent { MeshId = mesh });
            _maps.Adopt(_marker);
        }
        else _marker.Get<RenderMeshComponent>().MeshId = mesh;
        ref var mt = ref _marker.Get<TransformComponent>();
        if (at is { } p) mt.Position = p;
        mt.Scale = at == null ? Vector3.Zero : new Vector3(0.014f);
        mt.WorldMatrix = mt.LocalMatrix;
    }
}
