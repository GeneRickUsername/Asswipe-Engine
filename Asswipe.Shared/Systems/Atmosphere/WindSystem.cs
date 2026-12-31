using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.Atmosphere;
using Asswipe.Shared.Components.Wormholes;
using Asswipe.Shared.Data.Atmosphere;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Atmosphere;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Systems.Wormholes;

namespace Asswipe.Shared.Systems.Atmosphere;

/// <summary>
/// Turns wormhole mouth drafts and venting openings into a physical <see cref="WindField"/> pushing loose objects &amp; characters.
/// </summary>
public sealed class WindSystem : EntitySystem
{
    [Dependency] private WormholeAirSystem _mouths = default!;
    [Dependency] private GravitySystem _gravity = default!;

    private static readonly QueryDescription Blowing = new QueryDescription().WithAll<WindComponent>();

    private readonly Dictionary<Entity, List<WindSource>> _found = new();
    private readonly List<WindSource> _all = [];
    private WindRulesPrototype? _rules;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -142;

    public WindRulesPrototype Rules => _rules ??= Proto.TryIndex<WindRulesPrototype>(WindRulesPrototype.DefaultId) ?? new WindRulesPrototype();

    public WindField Field { get; private set; } = WindField.Still;

    public override void Update(float deltaTime)
    {
        _found.Clear();
        foreach (var (machine, blows) in _mouths.Blowing)
            if (machine.IsAlive() && machine.Has<WormholeMouthComponent>()) _found[machine] = [blows];
        foreach (var (e, blows) in _found) Tell(e, blows);

        _all.Clear();
        Core.World.Query(in Blowing, (Entity e, ref WindComponent wind) =>
        {
            if (!_found.ContainsKey(e) && wind.Openings.Count > 0 && (Core.IsServer || !e.Has<Components.Networking.ReplicatedTag>()))
            {
                wind.Openings = [];
                DirtyReliable<WindComponent>(e);
            }
            _all.AddRange(wind.Openings);
        });
        if (_all.Count > 0 || Field.Any) Field = _all.Count > 0 ? new WindField(_all, Rules.Grip, Rules.Least) : WindField.Still;
        _gravity.Field.Wind = Field;
    }

    private void Tell(Entity e, List<WindSource> blows)
    {
        if (!e.Has<WindComponent>()) { AddComponent(e, new WindComponent { Openings = blows }); return; }
        ref var wind = ref e.Get<WindComponent>();
        bool same = wind.Openings.Count == blows.Count;
        for (int i = 0; same && i < blows.Count; i++)
        {
            var (was, now) = (wind.Openings[i], blows[i]);
            same = was.At == now.At && was.Way == now.Way && was.Area == now.Area && MathF.Abs(was.Speed - now.Speed) <= Rules.Tell * MathF.Abs(was.Speed) && MathF.Abs(was.Density - now.Density) <= Rules.Tell * was.Density;
        }
        if (same) return;
        wind.Openings = blows;
        DirtyReliable<WindComponent>(e);
    }
}
