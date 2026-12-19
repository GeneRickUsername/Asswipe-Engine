using System.Numerics;
using Asswipe.Shared.Components.Combat;

namespace Asswipe.Client.Systems.Combat;

/// <summary>One armor panel a ray crosses: the piece, the panel, how far along the ray and the face it enters through.</summary>
public readonly record struct ArmorPanelHit(Entity Piece, int Panel, ArmorPanelDefinition Definition, float Distance, Vector3 Normal);

