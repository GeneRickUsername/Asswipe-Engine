using System.Security.Cryptography;
using System.Text;

namespace Asswipe.Shared.Network;

/// <summary>
/// The server's admin password check. No password set means nobody can log in. An address that gets it wrong
/// <see cref="MaxFailures"/> times is refused until the server restarts.
/// </summary>
public sealed class AdminGate
{
    public const int MaxFailures = 5;

    private readonly byte[]? _hash;
    private readonly Dictionary<string, int> _failures = new();

    public AdminGate(string? password) =>
        _hash = string.IsNullOrEmpty(password) ? null : SHA256.HashData(Encoding.UTF8.GetBytes(password));

    public bool Enabled => _hash != null;

    public bool TryLogin(string address, string? password)
    {
        if (_hash == null || _failures.GetValueOrDefault(address) >= MaxFailures) return false;
        if (CryptographicOperations.FixedTimeEquals(_hash, SHA256.HashData(Encoding.UTF8.GetBytes(password ?? "")))) return true;
        _failures[address] = _failures.GetValueOrDefault(address) + 1;
        return false;
    }
}
