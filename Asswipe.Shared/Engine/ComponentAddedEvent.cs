using System.Reflection;
using Asswipe.Shared.Network;
using Asswipe.Shared.YAML;
using LiteNetLib;

namespace Asswipe.Shared.Engine;

public readonly record struct ComponentAddedEvent(Entity Entity, Type ComponentType);

