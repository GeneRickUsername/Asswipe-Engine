using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Weapons;

namespace Asswipe.Shared.Systems;

public sealed partial class RangedWeaponSystem : EntitySystem
{
    public override void RegisterSystem() { }

    public override void Update(float deltaTime) { }

    public RangedWeaponComponent CreateComponentFromPrototype(RangedWeaponPrototype proto)
    {
        bool startOpen = !proto.UsesClosedBolt &&
                         proto.ActionKind != WeaponActionKind.Bow &&
                         proto.ActionKind != WeaponActionKind.Crossbow;

        return new RangedWeaponComponent
        {
            ActionKind = proto.ActionKind,
            AvailableModes = proto.AvailableModes,
            FireMode = proto.DefaultFireMode,
            BurstSize = proto.BurstSize,
            BurstShotsRemaining = 0,
            ClosedBolt = proto.UsesClosedBolt,
            ActionProgress = startOpen ? 1.0f : 0.0f,
            ActionTarget = startOpen ? 1.0f : 0.0f,
            HammerCocked = false,
            SlideLockedOpen = false,
            Latched = false,
            PrimaryGripLocalOffset = proto.PrimaryGripLocalOffset,
            ForegripOrBowHandLocalOffset = proto.ForegripOrBowHandLocalOffset,
            AimSightLocalOffset = proto.AimSightLocalOffset
        };
    }
}