namespace Asswipe.Shared.Data.Cars;

/// <summary>What a block does on a car. Wheels and axles run along the side they sit against, and treads across it. Legs and hover pads always point down.</summary>
public enum CarPart : byte { None, Engine, Axle, Suspension, Wheel, SprungWheel, Tank, Tread, Leg, Pad }
