using Asswipe.Shared.EntityEffects;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>One line of a fumble table: from this score up, these effects happen to the fumbler.</summary>
public sealed class FumbleEntry
{
    public string Name = string.Empty;
    /// <summary>The lowest fumble score this entry covers.</summary>
    public int From;
    public List<EntityEffect> Effects = new();
}

