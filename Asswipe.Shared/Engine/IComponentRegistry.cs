using System.Reflection;
using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Engine;

public interface IComponentRegistry
{
    IReadOnlyDictionary<string, Type> ComponentTypes { get; }
    bool TryGetType(string shorthandName, out Type type);
    IEnumerable<Type> GetAllTypes();
}

