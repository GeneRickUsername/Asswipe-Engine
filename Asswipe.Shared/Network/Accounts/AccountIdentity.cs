using System.Security.Cryptography;
using System.Text.Json;

namespace Asswipe.Shared.Network.Accounts;

/// <summary>
/// Who this installation is to servers: a key pair made on first use and a display name, saved on the player's machine.
/// A server sends random bytes and the client signs them, so the private key never leaves the machine and nothing sent can
/// be replayed. Losing the file loses the account. Steam can later be a second way to get an account id.
/// </summary>
public sealed class AccountIdentity
{
    private sealed record Saved(string Key, string Name);

    private readonly ECDsa _key;
    private readonly string _path;

    public string Name { get; private set; }
    public byte[] PublicKey => _key.ExportSubjectPublicKeyInfo();
    public string Id => IdOf(PublicKey);

    private AccountIdentity(string path, ECDsa key, string name) => (_path, _key, Name) = (path, key, name);

    /// <summary><c>&lt;user config&gt;/AsswipeEngine/account.json</c>, or <c>ASSWIPE_ACCOUNT_FILE</c> (a second client on one machine).</summary>
    public static string DefaultPath =>
        Environment.GetEnvironmentVariable("ASSWIPE_ACCOUNT_FILE") is { Length: > 0 } path
            ? path
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "AsswipeEngine", "account.json");

    /// <summary>Reads the file, or makes a new identity there. A damaged file throws: replacing it would lose the account.</summary>
    public static AccountIdentity LoadOrCreate(string path)
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        if (File.Exists(path))
        {
            var saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(path))!;
            key.ImportPkcs8PrivateKey(Convert.FromBase64String(saved.Key), out _);
            return new AccountIdentity(path, key, saved.Name ?? "");
        }
        var identity = new AccountIdentity(path, key, "");
        identity.Save();
        return identity;
    }

    public void Rename(string name)
    {
        Name = name;
        Save();
    }

    public byte[] Sign(byte[] challenge) => _key.SignData(challenge, HashAlgorithmName.SHA256);

    public static string IdOf(byte[] publicKey) => "key:" + Convert.ToHexString(SHA256.HashData(publicKey)).ToLowerInvariant();

    /// <summary>Whether <paramref name="signature"/> is the challenge signed by the owner of <paramref name="publicKey"/>.</summary>
    public static bool Verify(byte[] publicKey, byte[] challenge, byte[] signature)
    {
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(publicKey, out _);
            return key.VerifyData(challenge, signature, HashAlgorithmName.SHA256);
        }
        catch (CryptographicException) { return false; }
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var file = new FileStream(_path, options);
        JsonSerializer.Serialize(file, new Saved(Convert.ToBase64String(_key.ExportPkcs8PrivateKey()), Name));
    }
}
