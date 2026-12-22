using System.Text.Json;

namespace Asswipe.Shared.Network.Accounts;

/// <summary>What a server remembers about one player.</summary>
public sealed class Account
{
    public string Id { get; set; } = "";
    /// <summary>The username, and the player's name in game.</summary>
    public string Name { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public bool Admin { get; set; }
    public bool Banned { get; set; }
    public string BanReason { get; set; } = "";
    /// <summary>Where they last joined from; while they are banned, no new account can be made from there.</summary>
    public string LastAddress { get; set; } = "";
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
    public const int MinNameLength = 3, MaxNameLength = 24, MinPasswordLength = 8, MaxPasswordLength = 128;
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

    /// <summary>Why these can't make an account, or null if they can.</summary>
    public static string? Problem(string username, string password)
    {
        if (username.Length is < MinNameLength or > MaxNameLength || !username.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))
            return $"A username is {MinNameLength} to {MaxNameLength} letters, digits, _ or -.";
        if (password.Length is < MinPasswordLength or > MaxPasswordLength)
            return $"A password is {MinPasswordLength} to {MaxPasswordLength} characters.";
        return null;
    }

    /// <summary>A new account, or null if the name is taken (ignoring case).</summary>
    public Account? Register(string username, string passwordHash, string address, DateTime now)
    {
        if (Find(username) != null) return null;
        var account = new Account { Id = "local:" + Guid.NewGuid().ToString("N"), Name = username, PasswordHash = passwordHash, LastAddress = address, Created = now, LastSeen = now };
        _accounts[account.Id] = account;
        Save();
        return account;
    }

    public void Login(Account account, string address, DateTime now)
    {
        account.LastAddress = address;
        account.LastSeen = now;
        Save();
    }

    public void Logout(Account account, DateTime since, DateTime now)
    {
        account.LastSeen = now;
        account.SecondsPlayed += Math.Max(0, (now - since).TotalSeconds);
        Save();
    }

    public Account? Find(string username) =>
        _accounts.Values.FirstOrDefault(a => a.Name.Equals(username, StringComparison.OrdinalIgnoreCase));

    public void SetBan(Account account, bool banned, string reason = "")
    {
        account.Banned = banned;
        account.BanReason = reason;
        Save();
    }

    /// <summary>The banned account that stops this login, if any: their own, or for a new player one last seen at their address.</summary>
    public Account? BanAgainst(Account? account, string address) =>
        account != null
            ? account.Banned ? account : null
            : _accounts.Values.FirstOrDefault(a => a.Banned && a.LastAddress == address);

    public void SetAdmin(Account account, bool admin)
    {
        account.Admin = admin;
        Save();
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        string temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_accounts.Values.ToList(), Json));
        File.Move(temp, _path, overwrite: true);
    }
}
