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
/// Steps and landings, sounding like whatever is underfoot. A foot lands each time the walk cycle passes 0 or a half, which
/// is where ProceduralLocomotionSystem plants them. PostPhysics / 49: once this frame's stride is known, before SoundSystem.
/// </summary>
public sealed class FootstepSoundSystem : EntitySystem
{
    [Dependency] private SoundSystem _sound = default!;
    [Dependency] private SoundCueSystem _cues = default!;
    [Dependency] private AcousticSurfaceSystem _surfaces = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 49;

    /// <summary>How far above and below the feet (m) the ground is looked for.</summary>
    private const float ProbeUp = 0.3f, ProbeLength = 0.7f;

    private struct Stride
    {
        public float Phase, Fall;
        public bool Grounded;
    }

    private static readonly QueryDescription Walkers = new QueryDescription().WithAll<ProceduralLocomotionComponent, CombatMovementComponent, TransformComponent>();
    private readonly Dictionary<Entity, Stride> _strides = new();
    private readonly List<(Entity Walker, float Volume, bool Landed)> _steps = new();

    public override void Update(float deltaTime)
    {
        var cues = _cues.Cues;
        _steps.Clear();
        Core.World.Query(in Walkers, (Entity e, ref ProceduralLocomotionComponent loco, ref CombatMovementComponent move, ref TransformComponent t) =>
        {
            Vector3 up = Vector3.Transform(Vector3.UnitY, t.Rotation);
            var now = new Stride { Phase = loco.CurrentPhase, Grounded = move.Grounded, Fall = -Vector3.Dot(move.Velocity, up) };
            bool known = _strides.TryGetValue(e, out var last);
            _strides[e] = now;
            if (!known || !now.Grounded || move.Mode == MovementMode.Disabled) return;

            if (!last.Grounded)
            {
                if (last.Fall >= cues.LandMinSpeed)
                    _steps.Add((e, SoundCueSystem.VolumeOf(last.Fall, cues.LandFullSpeed, cues.StepMinVolume), true));
            }
            else if (loco.MoveSpeed >= cues.StepMinSpeed && (int)(last.Phase * 2f) != (int)(now.Phase * 2f))
            {
                float sneak = 1f + (cues.SneakVolume - 1f) * Math.Clamp(loco.Sneak, 0f, 1f);
                _steps.Add((e, SoundCueSystem.VolumeOf(loco.MoveSpeed, cues.StepFullSpeed, cues.StepMinVolume) * sneak, false));
            }
        });

        foreach (var (walker, volume, landed) in _steps)
        {
            ProtoId<SoundPrototype> step = cues.Footstep;
            var t = walker.Get<TransformComponent>();
            Vector3 up = Vector3.Transform(Vector3.UnitY, t.Rotation), feet = SoundSystem.PositionOf(walker);
            if (_surfaces.Trace(feet + up * ProbeUp, -up, ProbeLength, out var ground) && ground.Material.Footstep.IsValid) step = ground.Material.Footstep;
            _sound.PlayAt(t.Position, step, volume);
            if (landed) _sound.PlayAt(t.Position, cues.Land, volume);
        }
    }

    [Event]
    public void OnDeleted(ref EntityBeforeDeletedEvent ev) => _strides.Remove(ev.Entity);
}
