using System.Text.Json;

namespace Asswipe.Shared.Network.Accounts;

/// <summary>What a server remembers about one player.</summary>
public sealed class Account
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Admin { get; set; }
    public DateTime Created { get; set; }
    public DateTime LastSeen { get; set; }
    public double SecondsPlayed { get; set; }
}

/// <summary>
/// A server's accounts, kept in one JSON file that is rewritten on every change. Names are unique (ignoring case), so
/// an admin can be named at the server console. Not thread safe: use it from the server thread.
/// </summary>
public sealed class AccountStore
{
    public const int MaxNameLength = 24;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly string _path;
    private readonly Dictionary<string, Account> _accounts = new();

    public IEnumerable<Account> All => _accounts.Values;

    /// <summary>A damaged file throws: saving over it would lose every account.</summary>
    public AccountStore(string path)
    {
        _path = path;
        if (!File.Exists(path)) return;
        foreach (var account in JsonSerializer.Deserialize<List<Account>>(File.ReadAllText(path))!)
            _accounts[account.Id] = account;
    }

    /// <summary>The account for a verified <paramref name="id"/>, made on first sight. An empty name keeps the old one.</summary>
    public Account Login(string id, string? name, DateTime now)
    {
        if (!_accounts.TryGetValue(id, out var account))
            _accounts[id] = account = new Account { Id = id, Created = now };
        string wanted = CleanName(name);
        if (wanted.Length == 0 && account.Name.Length == 0) wanted = "Player-" + ShortId(id);
        if (wanted.Length > 0) account.Name = Unused(wanted, account);
        account.LastSeen = now;
        Save();
        return account;
    }

    public void Logout(Account account, DateTime since, DateTime now)
    {
        account.LastSeen = now;
        account.SecondsPlayed += Math.Max(0, (now - since).TotalSeconds);
        Save();
    }

    /// <summary>By name, or by the start (8 characters or more) of the id's hex. Null if nothing or more than one matches.</summary>
    public Account? Find(string query)
    {
        var byName = _accounts.Values.FirstOrDefault(a => a.Name.Equals(query, StringComparison.OrdinalIgnoreCase));
        if (byName != null || query.Length < 8) return byName;
        var byId = _accounts.Values.Where(a => a.Id.StartsWith("key:" + query, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
        return byId.Count == 1 ? byId[0] : null;
    }

    public void SetAdmin(Account account, bool admin)
    {
        account.Admin = admin;
        Save();
    }

    public static string ShortId(string id) => id.Substring(id.IndexOf(':') + 1, 8);

    private static string CleanName(string? name)
    {
        string clean = new string((name ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        return clean.Length > MaxNameLength ? clean[..MaxNameLength].TrimEnd() : clean;
    }

    private string Unused(string name, Account owner)
    {
        string candidate = name;
        for (int n = 2; _accounts.Values.Any(a => a != owner && a.Name.Equals(candidate, StringComparison.OrdinalIgnoreCase)); n++)
            candidate = $"{name}-{n}";
        return candidate;
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        string temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_accounts.Values.ToList(), Json));
        File.Move(temp, _path, overwrite: true);
    }
}
