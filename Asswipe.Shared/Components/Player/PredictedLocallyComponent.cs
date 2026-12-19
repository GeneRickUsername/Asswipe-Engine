using System.Numerics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Player;

/// <summary>
/// Client-only marker: this replicated character is the one this client controls, so it is predicted locally (movement,
/// rig, aim) instead of being driven purely by server snapshots. Never set on the server.
/// </summary>
public struct PredictedLocallyComponent : IComponent { }

