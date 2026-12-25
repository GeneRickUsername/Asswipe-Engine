namespace Asswipe.Shared.Data.Cars;

/// <summary>What the console of a car asks for.</summary>
/// <param name="Steer">-1 left to 1 right.</param>
/// <param name="Gas">How far down the pedal is, 0..1.</param>
/// <param name="Brake">How far down the pedal is, 0..1.</param>
/// <param name="Start">The ignition is on.</param>
public readonly record struct CarInput(float Steer = 0f, float Gas = 0f, float Brake = 0f, bool Start = false, bool Reverse = false);
