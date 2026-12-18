using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Particles;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Body;

namespace Asswipe.Client.Systems.Body;

/// <summary>
/// Shows what a body spills (<see cref="FluidSpillEvent"/>: the liver putting the toxins it filtered out of the blood out of
/// the body, until the urinary system takes them). It goes through the same particles and puddles as blood
/// (<see cref="ParticleSystem.EmitBlood"/>), but with the fluid's own colour, and it pools as that fluid, so the puddle
/// takes the fluid's density and film thickness.
/// </summary>
public sealed class FluidSpillSystem : EntitySystem
{
    [Dependency] private BodySystem _body = default!;
    [Dependency] private ParticleSystem _particles = default!;

    /// <summary>Spills shown so far, and the litres and last fluid (tests).</summary>
    public int Spills { get; private set; }
    public float SpilledLitres { get; private set; }
    public string LastFluid { get; private set; } = string.Empty;

    [Event]
    public void OnSpill(ref FluidSpillEvent ev)
    {
        if (ev.Litres <= 0f) return;
        Spills++;
        SpilledLitres += ev.Litres;
        LastFluid = ev.Fluid;
        if (!SkeletonHierarchy.IsAlive(ev.Organ)) return;
        // From where the organ is now (it follows its bone through animation and ragdoll), shot out of the body: out through
        // the front and a little up, in the organ's own frame, so a ragdolled body spills from where its liver has gone.
        var point = _body.OrganWorldCenter(ev.Organ, out var rotation).ToFloat();
        var outward = Vector3.Normalize(Vector3.Transform(new Vector3(0.25f, 0.2f, 1f), rotation));
        _particles.EmitBlood(point, outward, MathF.Max(8f, ev.Litres * 600f), 2.6f, ev.Litres, ev.Fluid);
    }
}
