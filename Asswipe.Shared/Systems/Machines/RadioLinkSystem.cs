using Arch.Core.Extensions;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Space;

namespace Asswipe.Shared.Systems.Machines;

/// <summary>
/// Wireless WiFi / Radio signal bus (<see cref="RadioTransceiverComponent"/>).
/// Supports paired channel links across the same origin (instant) and across separate <see cref="SpaceSystem"/>
/// origins with hardware-tier latency (BasicWifi: 0.45s, DirectionalDish: 0.12s, QuantumRelay: 0.02s).
/// </summary>
public sealed class RadioLinkSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => 9; // right before MachineBoardSystem (10)

    private static readonly QueryDescription Radios = new QueryDescription().WithAll<RadioTransceiverComponent, MachineHooksComponent, BoardComponent>();

    private struct InFlightPacket
    {
        public string Channel;
        public int SourceSlot;
        public float Value;
        public float TimeLeft;
    }

    private readonly List<InFlightPacket> _inFlight = new();
    private readonly Dictionary<(int Slot, string Channel), float> _localSignals = new();
    private readonly Dictionary<string, float> _deliveredRemote = new();

    private static float CrossOriginLatency(RadioTier tier) => tier switch
    {
        RadioTier.QuantumRelay => 0.02f,
        RadioTier.DirectionalDish => 0.12f,
        _ => 0.45f
    };

    public override void Update(float deltaTime)
    {
        float dt = Math.Clamp(deltaTime, 0f, 0.1f);
        _localSignals.Clear();
        _deliveredRemote.Clear();

        // 1. Advance in-flight cross-origin radio packets
        for (int i = _inFlight.Count - 1; i >= 0; i--)
        {
            var pkt = _inFlight[i];
            pkt.TimeLeft -= dt;
            if (pkt.TimeLeft <= 0f)
            {
                _deliveredRemote[pkt.Channel] = MathF.Max(_deliveredRemote.GetValueOrDefault(pkt.Channel), pkt.Value);
                _inFlight.RemoveAt(i);
            }
            else
            {
                _inFlight[i] = pkt;
            }
        }

        // 2. Transmit from powered senders
        Core.World.Query(in Radios, (Entity e, ref RadioTransceiverComponent radio, ref BoardComponent board) =>
        {
            if (radio.Mode == DataPortMode.Receive || board.Logic == null || string.IsNullOrEmpty(radio.Channel)) return;
            if (radio.RequirePower && !string.IsNullOrEmpty(radio.PowerNet) && board.Logic.Level(radio.PowerNet) < 1f) return;

            float val = board.Logic.Level(radio.Net);
            int slot = _spaces.SlotOf(e);
            _localSignals[(slot, radio.Channel)] = MathF.Max(_localSignals.GetValueOrDefault((slot, radio.Channel)), val);

            // Enqueue cross-origin transmission whenever signal changes meaningfully or stays active
            if (MathF.Abs(val - radio.LastSent) > 0.02f || val > 0.05f)
            {
                radio.LastSent = val;
                if (_inFlight.Count < 256)
                {
                    _inFlight.Add(new InFlightPacket
                    {
                        Channel = radio.Channel,
                        SourceSlot = slot,
                        Value = val,
                        TimeLeft = CrossOriginLatency(radio.Tier)
                    });
                }
            }
        });

        // 3. Deliver to powered receivers (instant if same origin, latency-delayed if remote origin)
        Core.World.Query(in Radios, (Entity e, ref RadioTransceiverComponent radio, ref MachineHooksComponent hooks, ref BoardComponent board) =>
        {
            if (radio.Mode == DataPortMode.Send || string.IsNullOrEmpty(radio.Channel)) return;
            if (radio.RequirePower && board.Logic != null && !string.IsNullOrEmpty(radio.PowerNet) && board.Logic.Level(radio.PowerNet) < 1f) return;

            int slot = _spaces.SlotOf(e);
            float val = _localSignals.GetValueOrDefault((slot, radio.Channel));
            if (_deliveredRemote.TryGetValue(radio.Channel, out float remoteVal))
                val = MathF.Max(val, remoteVal);
            if (!string.IsNullOrEmpty(radio.Net))
                hooks.Gives[radio.Net] = val;
        });
    }
}
