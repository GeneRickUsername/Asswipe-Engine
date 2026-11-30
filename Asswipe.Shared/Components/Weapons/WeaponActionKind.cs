using System;
using System.Numerics;
using Arch.Core;
using Silk.NET.Maths;

namespace Asswipe.Shared.Components.Weapons;

public enum WeaponActionKind : byte
{
    ClosedBoltSemi,
    OpenBoltAuto,
    ManualBolt,
    Bow,
    Crossbow
}

