using System.Security.Cryptography;
using System.Text.Json;

namespace Asswipe.Shared.Network.Accounts;

/// <summary>The client's memory of each server's identity, by address: trusted on first connect, then required to match.</summary>
public sealed class KnownServers(string path)
{
    public string FilePath => path;

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "AsswipeEngine", "known_servers.json");

    /// <summary>False if this address showed a different key before.</summary>
    public bool Trust(string address, byte[] identityKey)
    {
        var known = File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))! : new();
        string fingerprint = Convert.ToHexString(SHA256.HashData(identityKey));
        if (known.TryGetValue(address, out var seen)) return seen == fingerprint;
        known[address] = fingerprint;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(known));
        return true;
    }
}
