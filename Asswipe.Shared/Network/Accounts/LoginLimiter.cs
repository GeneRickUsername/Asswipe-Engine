namespace Asswipe.Shared.Network.Accounts;

/// <summary>
/// Slows password guessing: an address gets <see cref="MaxAttempts"/> failed logins or new accounts per
/// <see cref="Window"/>. Every attempt counts when it starts; a successful login gives its own back.
/// </summary>
public sealed class LoginLimiter
{
    public const int MaxAttempts = 5;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    private readonly Dictionary<string, (int Count, DateTime Since)> _attempts = new();

    public bool TryBegin(string address, DateTime now)
    {
        var (count, since) = _attempts.GetValueOrDefault(address);
        if (now - since >= Window) (count, since) = (0, now);
        if (count >= MaxAttempts) return false;
        _attempts[address] = (count + 1, since);
        return true;
    }

    public void Succeeded(string address)
    {
        if (_attempts.TryGetValue(address, out var a)) _attempts[address] = (a.Count - 1, a.Since);
    }
}
