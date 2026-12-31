using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Atmosphere;

/// <summary>What wind does (<c>- type: windRules</c>). How fast air flows is in <see cref="Blocks.RoomAirPrototype"/>.</summary>
public sealed class WindRulesPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")] public string ID { get; set; } = DefaultId;

    /// <summary>How hard air takes hold of bodies and things: m^2 for each kg. A real person is 0.009.</summary>
    public float Grip = 0.035f;
    /// <summary>The same for the air that a ship or a car moves through, which goes by as fast as it really does.</summary>
    public float Ride = 0.009f;
    /// <summary>Slower air than this isn't a wind (m/s).</summary>
    public float Least = 0.3f;
    /// <summary>How far a push moves the feet of someone who stands: metres a second for each m/s^2.</summary>
    public float Slip = 0.15f;
    /// <summary>The most openings of one grid that blow. The strongest count.</summary>
    public int Most = 24;
    /// <summary>The share a wind has to change by before everyone hears of it.</summary>
    public float Tell = 0.15f;
}
