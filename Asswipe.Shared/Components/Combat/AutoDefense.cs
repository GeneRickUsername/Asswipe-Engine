using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Combat;

/// <summary>What the automatic defence does against an incoming blow.</summary>
public enum AutoDefense : byte
{
    None = 0,
    /// <summary>A high blow: the forearm on its side goes out into its line (a block: the guard counts).</summary>
    Intercept,
    /// <summary>A low blow: the shin on its side comes up and out into its line (a check: the guard counts).</summary>
    Check,
    /// <summary>Retired: the slip (dodging was removed). Kept so old values still parse.</summary>
    Slip,
    /// <summary>Retired: the lean back (dodging was removed). Kept so old values still parse.</summary>
    LeanBack,
}

