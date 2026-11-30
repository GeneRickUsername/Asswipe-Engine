using System.Reflection;
using Asswipe.Shared.Network;
using Asswipe.Shared.YAML;
using LiteNetLib;

namespace Asswipe.Shared.Engine;

public readonly record struct ComponentRemovedEvent(Entity Entity, Type ComponentType);

