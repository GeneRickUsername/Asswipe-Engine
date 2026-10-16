namespace Asswipe.Shared.Managers;

public abstract class ResourceManager<TKey, TAsset> : EngineClass, IDisposable
    where TKey : notnull
    where TAsset : IDisposable
{
    protected readonly Dictionary<TKey, uint> KeyToId = new();
    protected readonly Dictionary<uint, TAsset> LoadedAssets = new();
    private readonly Dictionary<uint, int> _refCounts = new();
    private uint _nextId = 1;

    public uint GetOrLoad(TKey key)
    {
        if (KeyToId.TryGetValue(key, out uint id))
        {
            _refCounts[id]++;
            return id;
        }

        TAsset asset = LoadAsset(key);
        uint newId = _nextId++;

        LoadedAssets[newId] = asset;
        KeyToId[key] = newId;
        _refCounts[newId] = 1;

        return newId;
    }

    public TAsset? Get(uint id) => LoadedAssets.TryGetValue(id, out var asset) ? asset : default;

    public void Unload(uint id)
    {
        if (!_refCounts.ContainsKey(id)) return;

        _refCounts[id]--;
        if (_refCounts[id] <= 0)
        {
            if (LoadedAssets.Remove(id, out var asset))
            {
                asset.Dispose();
            }

            _refCounts.Remove(id);

            TKey? targetKey = default;
            foreach (var pair in KeyToId)
            {
                if (pair.Value == id) { targetKey = pair.Key; break; }
            }
            if (targetKey != null) KeyToId.Remove(targetKey);

            LogInfo($"Unloaded {typeof(TAsset).Name} ID {id} from memory.");
        }
    }

    protected abstract TAsset LoadAsset(TKey key);

    public virtual void Dispose()
    {
        foreach (var asset in LoadedAssets.Values) asset.Dispose();
        LoadedAssets.Clear();
        KeyToId.Clear();
        _refCounts.Clear();
    }
}