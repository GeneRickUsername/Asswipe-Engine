using System.Numerics;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>Where the rounds wait.</summary>
public enum FirearmFeedType : byte { DetachableMagazine = 0, InternalMagazine, Cylinder, SingleShot }

