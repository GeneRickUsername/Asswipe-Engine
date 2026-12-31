using Asswipe.Engine.Extensions;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Audio;
using Asswipe.Shared.YAML;

namespace Asswipe.Client.Systems.Audio;

/// <summary>
/// Steps and landings, on the ground or running on a wall, sounding like whatever is underfoot. A foot lands each time the walk cycle passes 0 or a half, which
/// is where ProceduralLocomotionSystem plants them. PostPhysics / 49: once this frame's stride is known, before SoundSystem.
/// </summary>
public sealed class FootstepSoundSystem : EntitySystem
{
    [Dependency] private SoundSystem _sound = default!;
    [Dependency] private WaterSoundSystem _water = default!;
    [Dependency] private SoundCueSystem _cues = default!;
    [Dependency] private AcousticSurfaceSystem _surfaces = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 49;

    /// <summary>How far above and below the feet (m) the ground is looked for.</summary>
    private const float ProbeUp = 0.3f, ProbeLength = 0.7f;

    private struct Stride
    {
        public float Phase, Fall;
        public bool Grounded, OnWall;
    }

    private static readonly QueryDescription Walkers = new QueryDescription().WithAll<ProceduralLocomotionComponent, CombatMovementComponent, TransformComponent>();
    private readonly Dictionary<Entity, Stride> _strides = new();
    private readonly List<(Entity Walker, float Volume, bool Landed, Vector3 Wall)> _steps = new();

    /// <summary>Steps heard since the start on a wall (tests).</summary>
    public int WallSteps { get; private set; }

    /// <summary>Height above the feet (m) a wall is looked for from, and how far.</summary>
    private const float WallProbeHeight = 0.8f, WallProbeLength = 1.5f;

    public override void Update(float deltaTime)
    {
        var cues = _cues.Cues;
        _steps.Clear();
        var ear = _sound.Listener;
        bool crowd = _strides.Count > 40;
        double audibleDistSq = crowd ? 16.0 * 16.0 : 45.0 * 45.0;
        Core.World.Query(in Walkers, (Entity e, ref ProceduralLocomotionComponent loco, ref CombatMovementComponent move, ref TransformComponent t) =>
        {
            // Skip distant inaudible walkers before stepping stride tracking / world surface raycasts.
            if ((t.Position - ear).LengthSquared > audibleDistSq) return;
            Vector3 up = Vector3.Transform(Vector3.UnitY, t.Rotation);
            bool onWall = move.Mode == MovementMode.WallRun;
            var now = new Stride { Phase = loco.CurrentPhase, Grounded = move.Grounded, OnWall = onWall, Fall = -Vector3.Dot(move.Velocity, up) };
            bool known = _strides.TryGetValue(e, out var last);
            _strides[e] = now;
            if (!known || move.Mode == MovementMode.Disabled) return;
            bool footDown = (int)(last.Phase * 2f) != (int)(now.Phase * 2f);
            if (onWall)
            {
                // The first foot lands as the run starts; after that they land with the run cycle, as on the ground.
                if (!last.OnWall || footDown)
                    _steps.Add((e, SoundCueSystem.VolumeOf(move.Velocity.Length(), cues.StepFullSpeed, cues.StepMinVolume), false, move.WallNormal));
                return;
            }
            if (!now.Grounded) return;

            if (!last.Grounded)
            {
                if (last.Fall >= cues.LandMinSpeed)
                    _steps.Add((e, SoundCueSystem.VolumeOf(last.Fall, cues.LandFullSpeed, cues.StepMinVolume), true, default));
            }
            else if (loco.MoveSpeed >= cues.StepMinSpeed && footDown)
            {
                float sneak = 1f + (cues.SneakVolume - 1f) * Math.Clamp(loco.Sneak, 0f, 1f);
                _steps.Add((e, SoundCueSystem.VolumeOf(loco.MoveSpeed, cues.StepFullSpeed, cues.StepMinVolume) * sneak, false, default));
            }
        });

        int maxStepsPerFrame = crowd ? 3 : 8;
        int traced = 0;
        foreach (var (walker, volume, landed, wall) in _steps)
        {
            if (++traced > maxStepsPerFrame && !landed) break;
            ProtoId<SoundPrototype> step = cues.Footstep;
            var t = walker.Get<TransformComponent>();
            Vector3 up = Vector3.Transform(Vector3.UnitY, t.Rotation);
            bool onWall = wall != default;
            Vector3 into = onWall ? -wall : -up;
            var from = SoundSystem.PositionOf(walker) + (up * (onWall ? WallProbeHeight : ProbeUp)).ToDouble();
            if (_surfaces.Trace(from, into, onWall ? WallProbeLength : ProbeLength, out var ground)
                && _surfaces.Underfoot(ground.Surface < 0, from + (into * ground.Distance).ToDouble(), ground.Normal, ground.Material).Footstep is { IsValid: true } own) step = own;
            if (!onWall && _water.StepAt(t.Position) is { } wades) step = wades;
            if (onWall) WallSteps++;
            _sound.PlayAt(t.Position, step, volume);
            if (landed) _sound.PlayAt(t.Position, cues.Land, volume);
        }
    }

    [Event]
    public void OnDeleted(ref EntityBeforeDeletedEvent ev) => _strides.Remove(ev.Entity);
}
