using System.Numerics;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>How a firearm's action cycles (Receiver-style: every mechanism is its own step).</summary>
public enum FirearmActionType : byte { SemiAuto = 0, Revolver, BoltAction, PumpAction, LeverAction, BreakAction }

