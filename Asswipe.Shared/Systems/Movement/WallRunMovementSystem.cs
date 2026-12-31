using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Silk.NET.Maths;
using Asswipe.Shared.Movement;

namespace Asswipe.Shared.Systems.Movement;

/// <summary>
/// Wall runs: finding a wall to run on (<see cref="TryWallRunStart"/>), starting the run (<see cref="StartWallRun"/>) and the
/// state around it (the cooldown after a run ends, the window a jump keeps open so a body that reaches the wall a moment later
/// still runs it, and the wall a run just ended on). CombatMovementSystem steps the run itself each frame. The feel is on
/// <see cref="CombatMovementComponent"/>; the probe values and timings are in <see cref="WallRunMoveConfigComponent"/>.
/// </summary>
public sealed class WallRunMovementSystem : EntitySystem
{
    [Dependency] private CombatMovementSystem _move = default!;

    private readonly Dictionary<Entity, float> _wallCooldowns = new();
    /// <summary>Time left on a jump's wall window: a jump pressed short of a wall still runs on it once the body reaches it.</summary>
    private readonly Dictionary<Entity, float> _wallJumpWindow = new();
    /// <summary>The wall a run just ended on (its normal): it is not caught again until the feet touch the ground, so a
    /// run that ends does not re-start on the same wall a moment later (the stop-start "jank").</summary>
    private readonly Dictionary<Entity, Vector3> _spentWall = new();

    public static WallRunMoveConfigComponent Config(Entity e) =>
        SkeletonHierarchy.IsAlive(e) && e.Has<WallRunMoveConfigComponent>() ? e.Get<WallRunMoveConfigComponent>() : new WallRunMoveConfigComponent();

    /// <summary>Whether the wall just ended on is this one (its normal lines up).</summary>
    public bool Spent(Entity entity, Vector3 normal) =>
        _spentWall.TryGetValue(entity, out var spent) && Vector3.Dot(spent, normal) > Config(entity).SpentDot;

    /// <summary>A run ended on the wall with this normal: no new run on it until the feet touch the ground, and a short cooldown.</summary>
    public void EndRun(Entity entity, Vector3 normal)
    {
        _spentWall[entity] = normal;
        _wallCooldowns[entity] = Config(entity).Cooldown;
    }

    public void ClearSpent(Entity entity) => _spentWall.Remove(entity);

    /// <summary>Whether a run ended too recently to start another.</summary>
    public bool OnCooldown(Entity entity) => _wallCooldowns.GetValueOrDefault(entity) > 0f;

    public void OpenJumpWindow(Entity entity) => _wallJumpWindow[entity] = Config(entity).JumpWindow;
    public bool HasJumpWindow(Entity entity) => _wallJumpWindow.ContainsKey(entity);
    public void CloseJumpWindow(Entity entity) => _wallJumpWindow.Remove(entity);

    /// <summary>Counts the cooldown and the jump window down.</summary>
    public void TickTimers(Entity entity, float dt)
    {
        if (_wallCooldowns.TryGetValue(entity, out float wc)) _wallCooldowns[entity] = wc - dt;
        if (_wallJumpWindow.TryGetValue(entity, out float wjw)) { if (wjw - dt <= 0f) _wallJumpWindow.Remove(entity); else _wallJumpWindow[entity] = wjw - dt; }
    }

    /// <summary>
    /// A jump press next to a wall the body runs or pushes toward (the keys, else the facing), within ~70 degrees of
    /// head-on, fast enough. The speed into the wall counts what the keys ask for as well as the velocity: pressed up
    /// against a wall the collision has already taken the velocity into it away, and running straight up must still work.
    /// </summary>
    public bool TryWallRunStart(Entity entity, Vector3D<double> chest, Vector3 wish, Vector3 forward, Vector3 hVel, in MovementIntent intent,
                                 in CombatMovementComponent move, float speed, out WorldHit wall, out float into)
    {
        into = 0f;
        var cfg = Config(entity);
        Vector3 up = CombatMovementSystem.UpOf(entity);
        Vector3 seek = wish.LengthSquared() > 0.01f ? Vector3.Normalize(wish) : forward;
        float reach = _move.BodyRadius + cfg.ReachPastBody; // a jump a step short of the wall still reaches it (measured square to the face)
        if (!_move.TryWall(chest, seek, up, out wall, reach * cfg.SeekReachScale) && !_move.TryWall(chest, forward, up, out wall, reach * cfg.SeekReachScale)) return false;
        if (wall.Distance * MathF.Max(Vector3.Dot(seek, -wall.Normal), Vector3.Dot(forward, -wall.Normal)) > reach) return false;
        Vector3 n = wall.Normal;
        float facing = MathF.Max(Vector3.Dot(seek, -n), Vector3.Dot(forward, -n));
        if (facing < cfg.MinFacing) return false;
        float push = Math.Clamp(intent.Move.Length(), 0f, 1f) * speed * MathF.Max(0f, Vector3.Dot(seek, -n));
        into = MathF.Max(MathF.Max(0f, Vector3.Dot(hVel, -n)), push);
        Vector3 tangent = hVel - n * Vector3.Dot(hVel, n);
        float approach = MathF.Max(hVel.Length(), push);
        if (approach < cfg.MinApproach) return false; // a walk counts: a jump while walking into a wall still scrambles up it
        // Glancing runs need some speed along the wall; head-on ones some speed into it.
        return into > cfg.MinIntoSpeed || tangent.Length() >= move.WallRunMinSpeed;
    }

    /// <summary>
    /// Starts a wall run. Speed into the wall turns into speed up it (<see cref="CombatMovementComponent.WallRunRedirect"/>);
    /// the speed along it is kept. Head-on goes straight up, a glancing run goes along it, anything between goes diagonally.
    /// </summary>
    public void StartWallRun(Entity entity, ref CombatMovementComponent move, Vector3 normal, float into, ref Vector3 hVel, ref float vUp)
    {
        var cfg = Config(entity);
        move.Mode = MovementMode.WallRun;
        move.WallNormal = normal;
        move.WallRunTime = 0f;
        move.WallRunTravel = 0f;
        move.WallHold = 1f;
        Vector3 tangent = hVel - normal * Vector3.Dot(hVel, normal);
        float upFromRun = MathF.Min(into * move.WallRunRedirect, move.WallClimbSpeed);
        vUp = MathF.Max(Math.Clamp(vUp, cfg.MinKickUp, cfg.MaxKickUp), upFromRun); // at least a little lift, like a kick off the wall
        float along = tangent.Length();
        if (along > into && along > cfg.MinSideRun && along < move.RunSpeed) tangent = tangent / along * move.RunSpeed; // a side run keeps its pace
        hVel = tangent;
        move.WallIsFront = false;
        UpdateWallDirection(ref move, tangent, vUp);
        _move.SetLeftLane(entity, !move.InFreeZone);
    }

    /// <summary>The run's direction in the wall plane: <see cref="CombatMovementComponent.WallVertical"/> and, past about
    /// 55 degrees up (with hysteresis), facing the wall.</summary>
    public static void UpdateWallDirection(ref CombatMovementComponent move, Vector3 tangent, float vUp)
    {
        float along = tangent.Length();
        float k = MathF.Atan2(MathF.Max(0f, vUp), along) / (MathF.PI * 0.5f);
        move.WallVertical = Math.Clamp(k, 0f, 1f);
        if (move.WallIsFront) move.WallIsFront = along < 2.5f; // stays facing the wall until it really runs sideways
        else move.WallIsFront = k > 0.6f && along < 2f;
    }
}
