using System.Numerics;
using Asswipe.Client.Systems.Particles;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Body;

namespace Asswipe.Client.Systems.Body;

/// <summary>
/// Shows external body fluid spills (<see cref="FluidSpillEvent"/>) in <see cref="ExecutionPhase.PostPhysics"/>
/// after animation and ragdoll writeback have finalized bone matrices, so particles always emit from the live organ
/// position instead of floating behind a moving or ragdolled character.
/// </summary>
public sealed class FluidSpillSystem : EntitySystem
{
    [Dependency] private BodySystem _body = default!;
    [Dependency] private ParticleSystem _particles = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 20; // after RagdollPoseWriteback (10)

    private readonly List<FluidSpillEvent> _queued = new();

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
        _queued.Add(ev);
    }

    public override void Update(float deltaTime)
    {
        if (_queued.Count == 0) return;
        for (int i = 0; i < _queued.Count; i++)
        {
            var ev = _queued[i];
            if (!SkeletonHierarchy.IsAlive(ev.Organ)) continue;
            var point = _body.OrganWorldCenter(ev.Organ, out var rotation);
            var outward = Vector3.Normalize(Vector3.Transform(new Vector3(0.25f, 0.2f, 1f), rotation));
            _particles.EmitBlood(point, outward, MathF.Max(8f, ev.Litres * 600f), 1.6f, ev.Litres, ev.Fluid, ev.Owner);
        }
        _queued.Clear();
    }
}
