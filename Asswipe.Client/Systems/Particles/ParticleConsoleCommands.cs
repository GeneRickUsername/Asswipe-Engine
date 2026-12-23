using Silk.NET.Maths;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Components.Graphics;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.Particles;

/// <summary>
/// <c>particles rain [on|off] [rate]</c>, <c>particles blood &lt;entity|player|rig&gt; [amount]</c>,
/// <c>particles bloodonhit [on|off]</c>, <c>particles clear</c>, <c>particles</c> (status).
/// </summary>
public sealed class ParticleConsoleCommands : EntitySystem
{
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private CombatConsoleCommands _combat = default!;
    [Dependency] private ParticleSystem _particles = default!;

    private Entity _rain = Entity.Null;

    public override void RegisterSystem()
    {
        _console.Commands.Register("particles", "particles [rain [on|off] [rate]|blood <who> [amount]|bloodonhit [on|off]|clear]",
            "Rain around the camera, a blood spray on a character, or the particle count.", Particles);
    }

    /// <summary>Turns camera-following rain on (rate in drops per second) or off.</summary>
    public void SetRain(bool on, float rate = 3000f)
    {
        if (on)
        {
            if (!SkeletonHierarchy.IsAlive(_rain))
            {
                _rain = SpawnEntity();
                AddComponent(_rain, new TransformComponent { Scale = Vector3.One });
                AddComponent(_rain, new ParticleEmitterComponent
                {
                    Kind = ParticleEmitterKind.Rain,
                    FollowCamera = true,
                    AreaHalfExtents = new Vector2(14f, 14f),
                    Height = 12f,
                    Speed = 9f,
                    Wind = new Vector3(0.8f, 0f, 0.3f),
                });
            }
            ref var emitter = ref _rain.Get<ParticleEmitterComponent>();
            emitter.Enabled = true;
            emitter.Rate = rate;
        }
        else if (SkeletonHierarchy.IsAlive(_rain))
        {
            _rain.Get<ParticleEmitterComponent>().Enabled = false;
        }
    }

    private void Particles(ConsoleContext ctx)
    {
        string verb = ctx.Args.Length > 0 ? ctx.Args[0].ToLowerInvariant() : "status";
        switch (verb)
        {
            case "rain":
                bool on = ctx.Args.Length < 2 || ctx.Args[1].ToLowerInvariant() != "off";
                float rate = CombatConsoleCommands.ParseFloat(ctx, ctx.Args.Length > 1 && !float.TryParse(ctx.Args[1], out _) ? 2 : 1, 3000f);
                SetRain(on, rate);
                ctx.Success(on ? $"Rain on, {rate:0} drops/s." : "Rain off.");
                return;
            case "blood":
                if (!_combat.TryGetTarget(ctx, 1, out var target)) return;
                float amount = CombatConsoleCommands.ParseFloat(ctx, 2, 20f);
                var at = target.Get<TransformComponent>().WorldMatrix.GetTranslation() + new Vector3D<double>(0, 1.3, 0);
                _particles.EmitBlood(at, new Vector3(0f, 0.2f, 1f), amount);
                ctx.Success($"Blood ({amount:0}) from #{target.Id}.");
                return;
            case "bloodonhit":
                _particles.BloodOnHit = ctx.Args.Length < 2 || ctx.Args[1].ToLowerInvariant() != "off";
                ctx.Success($"Blood on hit {(_particles.BloodOnHit ? "on" : "off")}.");
                return;
            case "clear":
                _particles.Clear();
                ctx.Success("Particles cleared.");
                return;
            default:
                ctx.Print($"{_particles.Count} particles ({_particles.CountOf(rain: true)} rain, {_particles.CountOf(rain: false)} blood).");
                return;
        }
    }

    public override void Update(float deltaTime) { }
}
