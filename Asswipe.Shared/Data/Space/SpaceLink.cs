using System.Numerics;

namespace Asswipe.Shared.Data.Space;

/// <summary>The way from a space to another that can be seen and touched from it.</summary>
/// <param name="Middle">Of the other space.</param>
/// <param name="Box">Everything the other one holds is in this box round its middle. Null when it goes on around the space.</param>
public readonly record struct SpaceLink(int Slot, SpacePose To, Vector3 Middle, ShipHull? Box);
