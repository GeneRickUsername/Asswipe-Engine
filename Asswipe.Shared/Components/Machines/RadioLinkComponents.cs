using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Machines;

public enum RadioTier : byte
{
    BasicWifi = 1,
    DirectionalDish = 2,
    QuantumRelay = 3
}

/// <summary>
/// Wireless WiFi / Radio transceiver (<c>- type: RadioTransceiver</c>) paired via channel/linker.
/// Same-origin signals deliver immediately; cross-origin signals (e.g. Dock to orbiting Shuttle) incur latency
/// that improves with higher <see cref="Tier"/> hardware.
/// </summary>
[NotReplicated]
public struct RadioTransceiverComponent : IComponent
{
    public string Channel = "wifi_0";
    public string Net = "radio";
    public DataPortMode Mode = DataPortMode.Bidirectional;
    public RadioTier Tier = RadioTier.BasicWifi;
    public bool RequirePower = true;
    public string PowerNet = "power";
    [YamlIgnore] public float LastSent;

    public RadioTransceiverComponent() { }
}
