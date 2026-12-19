using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Maps;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Physics;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>One armor panel a ray crosses: the piece, the panel, how far along the ray and the face it enters through.</summary>
public readonly record struct ArmorPanelHit(Entity Piece, int Panel, ArmorPanelDefinition Definition, float Distance, Vector3 Normal);

