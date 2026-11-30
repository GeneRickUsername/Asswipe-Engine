using System;
using System.Numerics;
using Arch.Core;
using Silk.NET.Maths;

namespace Asswipe.Shared.Components.Weapons;

public enum FireSelectorMode : byte
{
    Safe = 0,
    Semi = 1,
    Burst = 2,
    Auto = 3
}

