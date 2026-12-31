using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Audio.Synth;
using Asswipe.Client.Systems.Audio;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Data.Spills;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Audio;
using Asswipe.Shared.Systems.Cars;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Cars;

/// <summary>
/// What is heard of a car but its engine: wheels that roll and slide on whatever is under them, brakes, and springs. The wheels are where
/// <see cref="CarWheelViewSystem"/> draws them. PostPhysics / 49: before SoundSystem.
/// </summary>
public sealed class CarWheelSoundSystem : EntitySystem
{
    [Dependency] private SoundSystem _sound = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private CarTankSystem _tanks = default!;
    [Dependency] private CarWheelViewSystem _wheels = default!;
    [Dependency] private AcousticSurfaceSystem _surfaces = default!;

    private static readonly QueryDescription Cars = new QueryDescription().WithAll<CarComponent, ShipComponent, SpaceComponent>();

    /// <summary>What is heard of one car.</summary>
    public sealed class Noise
    {
        public GoingSound Roll { get; } = new();
        public GoingSound Skid { get; } = new();
        public GoingSound Brake { get; } = new();
        public GoingSound Squeal { get; } = new();
        /// <summary>Times its springs were heard.</summary>
        public int Thuds { get; internal set; }
        public int Stops { get; internal set; }
        public int Creaks { get; internal set; }
        internal readonly Dictionary<SpillCell, SpringStroke> Springs = new();
        internal float Looked = float.MaxValue;
        internal AcousticMaterialPrototype? On;
        internal bool Here;
    }

    private readonly Dictionary<Entity, Noise> _noises = new();
    private readonly List<Entity> _cars = [];
    private readonly List<CarWheelViewSystem.Stand> _stands = [];
    private CarSoundsPrototype? _rules;

    public CarSoundsPrototype Rules => _rules ??= Proto.TryIndex<CarSoundsPrototype>(CarSoundsPrototype.DefaultId) ?? new CarSoundsPrototype();

    /// <summary>The cars near enough to be heard.</summary>
    public IReadOnlyDictionary<Entity, Noise> Noises => _noises;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 49;

    public override void Update(float deltaTime)
    {
        _cars.Clear();
        Core.World.Query(in Cars, (Entity e) => _cars.Add(e));
        foreach (var noise in _noises.Values) noise.Here = false;
        int here = _spaces.SlotAt(_sound.Listener);
        foreach (var e in _cars) Hear(e, here, deltaTime);
        foreach (var (e, noise) in _noises)
        {
            if (noise.Here) continue;
            foreach (var going in new[] { noise.Roll, noise.Skid, noise.Brake, noise.Squeal }) going.End(_sound);
            _noises.Remove(e);
        }
    }

    private void Hear(Entity e, int here, float dt)
    {
        var (car, rules) = (e.Get<CarComponent>(), Rules);
        int slot = e.Get<SpaceComponent>().Slot;
        if (!_ships.Between(slot, here, out var pose) || (pose.Of(_spaces.Map.Middle(slot)) - _sound.Listener).Length > rules.Reach) return;
        _stands.Clear();
        _stands.AddRange(_wheels.StandsOf(car.Grid));
        if (_stands.Count == 0) return;
        if (!_noises.TryGetValue(e, out var noise)) _noises[e] = noise = new Noise();
        noise.Here = true;
        bool aboard = here == slot;
        Spring(noise, pose, aboard, dt);

        // All that stand on something are heard as one, in the middle between them.
        var (at, touching) = (default(Vector3D<double>), 0);
        foreach (var stand in _stands)
        {
            if (stand.On == null) continue;
            at += stand.At;
            touching++;
        }
        float speed = (float)e.Get<ShipComponent>().Motion.Velocity.Length, grounded = (float)touching / _stands.Count;
        at = pose.Of(touching > 0 ? at / touching : _spaces.Map.Middle(slot));
        noise.Looked += dt;
        if (touching > 0 && noise.Looked >= rules.Looks) (noise.Looked, noise.On) = (0f, Under());

        // Brakes hold the wheels, and work in the air too, but there is nothing to hear them by.
        float rolls = MathF.Abs(car.Speed), slides = car.Slip * grounded;
        Go(noise.Roll, noise.On?.Roll ?? default, rules.Roll, rules.RollLevel(rolls) * MathF.Sqrt(grounded), float.Lerp(rules.RollSlow, rules.RollFast, CarSoundsPrototype.Share(rolls, rules.RollFull)));
        Go(noise.Skid, noise.On?.Skid ?? default, rules.Skid, rules.SkidLevel(slides, speed), float.Lerp(rules.SkidSlow, rules.SkidFast, CarSoundsPrototype.Share(speed, rules.SkidFull)));
        Go(noise.Brake, default, rules.Brake, rules.BrakeLevel(car.Brake, rolls) * grounded, float.Lerp(rules.RollSlow, rules.RollFast, CarSoundsPrototype.Share(rolls, rules.BrakeFull)));
        Go(noise.Squeal, default, rules.Squeal, rules.SquealLevel(car.Brake, rolls) * grounded, 1f);

        void Go(GoingSound going, ProtoId<SoundPrototype> own, ProtoId<SoundPrototype> otherwise, float level, float rate) =>
            going.Go(_sound, Proto, own.IsValid ? own : otherwise, at, level, rate, rules.Swells, dt, aboard);
    }

    /// <summary>What most of its wheels are on.</summary>
    private AcousticMaterialPrototype Under() => _stands.Where(s => s.On != null).Select(s =>
    {
        var hit = s.On!.Value;
        return _surfaces.Underfoot(!SkeletonHierarchy.IsAlive(hit.Surface), s.Eye + (s.Down * hit.Distance).ToDouble(), hit.Normal, _surfaces.MaterialOf(hit.Surface));
    }).GroupBy(m => m.ID).MaxBy(g => g.Count())!.First();

    private void Spring(Noise noise, in SpacePose pose, bool aboard, float dt)
    {
        var (rules, car) = (Rules, _tanks.Rules);
        foreach (var stand in _stands)
        {
            var spring = noise.Springs.GetValueOrDefault(stand.Cell);
            var heard = spring.Step(rules, stand.Drop, stand.Sprung ? car.SprungDrop - car.SprungTravel : car.RigidDrop - car.RigidTravel, dt);
            noise.Springs[stand.Cell] = spring;
            if (heard == default) continue;
            var at = pose.Of(stand.At);
            if (heard.Thud > 0f) { noise.Thuds++; _sound.PlayAt(at, rules.Thud, heard.Thud, throughSolid: aboard); }
            if (heard.Stop > 0f) { noise.Stops++; _sound.PlayAt(at, rules.Stop, heard.Stop, throughSolid: aboard); }
            // Without a spring there is nothing to creak.
            if (heard.Creak > 0f && stand.Sprung) { noise.Creaks++; _sound.PlayAt(at, rules.Creak, heard.Creak, throughSolid: aboard); }
        }
    }
}
