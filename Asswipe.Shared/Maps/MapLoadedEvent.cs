using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;

namespace Asswipe.Shared.Maps;

/// <summary>Raised after <see cref="MapSystem"/> instantiated a map (client and server).</summary>
public readonly record struct MapLoadedEvent(string MapId, MapDocument Document);

