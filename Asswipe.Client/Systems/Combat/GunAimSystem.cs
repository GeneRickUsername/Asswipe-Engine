using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Finds what a gun really points at: what the line over its sights meets, or its end at <see cref="CharacterRigComponent.AimRange"/>. Shots go
/// there (<see cref="AimComponent.GunTarget"/>), so a gun that is still swinging round, or has been kicked up, misses what the player looks at.
/// </summary>
public sealed class GunAimSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => -9; // after CharacterRigSystem has found what the player looks at

    private static readonly QueryDescription Guns = new QueryDescription().WithAll<FirearmComponent, FirearmViewComponent, AimComponent, CharacterRigComponent>();
    private readonly List<Entity> _scratch = new();

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Guns, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
        {
            var view = e.Get<FirearmViewComponent>();
            ref var aim = ref e.Get<AimComponent>();
            aim.HasGunTarget = aim.OnSights && view.Close <= 0f && e.Has<HeldFirearmComponent>();
            if (!aim.HasGunTarget) continue;
            float far = MathF.Max(1f, e.Get<CharacterRigComponent>().AimRange);
            if (Core.WorldQuery.RaycastWorld(view.SightPosition, view.SightDirection, far, out var hit)) far = hit.Distance;
            if (Core.CharacterQuery is { } characters && characters(view.SightPosition, view.SightDirection, far, e, out float at)) far = MathF.Min(far, at);
            aim.GunTarget = view.SightPosition + (view.SightDirection * far).ToDouble();
        }
    }
}
