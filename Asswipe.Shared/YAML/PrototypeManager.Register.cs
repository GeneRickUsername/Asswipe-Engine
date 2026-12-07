namespace Asswipe.Shared.YAML;

public sealed partial class PrototypeManager
{
    /// <summary>
    /// Adds or replaces a data prototype at runtime (editor saves, hot reload). Later <see cref="Index{T}"/> /
    /// <see cref="TryIndex{T}"/> calls return the new instance.
    /// </summary>
    public void RegisterDataPrototype<T>(T prototype) where T : class, IPrototype
    {
        ArgumentNullException.ThrowIfNull(prototype);

        if (!_dataPrototypes.TryGetValue(typeof(T), out var dict))
        {
            dict = new Dictionary<string, IPrototype>();
            _dataPrototypes[typeof(T)] = dict;
        }

        dict[prototype.ID] = prototype;
    }

    /// <summary>The entity blueprint for <paramref name="id"/> (parent components already merged), or null.</summary>
    public Prototypes.EntityPrototype? TryGetEntityPrototype(string id) =>
        _prototypes.TryGetValue(id, out var proto) ? proto : null;
}
