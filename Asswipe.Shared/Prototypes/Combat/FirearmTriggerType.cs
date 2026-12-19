using System.Numerics;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>What the trigger has to do.</summary>
public enum FirearmTriggerType : byte { SingleAction = 0, DoubleAction, Striker }

