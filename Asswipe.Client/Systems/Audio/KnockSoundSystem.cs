using System.Numerics;
using Asswipe.Client.Audio;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Physics;
using Asswipe.Shared.Prototypes.Audio;
using Asswipe.Shared.Systems.Items;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Audio;

/// <summary>
/// Loose things that hit something, dropped items that land and thrown weapons that miss: both materials are heard, the softer
/// one damping the other (<see cref="AcousticMaterialPrototype.Softness"/>).
///
/// PostPhysics / 49: after LooseImpactSystem found the hits, before SoundSystem.
/// </summary>
public sealed class KnockSoundSystem : EntitySystem
{
    [Dependency] private SoundSystem _sound = default!;
    [Dependency] private AcousticSurfaceSystem _surfaces = default!;
    [Dependency] private ImpactRulesSystem _impacts = default!;
    [Dependency] private WeightSystem _weights = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 49;

    /// <summary>How far (m) either side of a hit what was hit is looked for.</summary>
    private const float Probe = 0.25f;
    /// <summary>The most knocks <see cref="Recent"/> keeps.</summary>
    private const int Remembered = 64;

    private readonly List<Knock> _new = [];
    private KnockLimiter? _limiter;

    /// <summary>The last knocks that were let through (tests).</summary>
    public readonly List<Knock> Recent = [];

    public override void Update(float deltaTime)
    {
        _limiter ??= new KnockLimiter(_impacts.Rules);
        _limiter.Pass(deltaTime);
        if (_new.Count == 0) return;
        foreach (var knock in _limiter.Take(_new, _sound.Listener))
        {
            if (Recent.Count >= Remembered) Recent.RemoveAt(0);
            Recent.Add(knock);
            _sound.PlayAt(knock.Point, knock.Thing.Knock, knock.Volume * (1f - knock.Against.Softness), knock.Pitch);
            // The same two materials would only be the same sound twice.
            if (knock.Against != knock.Thing) _sound.PlayAt(knock.Point, knock.Against.Knock, knock.Volume * (1f - knock.Thing.Softness), knock.Pitch);
        }
    }

    [Event]
    public void OnImpact(Entity thing, ref ObjectImpactEvent ev)
    {
        var rules = _impacts.Rules;
        var against = ev.Against switch
        {
            ImpactAgainst.Object => _surfaces.MaterialOf(ev.Other, rules.DefaultObject),
            ImpactAgainst.Body => _surfaces.MaterialOf(Entity.Null, rules.Body),
            _ => Under(ev.Point, ev.Normal),
        };
        Add(ev.Point, ev.Speed, ev.Mass, _surfaces.MaterialOf(thing, rules.DefaultObject), against);
    }

    [Event]
    public void OnLanded(Entity item, ref ItemLandedEvent ev)
    {
        var at = SoundSystem.PositionOf(item);
        Add(at, ev.Speed, _weights.Of(item), _surfaces.MaterialOf(item, _impacts.Rules.DefaultObject), Under(at, ev.Up));
    }

    [Event]
    public void OnThrown(ref ThrownStruckWorldEvent ev) =>
        Add(ev.Point, ev.Speed, ev.Mass, _surfaces.MaterialOf(Entity.Null, _impacts.Rules.DefaultObject), Under(ev.Point, ev.Normal));

    private AcousticMaterialPrototype Under(in Vector3D<double> point, Vector3 normal) =>
        _surfaces.Trace(point + (normal * Probe).ToDouble(), -normal, Probe * 2f, out var hit) ? hit.Material : _surfaces.MaterialOf(Entity.Null);

    private void Add(in Vector3D<double> point, float speed, float mass, AcousticMaterialPrototype thing, AcousticMaterialPrototype against) =>
        _new.Add(new Knock(point, _impacts.Rules.Volume(speed, mass), _impacts.Rules.Pitch(mass), thing, against));
}
